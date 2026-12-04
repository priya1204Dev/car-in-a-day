namespace CarInADay.Domain;

/// <summary>The signed-in user, taken from the server-side token, never from the request body.</summary>
public sealed record CarActor(string UserId, IReadOnlyCollection<string> Roles)
{
    public bool IsApprover => Roles.Contains(CarRoles.Approver);

    /// <summary>Roles nest (SEC-03): an Approver can do anything an Owner can.</summary>
    public bool HasOwnerRole => Roles.Contains(CarRoles.Owner) || IsApprover;

    public bool HasAnyCarRole => Roles.Any(r => CarRoles.All.Contains(r));
}
