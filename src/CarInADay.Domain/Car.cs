namespace CarInADay.Domain;

/// <summary>Values a user types into a Draft (WF-01, WF-10).</summary>
public sealed record CarFields(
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

/// <summary>Step fields sent with a transition request and saved with it.</summary>
public sealed record TransitionInput(
    string? ContainmentAction = null,
    string? RootCause = null,
    string? CorrectiveActionPlan = null,
    string? VerificationNotes = null,
    string? Comment = null);

/// <summary>Something that happened to a CAR. The DbContext turns each into a history row; notifications read them too.</summary>
public sealed record CarEvent(
    Guid Id,
    string Action,
    TransitionCode? Transition,
    CarStatus? FromStatus,
    CarStatus? ToStatus,
    string? Comment);

/// <summary>
/// The CAR aggregate. Every workflow rule lives here so no endpoint can skip it.
/// Errors: no matching rule -> NotAllowed (409); wrong actor -> Forbidden (403); missing field -> Validation (400).
/// </summary>
public sealed class Car
{
    public const int TitleMax = 200;
    public const int LongTextMax = 4000;
    public const int ShortTextMax = 100;

    public int Id { get; private set; }
    public string Number { get; private set; } = "";
    public string Title { get; private set; } = "";
    public string? Description { get; private set; }
    public string? Source { get; private set; }
    public Severity Severity { get; private set; }
    public string? Plant { get; private set; }
    public string? Line { get; private set; }
    public string? PartNumber { get; private set; }
    public DateOnly? DueDate { get; private set; }
    public CarStatus Status { get; private set; }
    public string InitiatorId { get; private set; } = "";
    public string? OwnerId { get; private set; }
    public string? ApproverId { get; private set; }
    public string? ContainmentAction { get; private set; }
    public string? RootCause { get; private set; }
    public string? CorrectiveActionPlan { get; private set; }
    public string? VerificationNotes { get; private set; }

    /// <summary>Concurrency token; the client sends it back on every write (WF-08).</summary>
    public int Version { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }

    private readonly List<CarEvent> _events = [];
    public IReadOnlyList<CarEvent> Events => _events;
    public void ClearEvents() => _events.Clear();

    private Car() { }

    /// <summary>Create a Draft (WF-01). Only the title is needed now; T1 checks the rest.</summary>
    public static Car Create(string number, CarFields fields, CarActor actor)
    {
        var car = new Car { Number = number, Status = CarStatus.Draft, InitiatorId = actor.UserId };
        car.SetFields(fields);
        car._events.Add(new CarEvent(Guid.NewGuid(), "Created", null, null, CarStatus.Draft, null));
        return car;
    }

    /// <summary>The initiator edits only their own CAR, and only in Draft (WF-10, SEC-04).</summary>
    public void UpdateDraft(CarFields fields, CarActor actor)
    {
        if (actor.UserId != InitiatorId)
            throw new DomainException(DomainError.Forbidden, "Only the initiator can edit this CAR.");
        if (Status != CarStatus.Draft)
            throw new DomainException(DomainError.NotAllowed, "A CAR can only be edited while it is in Draft.");
        SetFields(fields);
    }

    private void SetFields(CarFields f)
    {
        Title = Required(f.Title, "Title", TitleMax);
        Description = Optional(f.Description, "Description", LongTextMax);
        Source = Optional(f.Source, "Source", ShortTextMax);
        Severity = Enum.IsDefined(f.Severity) ? f.Severity : throw new DomainException(DomainError.Validation, "Severity is not valid.", "Severity");
        Plant = Optional(f.Plant, "Plant", ShortTextMax);
        Line = Optional(f.Line, "Line", ShortTextMax);
        PartNumber = Optional(f.PartNumber, "PartNumber", ShortTextMax);
        DueDate = f.DueDate;
        OwnerId = Blank(f.OwnerId) ? null : f.OwnerId;
        ApproverId = Blank(f.ApproverId) ? null : f.ApproverId;
    }

    /// <summary>Apply one of the eight transitions. <paramref name="plantToday"/> is today's date in plant time.</summary>
    public void Apply(TransitionCode code, CarActor actor, TransitionInput input, DateOnly plantToday)
    {
        var rule = Workflow.Find(code, Status)
            ?? throw new DomainException(DomainError.NotAllowed, $"Transition {code} is not allowed from {Status}.");

        if (!IsActorAllowed(rule.Actor, actor))
        {
            throw new DomainException(DomainError.Forbidden, rule.Actor switch
            {
                ActorRule.CarInitiator => "Only the initiator of this CAR can open it.",
                ActorRule.AssignedOwner => "Only the assigned owner can move this CAR through this step.",
                _ => "Only an Approver can do this.",
            });
        }

        string? comment = null;
        switch (rule.Requires)
        {
            case Requirement.OpenFields:
                RequireOpenFields(plantToday);
                break;
            case Requirement.ContainmentAction:
                ContainmentAction = StepField(input.ContainmentAction, ContainmentAction, "ContainmentAction");
                break;
            case Requirement.RootCause:
                RootCause = StepField(input.RootCause, RootCause, "RootCause");
                break;
            case Requirement.CorrectiveActionPlan:
                CorrectiveActionPlan = StepField(input.CorrectiveActionPlan, CorrectiveActionPlan, "CorrectiveActionPlan");
                break;
            case Requirement.VerificationNotes:
                VerificationNotes = StepField(input.VerificationNotes, VerificationNotes, "VerificationNotes");
                break;
            case Requirement.Comment:
                comment = Required(input.Comment, "Comment", LongTextMax);
                break;
        }

        // A comment is optional on other steps but still recorded.
        comment ??= Optional(input.Comment, "Comment", LongTextMax);

        var from = Status;
        Status = rule.To;
        _events.Add(new CarEvent(Guid.NewGuid(), "Transition", code, from, rule.To, comment));
    }

    /// <summary>An Approver reassigns the owner (WF-09). The caller checks the new owner holds Owner or Approver.</summary>
    public void ReassignOwner(string newOwnerId, CarActor actor, string? comment)
    {
        if (!actor.IsApprover)
            throw new DomainException(DomainError.Forbidden, "Only an Approver can reassign the owner.");
        if (Workflow.IsFinal(Status))
            throw new DomainException(DomainError.NotAllowed, $"A {Status} CAR cannot be reassigned.");
        if (Blank(newOwnerId))
            throw DomainException.Missing("OwnerId");
        if (newOwnerId == OwnerId)
            throw new DomainException(DomainError.Validation, "That user is already the owner.", "OwnerId");

        OwnerId = newOwnerId;
        _events.Add(new CarEvent(Guid.NewGuid(), "Reassigned", null, Status, Status,
            Optional(comment, "Comment", LongTextMax)));
    }

    /// <summary>Attachments may be added or removed unless the CAR is Closed or Cancelled (ATT-06, ATT-07).</summary>
    public bool CanAddAttachment(CarActor actor) =>
        actor.UserId == InitiatorId || actor.UserId == OwnerId || actor.IsApprover;

    /// <summary>A CAR due today is not overdue; it becomes overdue the next plant day (decision D-006).</summary>
    public bool IsOverdue(DateOnly plantToday) =>
        DueDate is { } due && due < plantToday && Status != CarStatus.Draft && !Workflow.IsFinal(Status);

    internal bool IsActorAllowed(ActorRule rule, CarActor actor) => rule switch
    {
        ActorRule.CarInitiator => actor.UserId == InitiatorId,
        ActorRule.AssignedOwner => OwnerId is not null && actor.UserId == OwnerId && actor.HasOwnerRole,
        ActorRule.AnyApprover => actor.IsApprover,
        _ => false,
    };

    private void RequireOpenFields(DateOnly plantToday)
    {
        Required(Title, "Title", TitleMax);
        Required(Description, "Description", LongTextMax);
        Required(Source, "Source", ShortTextMax);
        Required(Plant, "Plant", ShortTextMax);
        if (Blank(OwnerId)) throw DomainException.Missing("OwnerId");
        if (Blank(ApproverId)) throw DomainException.Missing("ApproverId");
        if (DueDate is null) throw DomainException.Missing("DueDate");
        if (DueDate < plantToday)
            throw new DomainException(DomainError.Validation, "Due date must be today or later.", "DueDate");
    }

    /// <summary>Use the value sent with the request; otherwise keep what is saved (T7 keeps the plan for revision).</summary>
    private static string StepField(string? sent, string? saved, string field) =>
        Required(Blank(sent) ? saved : sent, field, LongTextMax);

    private static string Required(string? value, string field, int max) =>
        Blank(value) ? throw DomainException.Missing(field) : Optional(value, field, max)!;

    private static string? Optional(string? value, string field, int max)
    {
        if (Blank(value)) return null;
        var trimmed = value!.Trim();
        return trimmed.Length > max
            ? throw new DomainException(DomainError.Validation, $"{field} must be {max} characters or fewer.", field)
            : trimmed;
    }

    /// <summary>Whitespace-only text counts as missing.</summary>
    private static bool Blank(string? value) => string.IsNullOrWhiteSpace(value);
}
