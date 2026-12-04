namespace CarInADay.Domain;

public enum ActorRule
{
    /// <summary>Only the user who raised this CAR.</summary>
    CarInitiator,
    /// <summary>Only the currently assigned owner, even if the caller is an Approver.</summary>
    AssignedOwner,
    /// <summary>Any user holding Car.Approver, not only the named approver.</summary>
    AnyApprover,
}

public enum Requirement
{
    Nothing,
    OpenFields,
    ContainmentAction,
    RootCause,
    CorrectiveActionPlan,
    VerificationNotes,
    Comment,
}

/// <param name="From">null means any non-final status (T8).</param>
public sealed record TransitionRule(TransitionCode Code, CarStatus? From, CarStatus To, ActorRule Actor, Requirement Requires);

/// <summary>The eight allowed transitions. Anything not listed here is rejected (WF-07).</summary>
public static class Workflow
{
    public static readonly TransitionRule[] Rules =
    [
        new(TransitionCode.T1, CarStatus.Draft, CarStatus.Open, ActorRule.CarInitiator, Requirement.OpenFields),
        new(TransitionCode.T2, CarStatus.Open, CarStatus.Containment, ActorRule.AssignedOwner, Requirement.Nothing),
        new(TransitionCode.T3, CarStatus.Containment, CarStatus.RootCauseAnalysis, ActorRule.AssignedOwner, Requirement.ContainmentAction),
        new(TransitionCode.T4, CarStatus.RootCauseAnalysis, CarStatus.CorrectiveAction, ActorRule.AssignedOwner, Requirement.RootCause),
        new(TransitionCode.T5, CarStatus.CorrectiveAction, CarStatus.Verification, ActorRule.AssignedOwner, Requirement.CorrectiveActionPlan),
        new(TransitionCode.T6, CarStatus.Verification, CarStatus.Closed, ActorRule.AnyApprover, Requirement.VerificationNotes),
        new(TransitionCode.T7, CarStatus.Verification, CarStatus.CorrectiveAction, ActorRule.AnyApprover, Requirement.Comment),
        new(TransitionCode.T8, null, CarStatus.Cancelled, ActorRule.AnyApprover, Requirement.Comment),
    ];

    public static bool IsFinal(CarStatus status) => status is CarStatus.Closed or CarStatus.Cancelled;

    public static TransitionRule? Find(TransitionCode code, CarStatus from) =>
        Rules.FirstOrDefault(r => r.Code == code && (r.From == from || (r.From is null && !IsFinal(from))));

    /// <summary>Transitions the actor could attempt from this status; the UI uses it to show buttons.</summary>
    public static IEnumerable<TransitionCode> Available(Car car, CarActor actor) =>
        Rules.Where(r => Find(r.Code, car.Status) == r && car.IsActorAllowed(r.Actor, actor)).Select(r => r.Code);
}
