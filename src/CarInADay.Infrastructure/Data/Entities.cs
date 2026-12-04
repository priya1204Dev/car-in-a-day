using CarInADay.Domain;
using Microsoft.AspNetCore.Identity;

namespace CarInADay.Infrastructure.Data;

public sealed class AppUser : IdentityUser;

/// <summary>Append-only audit row (AUD-01, AUD-02). Never updated or deleted.</summary>
public sealed class CarHistory
{
    public long Id { get; set; }
    public int CarId { get; set; }
    public Car? Car { get; set; }
    public DateTime OccurredUtc { get; set; }
    public string ActorId { get; set; } = "";
    public string Action { get; set; } = "";
    public CarStatus? FromStatus { get; set; }
    public CarStatus? ToStatus { get; set; }
    public string? Field { get; set; }
    public string? OldValue { get; set; }
    public string? NewValue { get; set; }
    public string? Comment { get; set; }
    public Guid? AttachmentId { get; set; }
}

public sealed class Attachment
{
    public Guid Id { get; set; }
    public int CarId { get; set; }
    /// <summary>GUID file name in the private store; never the user's file name (ATT-04).</summary>
    public string StoredName { get; set; } = "";
    public string OriginalName { get; set; } = "";
    public string ContentType { get; set; } = "";
    public long SizeBytes { get; set; }
    public string Sha256 { get; set; } = "";
    public string UploadedById { get; set; } = "";
    public DateTime UploadedUtc { get; set; }
    public string? DeletedById { get; set; }
    public DateTime? DeletedUtc { get; set; }
}

public enum OutboxStatus { Pending, Sent, Failed }

public enum OutboxChannel { Email, Teams }

/// <summary>A notification waiting to be sent (NOT-04). DedupKey is unique (NOT-05).</summary>
public sealed class OutboxMessage
{
    public long Id { get; set; }
    public string DedupKey { get; set; } = "";
    public OutboxChannel Channel { get; set; }
    public string Recipient { get; set; } = "";
    public string Template { get; set; } = "";
    public string PayloadJson { get; set; } = "";
    public OutboxStatus Status { get; set; }
    public int Attempts { get; set; }
    public DateTime NextAttemptUtc { get; set; }
    public string? LastError { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? SentUtc { get; set; }
}
