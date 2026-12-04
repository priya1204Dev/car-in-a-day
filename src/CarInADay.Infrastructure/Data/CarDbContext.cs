using CarInADay.Domain;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Microsoft.Extensions.Logging;

namespace CarInADay.Infrastructure.Data;

/// <summary>Who is making the change. The API fills it from the signed-in user's token.</summary>
public interface ICurrentActor
{
    string? UserId { get; }
}

/// <summary>
/// One database for CARs, history, attachments, outbox and Identity.
/// SaveChanges writes the audit trail itself, in the same transaction as the change (AUD-01),
/// so nothing depends on a developer remembering to log. History rows can only be added (AUD-02).
/// </summary>
public sealed class CarDbContext(
    DbContextOptions<CarDbContext> options,
    TimeProvider time,
    ICurrentActor? actor = null,
    ILogger<CarDbContext>? log = null) : IdentityDbContext<AppUser>(options)
{
    public DbSet<Car> Cars => Set<Car>();
    public DbSet<CarHistory> History => Set<CarHistory>();
    public DbSet<Attachment> Attachments => Set<Attachment>();
    public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();

    private static readonly HashSet<string> NotAudited =
        [nameof(Car.Version), nameof(Car.UpdatedUtc), nameof(Car.CreatedUtc), nameof(Car.Status)];

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);

        b.Entity<Car>(e =>
        {
            e.ToTable("Cars");
            e.Ignore(c => c.Events);
            e.HasIndex(c => c.Number).IsUnique();
            e.Property(c => c.Version).IsConcurrencyToken();
            e.Property(c => c.Status).HasConversion<string>();
            e.Property(c => c.Severity).HasConversion<string>();
        });

        b.Entity<CarHistory>(e =>
        {
            e.ToTable("CarHistory");
            e.HasOne(h => h.Car).WithMany().HasForeignKey(h => h.CarId);
            e.HasIndex(h => h.CarId);
            e.Property(h => h.FromStatus).HasConversion<string>();
            e.Property(h => h.ToStatus).HasConversion<string>();
        });

        b.Entity<Attachment>(e =>
        {
            e.ToTable("Attachments");
            e.HasIndex(a => a.CarId);
        });

        b.Entity<OutboxMessage>(e =>
        {
            e.ToTable("OutboxMessages");
            e.HasIndex(o => o.DedupKey).IsUnique();
            e.HasIndex(o => new { o.Status, o.NextAttemptUtc });
            e.Property(o => o.Channel).HasConversion<string>();
            e.Property(o => o.Status).HasConversion<string>();
        });

        // Store every DateTime as UTC and read it back marked as UTC.
        var utc = new ValueConverter<DateTime, DateTime>(v => v, v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
        var utcNullable = new ValueConverter<DateTime?, DateTime?>(
            v => v, v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v);
        foreach (var prop in b.Model.GetEntityTypes().SelectMany(t => t.GetProperties()))
        {
            if (prop.ClrType == typeof(DateTime)) prop.SetValueConverter(utc);
            else if (prop.ClrType == typeof(DateTime?)) prop.SetValueConverter(utcNullable);
        }
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        WriteAudit();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken ct = default)
    {
        WriteAudit();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, ct);
    }

    private void WriteAudit()
    {
        ChangeTracker.DetectChanges();
        var now = time.GetUtcNow().UtcDateTime;
        var actorId = actor?.UserId ?? "system";
        var rows = new List<CarHistory>();

        foreach (var entry in ChangeTracker.Entries().ToList())
        {
            switch (entry.Entity)
            {
                case CarHistory when entry.State is EntityState.Modified or EntityState.Deleted:
                    throw new InvalidOperationException("Car history is append-only; rows cannot be changed or deleted.");

                case Car car:
                    AuditCar(Entry(car), car, now, actorId, rows);
                    break;

                case Attachment att when entry.State == EntityState.Added:
                    rows.Add(Row(att.CarId, null, now, actorId, "AttachmentAdded", newValue: att.OriginalName, attachmentId: att.Id));
                    break;

                case Attachment att when entry.State == EntityState.Modified
                                         && entry.Property(nameof(Attachment.DeletedUtc)).OriginalValue is null
                                         && att.DeletedUtc is not null:
                    rows.Add(Row(att.CarId, null, now, actorId, "AttachmentRemoved", oldValue: att.OriginalName, attachmentId: att.Id));
                    break;

                case Attachment when entry.State == EntityState.Deleted:
                    throw new InvalidOperationException("Attachments are soft-deleted only.");
            }
        }

        History.AddRange(rows);

        // Every audited change also goes to the log (and the daily log file). Long text is shortened.
        if (log is not null)
        {
            foreach (var r in rows)
            {
                log.LogInformation("CAR {Car} {Action}{Change} by {Actor}{Comment}",
                    r.Car?.Number ?? $"#{r.CarId}", r.Action,
                    r.Field is not null ? $" {r.Field}: '{Short(r.OldValue)}' -> '{Short(r.NewValue)}'"
                    : r.Action == "Transition" ? $" {r.FromStatus} -> {r.ToStatus}"
                    : r.NewValue is not null || r.OldValue is not null ? $" {r.NewValue ?? r.OldValue}" : "",
                    r.ActorId, r.Comment is not null ? $" (comment: {Short(r.Comment)})" : "");
            }
        }
    }

    private static string? Short(string? text) => text is { Length: > 80 } ? text[..80] + "…" : text;

    private static void AuditCar(EntityEntry<Car> entry, Car car, DateTime now, string actorId, List<CarHistory> rows)
    {
        switch (entry.State)
        {
            case EntityState.Deleted:
                throw new InvalidOperationException("CARs cannot be deleted; cancel them instead.");

            case EntityState.Added:
                car.CreatedUtc = now;
                car.UpdatedUtc = now;
                car.Version = 1;
                break;

            case EntityState.Modified:
                foreach (var p in entry.Properties.Where(p => p.IsModified && !NotAudited.Contains(p.Metadata.Name)))
                {
                    var oldValue = Format(p.OriginalValue);
                    var newValue = Format(p.CurrentValue);
                    if (oldValue != newValue)
                    {
                        rows.Add(Row(0, car, now, actorId, "FieldChanged",
                            field: p.Metadata.Name, oldValue: oldValue, newValue: newValue));
                    }
                }
                car.Version = entry.Property(c => c.Version).OriginalValue + 1;
                car.UpdatedUtc = now;
                break;
        }

        // Created, Transition and Reassigned rows, with from/to status and comment.
        foreach (var ev in car.Events)
        {
            rows.Add(Row(0, car, now, actorId, ev.Action, from: ev.FromStatus, to: ev.ToStatus, comment: ev.Comment));
        }
    }

    private static CarHistory Row(int carId, Car? car, DateTime now, string actorId, string action,
        CarStatus? from = null, CarStatus? to = null, string? field = null, string? oldValue = null,
        string? newValue = null, string? comment = null, Guid? attachmentId = null) => new()
    {
        CarId = carId,
        Car = car,
        OccurredUtc = now,
        ActorId = actorId,
        Action = action,
        FromStatus = from,
        ToStatus = to,
        Field = field,
        OldValue = oldValue,
        NewValue = newValue,
        Comment = comment,
        AttachmentId = attachmentId,
    };

    private static string? Format(object? value) => value switch
    {
        null => null,
        DateOnly d => d.ToString("yyyy-MM-dd"),
        _ => value.ToString(),
    };
}
