using System.Security.Claims;
using CarInADay.Api.Auth;
using CarInADay.Api.Contracts;
using CarInADay.Domain;
using CarInADay.Infrastructure;
using CarInADay.Infrastructure.Data;
using CarInADay.Infrastructure.Notifications;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace CarInADay.Api.Endpoints;

public static class CarEndpoints
{
    /// <summary>Supplied CAR numbers go up to CAR-2026-0020; new numbers always start above them (WF-11).</summary>
    public const int ReservedNumbers = 20;

    public static void MapCarEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/users", ListUsers).WithTags("Users");
        api.MapGet("/dashboard", Dashboard).WithTags("Cars");

        var cars = api.MapGroup("/cars").WithTags("Cars");
        cars.MapGet("/", List);
        cars.MapPost("/", Create).RequireAuthorization(CarPolicies.CarInitiate);
        cars.MapGet("/{id:int}", Get);
        cars.MapPut("/{id:int}", Update).RequireAuthorization(CarPolicies.CarInitiate);
        // Actor rules for each transition are enforced in the domain (SEC-04).
        cars.MapPost("/{id:int}/transitions", Transition);
        cars.MapPost("/{id:int}/reassign", Reassign).RequireAuthorization(CarPolicies.CarApprove);
        cars.MapGet("/{id:int}/history", History);
    }

    private static async Task<IResult> ListUsers(string? role, UserManager<AppUser> users)
    {
        var all = await users.Users.OrderBy(u => u.Email).ToListAsync();
        var result = new List<UserSummary>();
        foreach (var u in all)
        {
            var roles = (await users.GetRolesAsync(u)).Where(r => CarRoles.All.Contains(r)).ToArray();
            if (roles.Length == 0) continue;
            if (role is not null && !Nested(roles).Contains(role)) continue;
            result.Add(new UserSummary(u.Id, u.Email ?? "", roles));
        }
        return TypedResults.Ok(result);
    }

    private static async Task<IResult> List(string? status, string? severity, bool? overdue, CarDbContext db, PlantClock clock)
    {
        var query = db.Cars.AsNoTracking();
        if (Enum.TryParse<CarStatus>(status, true, out var s)) query = query.Where(c => c.Status == s);
        if (Enum.TryParse<Severity>(severity, true, out var sev)) query = query.Where(c => c.Severity == sev);

        var today = clock.Today;
        var cars = (await query.OrderByDescending(c => c.Id).ToListAsync())
            .Where(c => overdue is null || c.IsOverdue(today) == overdue)
            .ToList();
        var emails = await Emails(db, cars.Select(c => c.OwnerId));

        return TypedResults.Ok(cars.Select(c => new CarListItem(
            c.Id, c.Number, c.Title, c.Severity, c.Status, c.InitiatorId, c.OwnerId, EmailOf(emails, c.OwnerId), c.ApproverId,
            c.DueDate, c.IsOverdue(today), c.DueDate is { } d ? d.DayNumber - today.DayNumber : null)));
    }

    private static async Task<IResult> Dashboard(CarDbContext db, PlantClock clock)
    {
        var today = clock.Today;
        var open = (await db.Cars.AsNoTracking()
            .Where(c => c.Status != CarStatus.Closed && c.Status != CarStatus.Cancelled)
            .ToListAsync());

        return TypedResults.Ok(new DashboardResponse(
            open.Count,
            open.Count(c => c.IsOverdue(today)),
            Enum.GetValues<CarStatus>().Where(s => !Workflow.IsFinal(s))
                .ToDictionary(s => s.ToString(), s => open.Count(c => c.Status == s)),
            Enum.GetValues<Severity>()
                .ToDictionary(s => s.ToString(), s => open.Count(c => c.Severity == s))));
    }

    private static async Task<IResult> Get(int id, ClaimsPrincipal user, CarDbContext db, PlantClock clock)
    {
        var car = await db.Cars.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id);
        return car is null ? NotFound() : TypedResults.Ok(await Detail(car, user.ToActor(), db, clock));
    }

    private static async Task<IResult> Create(CreateCarRequest r, ClaimsPrincipal user, CarDbContext db, PlantClock clock)
    {
        var actor = user.ToActor();
        var fields = new CarFields(r.Title, r.Description, r.Source, r.Severity, r.Plant, r.Line, r.PartNumber, r.DueDate, r.OwnerId, r.ApproverId);

        // Number allocated in the same transaction; the unique index on Number is the backstop.
        var prefix = $"CAR-{clock.Today.Year}-";
        var used = await db.Cars.Where(c => c.Number.StartsWith(prefix)).Select(c => c.Number).ToListAsync();
        var last = used.Select(n => int.TryParse(n[prefix.Length..], out var v) ? v : 0).DefaultIfEmpty(0).Max();
        var number = $"{prefix}{Math.Max(last, ReservedNumbers) + 1:0000}";

        var car = Car.Create(number, fields, actor);
        db.Cars.Add(car);
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (ex.InnerException?.Message.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase) == true)
        {
            return Endpoints.Problem(StatusCodes.Status409Conflict, "Another CAR took that number at the same moment. Please save again.");
        }

        return TypedResults.Created($"/api/cars/{car.Id}", await Detail(car, actor, db, clock));
    }

    private static async Task<IResult> Update(int id, UpdateCarRequest r, ClaimsPrincipal user, CarDbContext db, PlantClock clock)
    {
        var actor = user.ToActor();
        var car = await db.Cars.FirstOrDefaultAsync(c => c.Id == id);
        if (car is null) return NotFound();
        if (car.Version != r.Version) return Reload();

        car.UpdateDraft(new CarFields(r.Title, r.Description, r.Source, r.Severity, r.Plant, r.Line, r.PartNumber, r.DueDate, r.OwnerId, r.ApproverId), actor);
        await db.SaveChangesAsync();
        return TypedResults.Ok(await Detail(car, actor, db, clock));
    }

    private static async Task<IResult> Transition(
        int id, TransitionRequest r, ClaimsPrincipal user, CarDbContext db, PlantClock clock, UserManager<AppUser> users, OutboxWriter outbox)
    {
        var actor = user.ToActor();
        var car = await db.Cars.FirstOrDefaultAsync(c => c.Id == id);
        if (car is null) return NotFound();
        if (car.Version != r.Version) return Reload();

        if (r.Transition == TransitionCode.T1 && car.Status == CarStatus.Draft && actor.UserId == car.InitiatorId)
        {
            // Decision D-004: the owner must hold Owner or Approver; the named approver must hold Approver.
            await RequireRole(users, car.OwnerId, "OwnerId", CarRoles.Owner, CarRoles.Approver);
            await RequireRole(users, car.ApproverId, "ApproverId", CarRoles.Approver);
        }

        car.Apply(r.Transition, actor,
            new TransitionInput(r.ContainmentAction, r.RootCause, r.CorrectiveActionPlan, r.VerificationNotes, r.Comment),
            clock.Today);

        await outbox.EnqueueAsync(car);
        await db.SaveChangesAsync();
        car.ClearEvents();
        return TypedResults.Ok(await Detail(car, actor, db, clock));
    }

    private static async Task<IResult> Reassign(
        int id, ReassignRequest r, ClaimsPrincipal user, CarDbContext db, PlantClock clock, UserManager<AppUser> users, OutboxWriter outbox)
    {
        var actor = user.ToActor();
        var car = await db.Cars.FirstOrDefaultAsync(c => c.Id == id);
        if (car is null) return NotFound();
        if (car.Version != r.Version) return Reload();

        await RequireRole(users, r.OwnerId, "OwnerId", CarRoles.Owner, CarRoles.Approver);
        car.ReassignOwner(r.OwnerId!, actor, r.Comment);

        await outbox.EnqueueAsync(car);
        await db.SaveChangesAsync();
        car.ClearEvents();
        return TypedResults.Ok(await Detail(car, actor, db, clock));
    }

    private static async Task<IResult> History(int id, CarDbContext db)
    {
        if (!await db.Cars.AnyAsync(c => c.Id == id)) return NotFound();
        var rows = await db.History.AsNoTracking().Where(h => h.CarId == id).OrderBy(h => h.Id).ToListAsync();
        var emails = await Emails(db, rows.Select(h => h.ActorId));
        return TypedResults.Ok(rows.Select(h => new HistoryEntry(
            h.Id, h.OccurredUtc, EmailOf(emails, h.ActorId) ?? h.ActorId, h.Action, h.FromStatus, h.ToStatus,
            h.Field, h.OldValue, h.NewValue, h.Comment, h.AttachmentId)));
    }

    // Helpers

    private static async Task<CarDetail> Detail(Car c, CarActor actor, CarDbContext db, PlantClock clock)
    {
        var emails = await Emails(db, [c.InitiatorId, c.OwnerId, c.ApproverId]);
        var final = Workflow.IsFinal(c.Status);
        return new CarDetail(
            c.Id, c.Number, c.Title, c.Description, c.Source, c.Severity, c.Plant, c.Line, c.PartNumber, c.DueDate, c.Status,
            c.InitiatorId, EmailOf(emails, c.InitiatorId), c.OwnerId, EmailOf(emails, c.OwnerId), c.ApproverId, EmailOf(emails, c.ApproverId),
            c.ContainmentAction, c.RootCause, c.CorrectiveActionPlan, c.VerificationNotes,
            c.IsOverdue(clock.Today), c.Version, c.CreatedUtc, c.UpdatedUtc,
            Workflow.Available(c, actor).ToArray(),
            CanEdit: c.Status == CarStatus.Draft && c.InitiatorId == actor.UserId,
            CanReassign: actor.IsApprover && !final,
            CanAddAttachments: !final && c.CanAddAttachment(actor));
    }

    public static async Task<Dictionary<string, string>> Emails(CarDbContext db, IEnumerable<string?> ids)
    {
        var wanted = ids.OfType<string>().Distinct().ToList();
        return await db.Users.Where(u => wanted.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Email ?? u.Id);
    }

    public static string? EmailOf(Dictionary<string, string> emails, string? id) =>
        id is not null && emails.TryGetValue(id, out var e) ? e : null;

    private static async Task RequireRole(UserManager<AppUser> users, string? userId, string field, params string[] anyOf)
    {
        if (string.IsNullOrWhiteSpace(userId)) throw DomainException.Missing(field);
        var u = await users.FindByIdAsync(userId)
            ?? throw new DomainException(DomainError.Validation, $"{field} is not a known user.", field);
        var roles = await users.GetRolesAsync(u);
        if (!roles.Any(anyOf.Contains))
            throw new DomainException(DomainError.Validation, $"{field} must be a user with the {string.Join(" or ", anyOf)} role.", field);
    }

    /// <summary>Roles nest (SEC-03): an Approver also counts as Owner and Initiator, an Owner as Initiator.</summary>
    private static string[] Nested(string[] roles) =>
        roles.Contains(CarRoles.Approver) ? CarRoles.All
        : roles.Contains(CarRoles.Owner) ? [CarRoles.Initiator, CarRoles.Owner]
        : roles;

    public static IResult NotFound() => Endpoints.Problem(StatusCodes.Status404NotFound, "CAR not found.");

    public static IResult Reload() => Endpoints.Problem(StatusCodes.Status409Conflict, Endpoints.ReloadMessage);
}
