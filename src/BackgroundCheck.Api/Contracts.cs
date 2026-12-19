using BackgroundCheck.Domain;

namespace BackgroundCheck.Api;

public sealed record CandidateInput(string FullName, string Email, DateOnly DateOfBirth, string NationalIdLast4);

public sealed record CreateOrderRequest(string EmployerReference, CandidateInput Candidate, List<CheckType> Checks);

public sealed record CheckResultRequest(CheckResult Result, string Summary);

public sealed record AdjudicationRequest(AdjudicationDecision Decision);

public sealed record DisputeRequest(string Reason);

public sealed record ResolveDisputeRequest(DisputeOutcome Outcome);

public sealed record CancelRequest(string? Reason);

public sealed record CheckView(Guid Id, CheckType Type, CheckStatus Status, string? Summary, DateTimeOffset? CompletedAt);

/// <summary>
/// What the API returns for an order. Personal data is minimised: the employer sees the
/// name and a masked national ID, never the date of birth or email.
/// </summary>
public sealed record OrderView(
    Guid Id,
    string EmployerReference,
    string CandidateName,
    string CandidateNationalId,
    OrderStatus Status,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset? PreAdverseNoticeSentAt,
    DateOnly? ResponseWindowEndsOn,
    IReadOnlyList<CheckView> Checks)
{
    public static OrderView From(ScreeningOrder o) => new(
        o.Id,
        o.EmployerReference,
        o.Candidate.FullName,
        o.Candidate.MaskedNationalId,
        o.Status,
        o.Version,
        o.CreatedAt,
        o.PreAdverseNoticeSentAt,
        o.ResponseWindowEndsOn,
        o.Checks.Select(c => new CheckView(c.Id, c.Type, c.Status, c.Summary, c.CompletedAt)).ToList());
}

public sealed class ScreeningRulesOptions
{
    /// <summary>Business days the candidate has to respond after a pre-adverse notice.</summary>
    public int ResponseWindowBusinessDays { get; set; } = 5;

    public List<DateOnly> Holidays { get; set; } = new();
}
