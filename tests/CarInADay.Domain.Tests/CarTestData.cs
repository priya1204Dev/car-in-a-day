namespace CarInADay.Domain.Tests;

public static class CarTestData
{
    public static readonly DateOnly Today = new(2026, 12, 4);

    public static readonly CarActor Initiator = new("initiator-1", [CarRoles.Initiator]);
    public static readonly CarActor Owner = new("owner-1", [CarRoles.Owner]);
    public static readonly CarActor OtherOwner = new("owner-2", [CarRoles.Owner]);
    public static readonly CarActor Approver = new("approver-1", [CarRoles.Approver]);
    public static readonly CarActor OtherApprover = new("approver-2", [CarRoles.Approver]);

    public static CarFields Fields(DateOnly? due = null, string? description = "Porosity on frame welds") => new(
        "Weld porosity on frame batch AR-1042", description, "Internal audit", Severity.High,
        "Acme Rockets Plant 1", "Line 3", "AR-1042", due ?? Today.AddDays(7), Owner.UserId, Approver.UserId);

    public static readonly TransitionInput Full = new(
        "Quarantine batch", "Wire feed drift", "Recalibrate weekly", "Ten batches clean", "Reason given");

    public static (TransitionCode Code, CarActor Who)[] PathTo(CarStatus status) => status switch
    {
        CarStatus.Draft => [],
        CarStatus.Open => [(TransitionCode.T1, Initiator)],
        CarStatus.Containment => [.. PathTo(CarStatus.Open), (TransitionCode.T2, Owner)],
        CarStatus.RootCauseAnalysis => [.. PathTo(CarStatus.Containment), (TransitionCode.T3, Owner)],
        CarStatus.CorrectiveAction => [.. PathTo(CarStatus.RootCauseAnalysis), (TransitionCode.T4, Owner)],
        CarStatus.Verification => [.. PathTo(CarStatus.CorrectiveAction), (TransitionCode.T5, Owner)],
        CarStatus.Closed => [.. PathTo(CarStatus.Verification), (TransitionCode.T6, Approver)],
        CarStatus.Cancelled => [(TransitionCode.T8, Approver)],
        _ => throw new ArgumentOutOfRangeException(nameof(status)),
    };

    public static Car At(CarStatus status, CarFields? fields = null)
    {
        var car = Car.Create("CAR-2026-0021", fields ?? Fields(), Initiator);
        foreach (var (code, who) in PathTo(status)) car.Apply(code, who, Full, Today);
        Assert.Equal(status, car.Status);
        return car;
    }
}
