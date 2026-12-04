namespace CarInADay.Domain;

/// <summary>Identity role names. Roles nest: Initiator, then Owner, then Approver (SEC-03).</summary>
public static class CarRoles
{
    public const string Initiator = "Car.Initiator";
    public const string Owner = "Car.Owner";
    public const string Approver = "Car.Approver";

    public static readonly string[] All = [Initiator, Owner, Approver];
}
