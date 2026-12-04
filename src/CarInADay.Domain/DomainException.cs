namespace CarInADay.Domain;

public enum DomainError
{
    /// <summary>400: a required field is missing or invalid.</summary>
    Validation,
    /// <summary>403: the caller may not do this to this CAR.</summary>
    Forbidden,
    /// <summary>409: not allowed in the CAR's current status.</summary>
    NotAllowed,
}

public sealed class DomainException(DomainError kind, string message, string? field = null) : Exception(message)
{
    public DomainError Kind { get; } = kind;
    public string? Field { get; } = field;

    public static DomainException Missing(string field) =>
        new(DomainError.Validation, $"{field} is required.", field);
}
