using CarInADay.Domain;

namespace CarInADay.Api.Contracts;

// API contract (K-03). The UI codes against these shapes. Times are UTC.
// Every write to a CAR sends Version; a mismatch returns 409 "Reload" (WF-08).

// Auth
public sealed record LoginRequest(string UserName, string Password);
public sealed record LoginResponse(string AccessToken, DateTime ExpiresUtc, string UserId, string Email, string[] Roles);

// Users (owner and approver dropdowns)
public sealed record UserSummary(string Id, string Email, string[] Roles);

// Cars
public sealed record CarListItem(
    int Id,
    string Number,
    string Title,
    Severity Severity,
    CarStatus Status,
    string InitiatorId,
    string? OwnerId,
    string? OwnerEmail,
    string? ApproverId,
    DateOnly? DueDate,
    bool IsOverdue,
    int? DaysUntilDue);

public sealed record CarDetail(
    int Id,
    string Number,
    string Title,
    string? Description,
    string? Source,
    Severity Severity,
    string? Plant,
    string? Line,
    string? PartNumber,
    DateOnly? DueDate,
    CarStatus Status,
    string InitiatorId,
    string? InitiatorEmail,
    string? OwnerId,
    string? OwnerEmail,
    string? ApproverId,
    string? ApproverEmail,
    string? ContainmentAction,
    string? RootCause,
    string? CorrectiveActionPlan,
    string? VerificationNotes,
    bool IsOverdue,
    int Version,
    DateTime CreatedUtc,
    DateTime UpdatedUtc,
    // What the signed-in user may do; the UI uses these to show buttons. The server still checks every action.
    TransitionCode[] AvailableTransitions,
    bool CanEdit,
    bool CanReassign,
    bool CanAddAttachments);

/// <summary>Create a Draft (WF-01). Owner and approver may be set now or before T1.</summary>
public sealed record CreateCarRequest(
    string? Title,
    string? Description,
    string? Source,
    Severity Severity,
    string? Plant,
    string? Line,
    string? PartNumber,
    DateOnly? DueDate,
    string? OwnerId,
    string? ApproverId);

/// <summary>Edit own Draft (WF-10).</summary>
public sealed record UpdateCarRequest(
    int Version,
    string? Title,
    string? Description,
    string? Source,
    Severity Severity,
    string? Plant,
    string? Line,
    string? PartNumber,
    DateOnly? DueDate,
    string? OwnerId,
    string? ApproverId);

/// <summary>One request shape for T1 to T8. Only the field the step needs is read.</summary>
public sealed record TransitionRequest(
    TransitionCode Transition,
    int Version,
    string? ContainmentAction,
    string? RootCause,
    string? CorrectiveActionPlan,
    string? VerificationNotes,
    string? Comment);

public sealed record ReassignRequest(int Version, string? OwnerId, string? Comment);

public sealed record HistoryEntry(
    long Id,
    DateTime OccurredUtc,
    string ActorEmail,
    string Action,
    CarStatus? FromStatus,
    CarStatus? ToStatus,
    string? Field,
    string? OldValue,
    string? NewValue,
    string? Comment,
    Guid? AttachmentId);

// Attachments
public sealed record AttachmentInfo(
    Guid Id,
    string OriginalName,
    string ContentType,
    long SizeBytes,
    string UploadedById,
    string UploadedByEmail,
    DateTime UploadedUtc);

// Dashboard (UI-02): open CARs only (not Closed or Cancelled).
public sealed record DashboardResponse(
    int Open,
    int Overdue,
    Dictionary<string, int> ByStatus,
    Dictionary<string, int> BySeverity);

// Dev-only views
public sealed record OutboxEntry(long Id, string Channel, string Recipient, string Template, string Status, int Attempts, string? LastError, DateTime CreatedUtc, DateTime? SentUtc);
