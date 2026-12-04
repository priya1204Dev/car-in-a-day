using System.Security.Claims;
using System.Security.Cryptography;
using CarInADay.Api.Auth;
using CarInADay.Api.Contracts;
using CarInADay.Domain;
using CarInADay.Infrastructure;
using CarInADay.Infrastructure.Attachments;
using CarInADay.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CarInADay.Api.Endpoints;

public static class AttachmentEndpoints
{
    public const string TooLarge = "Files must be 25 MB or smaller.";

    public static void MapAttachmentEndpoints(this RouteGroupBuilder api)
    {
        var files = api.MapGroup("/cars/{id:int}/attachments").WithTags("Attachments");
        files.MapGet("/", List);
        files.MapPost("/", Upload)
            .WithMetadata(new RequestSizeLimitAttribute(AttachmentRules.MaxRequestBytes))
            .WithMetadata(new RequestFormLimitsAttribute { MultipartBodyLengthLimit = AttachmentRules.MaxRequestBytes })
            .Accepts<IFormFile>("multipart/form-data")
            .RequireRateLimiting(RateLimits.Upload);
        files.MapGet("/{attId:guid}", Download);
        files.MapDelete("/{attId:guid}", Remove);
    }

    private static async Task<IResult> List(int id, CarDbContext db)
    {
        if (!await db.Cars.AnyAsync(c => c.Id == id)) return CarEndpoints.NotFound();
        var rows = await db.Attachments.AsNoTracking()
            .Where(a => a.CarId == id && a.DeletedUtc == null)
            .OrderBy(a => a.UploadedUtc)
            .ToListAsync();
        var emails = await CarEndpoints.Emails(db, rows.Select(a => a.UploadedById));
        return TypedResults.Ok(rows.Select(a => Info(a, CarEndpoints.EmailOf(emails, a.UploadedById))));
    }

    /// <summary>
    /// Checks run cheapest first: who and status, then size, count, extension and content.
    /// The upload goes to a temporary file; nothing reaches the store unless every check passes.
    /// </summary>
    private static async Task<IResult> Upload(
        int id, HttpRequest request, ClaimsPrincipal user, CarDbContext db, IAttachmentStore store, PlantClock clock, CancellationToken ct)
    {
        var actor = user.ToActor();
        var car = await db.Cars.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct);
        if (car is null) return CarEndpoints.NotFound();
        if (!car.CanAddAttachment(actor))
            return Endpoints.Problem(StatusCodes.Status403Forbidden, "Only the initiator, the assigned owner or an Approver can add files to this CAR.");
        if (Workflow.IsFinal(car.Status))
            return Endpoints.Problem(StatusCodes.Status409Conflict, $"Files cannot be added to a {car.Status} CAR.");

        // 1. Refuse an oversized request before reading it.
        if (request.ContentLength > AttachmentRules.MaxRequestBytes)
            return Endpoints.Problem(StatusCodes.Status413PayloadTooLarge, TooLarge);

        IFormFile? file;
        try
        {
            if (!request.HasFormContentType)
                return Endpoints.Problem(StatusCodes.Status400BadRequest, "Send the file as multipart/form-data in a field named 'file'.");
            var form = await request.ReadFormAsync(ct);
            file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
        }
        catch (Exception ex) when (ex is BadHttpRequestException or InvalidDataException)
        {
            return Endpoints.Problem(StatusCodes.Status413PayloadTooLarge, TooLarge);
        }

        if (file is null || file.Length == 0)
            return Endpoints.Problem(StatusCodes.Status400BadRequest, "No file was sent, or the file is empty.");

        var name = Path.GetFileName(file.FileName);

        // 2. Size (ATT-01).
        if (file.Length > AttachmentRules.MaxBytes)
            return Endpoints.Problem(StatusCodes.Status413PayloadTooLarge, TooLarge, $"{name} is too large.");

        // 3. Count (ATT-02). Soft-deleted files do not count.
        var active = await db.Attachments.CountAsync(a => a.CarId == id && a.DeletedUtc == null, ct);
        if (active >= AttachmentRules.MaxActivePerCar)
            return Endpoints.Problem(StatusCodes.Status409Conflict, $"A CAR can have at most {AttachmentRules.MaxActivePerCar} files. Remove one before adding {name}.");

        // 4. Extension (ATT-03).
        var extension = Path.GetExtension(name);
        if (!AttachmentRules.IsAllowedExtension(name))
            return Endpoints.Problem(StatusCodes.Status400BadRequest, $"{name}: this file type is not allowed. Allowed: {AttachmentRules.AllowedList}.");

        // 5. Content must match the extension, so a renamed file fails.
        await using var temp = new FileStream(Path.GetTempFileName(), FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920,
            FileOptions.DeleteOnClose | FileOptions.Asynchronous);
        await file.CopyToAsync(temp, ct);
        if (!AttachmentRules.ContentMatches(extension, temp))
            return Endpoints.Problem(StatusCodes.Status400BadRequest, $"{name}: the file's content does not match its {extension} extension.");

        temp.Position = 0;
        var sha = Convert.ToHexStringLower(await SHA256.HashDataAsync(temp, ct));

        var storedName = await store.SaveAsync(temp, ct);
        var attachment = new Attachment
        {
            Id = Guid.NewGuid(),
            CarId = id,
            StoredName = storedName,
            OriginalName = name,
            ContentType = AttachmentRules.ContentTypes[extension],
            SizeBytes = file.Length,
            Sha256 = sha,
            UploadedById = actor.UserId,
            UploadedUtc = clock.UtcNow,
        };
        db.Attachments.Add(attachment);
        try
        {
            await db.SaveChangesAsync(ct); // the row and its history entry commit together (AUD-03)
        }
        catch
        {
            store.Delete(storedName);
            throw;
        }

        var emails = await CarEndpoints.Emails(db, [actor.UserId]);
        return TypedResults.Created($"/api/cars/{id}/attachments/{attachment.Id}", Info(attachment, CarEndpoints.EmailOf(emails, actor.UserId)));
    }

    /// <summary>Streams through the API after the role check (ATT-05). There are no public links.</summary>
    private static async Task<IResult> Download(int id, Guid attId, HttpResponse response, CarDbContext db, IAttachmentStore store)
    {
        var a = await db.Attachments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == attId && x.CarId == id && x.DeletedUtc == null);
        if (a is null) return Endpoints.Problem(StatusCodes.Status404NotFound, "File not found.");

        response.Headers["X-Content-Type-Options"] = "nosniff";
        return TypedResults.Stream(store.OpenRead(a.StoredName), a.ContentType, a.OriginalName);
    }

    /// <summary>The uploader or an Approver can remove (ATT-07). Soft delete: the file is kept for audit.</summary>
    private static async Task<IResult> Remove(int id, Guid attId, ClaimsPrincipal user, CarDbContext db, PlantClock clock)
    {
        var actor = user.ToActor();
        var car = await db.Cars.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id);
        if (car is null) return CarEndpoints.NotFound();
        var a = await db.Attachments.FirstOrDefaultAsync(x => x.Id == attId && x.CarId == id && x.DeletedUtc == null);
        if (a is null) return Endpoints.Problem(StatusCodes.Status404NotFound, "File not found.");
        if (a.UploadedById != actor.UserId && !actor.IsApprover)
            return Endpoints.Problem(StatusCodes.Status403Forbidden, "Only the person who uploaded this file or an Approver can remove it.");
        if (Workflow.IsFinal(car.Status))
            return Endpoints.Problem(StatusCodes.Status409Conflict, $"Files cannot be removed from a {car.Status} CAR.");

        a.DeletedById = actor.UserId;
        a.DeletedUtc = clock.UtcNow;
        await db.SaveChangesAsync();
        return TypedResults.NoContent();
    }

    private static AttachmentInfo Info(Attachment a, string? email) =>
        new(a.Id, a.OriginalName, a.ContentType, a.SizeBytes, a.UploadedById, email ?? a.UploadedById, a.UploadedUtc);
}
