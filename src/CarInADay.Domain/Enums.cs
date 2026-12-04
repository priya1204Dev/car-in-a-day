namespace CarInADay.Domain;

public enum CarStatus
{
    Draft,
    Open,
    Containment,
    RootCauseAnalysis,
    CorrectiveAction,
    Verification,
    Closed,
    Cancelled,
}

public enum Severity
{
    Low,
    Medium,
    High,
    Critical,
}

/// <summary>The eight allowed transitions (WF-02 to WF-07).</summary>
public enum TransitionCode
{
    T1, T2, T3, T4, T5, T6, T7, T8,
}
