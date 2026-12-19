namespace BackgroundCheck.Domain;

public enum CheckType
{
    CriminalCounty,
    CriminalNational,
    SexOffenderRegistry,
    EmploymentVerification,
    EducationVerification,
    DrugTest,
    MotorVehicleRecord
}

public enum CheckStatus
{
    Pending,
    InProgress,
    Clear,
    Consider,
    Cancelled
}

/// <summary>Result reported by a researcher or data vendor for one check.</summary>
public enum CheckResult
{
    Clear,
    Consider
}

public enum OrderStatus
{
    /// <summary>Created; no check has started yet.</summary>
    Submitted,

    /// <summary>At least one check is being worked.</summary>
    InProgress,

    /// <summary>All checks finished and at least one needs a human decision.</summary>
    ReviewRequired,

    /// <summary>All checks clear, or the reviewer decided to proceed.</summary>
    Completed,

    /// <summary>Pre-adverse action notice sent; the candidate's response window is open.</summary>
    PreAdverseAction,

    /// <summary>The candidate disputed the report; affected checks are re-verified.</summary>
    Disputed,

    /// <summary>Final adverse action notice sent. Terminal.</summary>
    AdverseActionFinal,

    /// <summary>Cancelled by the employer. Terminal.</summary>
    Cancelled
}

public enum AdjudicationDecision
{
    Proceed,
    StartAdverseAction
}

public enum DisputeOutcome
{
    /// <summary>Re-verification confirmed the original record.</summary>
    RecordConfirmed,

    /// <summary>The record was wrong or belonged to someone else and has been corrected.</summary>
    RecordCorrected
}
