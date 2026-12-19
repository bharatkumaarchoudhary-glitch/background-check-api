namespace BackgroundCheck.Domain;

public sealed class ScreeningCheck
{
    internal ScreeningCheck(CheckType type)
    {
        Id = Guid.NewGuid();
        Type = type;
        Status = CheckStatus.Pending;
    }

    public Guid Id { get; }

    public CheckType Type { get; }

    public CheckStatus Status { get; internal set; }

    public string? Summary { get; internal set; }

    public DateTimeOffset? CompletedAt { get; internal set; }

    public bool IsFinished => Status is CheckStatus.Clear or CheckStatus.Consider or CheckStatus.Cancelled;
}

public sealed record AuditEvent(DateTimeOffset At, string Actor, string Action, string Detail);

/// <summary>
/// A background screening order for one candidate, modelled on the US FCRA flow:
/// checks are worked and reported, a reviewer adjudicates any "consider" results, and an
/// adverse decision requires a pre-adverse notice and a response window before it can be
/// made final. Every state change is validated here and written to an append-only audit trail.
/// </summary>
public sealed class ScreeningOrder
{
    private readonly List<ScreeningCheck> _checks;
    private readonly List<AuditEvent> _audit = new();

    private ScreeningOrder(string employerReference, Candidate candidate, IEnumerable<CheckType> checkTypes, DateTimeOffset now)
    {
        Id = Guid.NewGuid();
        EmployerReference = employerReference;
        Candidate = candidate;
        CreatedAt = now;
        Status = OrderStatus.Submitted;
        _checks = checkTypes.Distinct().Select(t => new ScreeningCheck(t)).ToList();
    }

    public Guid Id { get; }

    public string EmployerReference { get; }

    public Candidate Candidate { get; }

    public DateTimeOffset CreatedAt { get; }

    public OrderStatus Status { get; private set; }

    /// <summary>Increments on every change; used for optimistic concurrency.</summary>
    public int Version { get; private set; }

    public DateTimeOffset? PreAdverseNoticeSentAt { get; private set; }

    /// <summary>Last day of the candidate's response window after a pre-adverse notice.</summary>
    public DateOnly? ResponseWindowEndsOn { get; private set; }

    public string? DisputeReason { get; private set; }

    public IReadOnlyList<ScreeningCheck> Checks => _checks;

    public IReadOnlyList<AuditEvent> AuditTrail => _audit;

    public bool IsTerminal => Status is OrderStatus.Completed or OrderStatus.AdverseActionFinal or OrderStatus.Cancelled;

    public static ScreeningOrder Create(
        string employerReference,
        Candidate candidate,
        IReadOnlyCollection<CheckType> checkTypes,
        string actor,
        DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(employerReference))
        {
            throw new DomainException("Employer reference is required.");
        }

        if (checkTypes.Count == 0)
        {
            throw new DomainException("An order needs at least one check.");
        }

        var order = new ScreeningOrder(employerReference.Trim(), candidate, checkTypes, now);
        order.Record(now, actor, "OrderSubmitted",
            $"{order._checks.Count} checks: {string.Join(", ", order._checks.Select(c => c.Type))}");
        return order;
    }

    public void StartCheck(Guid checkId, string actor, DateTimeOffset now)
    {
        EnsureStatus("start a check", OrderStatus.Submitted, OrderStatus.InProgress);
        var check = FindCheck(checkId);
        if (check.Status != CheckStatus.Pending)
        {
            throw new DomainException($"Check {check.Type} is {check.Status}; only pending checks can be started.");
        }

        check.Status = CheckStatus.InProgress;
        Status = OrderStatus.InProgress;
        Record(now, actor, "CheckStarted", check.Type.ToString());
    }

    public void RecordResult(Guid checkId, CheckResult result, string summary, string actor, DateTimeOffset now)
    {
        EnsureStatus("record a result", OrderStatus.Submitted, OrderStatus.InProgress);
        var check = FindCheck(checkId);
        if (check.IsFinished)
        {
            throw new DomainException($"Check {check.Type} already has a result ({check.Status}).");
        }

        if (string.IsNullOrWhiteSpace(summary))
        {
            throw new DomainException("A result summary is required.");
        }

        check.Status = result == CheckResult.Clear ? CheckStatus.Clear : CheckStatus.Consider;
        check.Summary = summary.Trim();
        check.CompletedAt = now;
        Status = OrderStatus.InProgress;
        Record(now, actor, "CheckCompleted", $"{check.Type}: {check.Status}");

        if (_checks.All(c => c.IsFinished))
        {
            Status = _checks.Any(c => c.Status == CheckStatus.Consider) ? OrderStatus.ReviewRequired : OrderStatus.Completed;
            Record(now, "system", "AllChecksFinished", $"Order is now {Status}");
        }
    }

    public void Adjudicate(
        AdjudicationDecision decision,
        string actor,
        DateTimeOffset now,
        BusinessCalendar calendar,
        int responseWindowBusinessDays)
    {
        EnsureStatus("adjudicate", OrderStatus.ReviewRequired);

        if (decision == AdjudicationDecision.Proceed)
        {
            Status = OrderStatus.Completed;
            Record(now, actor, "Adjudicated", "Proceed with candidate");
            return;
        }

        var today = DateOnly.FromDateTime(now.UtcDateTime);
        PreAdverseNoticeSentAt = now;
        ResponseWindowEndsOn = calendar.AddBusinessDays(today, responseWindowBusinessDays);
        Status = OrderStatus.PreAdverseAction;
        Record(now, actor, "PreAdverseNoticeSent",
            $"Copy of report and summary of rights sent; response window ends {ResponseWindowEndsOn:yyyy-MM-dd}");
    }

    public void OpenDispute(string reason, string actor, DateTimeOffset now)
    {
        EnsureStatus("open a dispute", OrderStatus.PreAdverseAction);
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new DomainException("A dispute reason is required.");
        }

        DisputeReason = reason.Trim();
        Status = OrderStatus.Disputed;
        Record(now, actor, "DisputeOpened", DisputeReason);
    }

    public void ResolveDispute(DisputeOutcome outcome, string actor, DateTimeOffset now)
    {
        EnsureStatus("resolve a dispute", OrderStatus.Disputed);

        if (outcome == DisputeOutcome.RecordCorrected)
        {
            foreach (var check in _checks.Where(c => c.Status == CheckStatus.Consider))
            {
                check.Status = CheckStatus.Clear;
                check.Summary = $"Corrected after dispute. Previously: {check.Summary}";
                check.CompletedAt = now;
            }

            Status = OrderStatus.Completed;
            Record(now, actor, "DisputeResolved", "Record corrected; adverse action withdrawn");
            return;
        }

        // The record stands. The candidate has had their say, so the employer may decide now.
        ResponseWindowEndsOn = DateOnly.FromDateTime(now.UtcDateTime).AddDays(-1);
        Status = OrderStatus.PreAdverseAction;
        Record(now, actor, "DisputeResolved", "Record confirmed after re-verification");
    }

    public void FinalizeAdverseAction(string actor, DateTimeOffset now)
    {
        EnsureStatus("send the final adverse action notice", OrderStatus.PreAdverseAction);

        var today = DateOnly.FromDateTime(now.UtcDateTime);
        if (ResponseWindowEndsOn is { } windowEnd && today <= windowEnd)
        {
            throw new DomainException(
                $"The candidate's response window is open until {windowEnd:yyyy-MM-dd}; final action is allowed from the next day.");
        }

        Status = OrderStatus.AdverseActionFinal;
        Record(now, actor, "FinalAdverseActionSent", "Final notice with summary of rights sent");
    }

    public void Cancel(string reason, string actor, DateTimeOffset now)
    {
        if (IsTerminal)
        {
            throw new DomainException($"Order is {Status} and can no longer be cancelled.");
        }

        foreach (var check in _checks.Where(c => !c.IsFinished))
        {
            check.Status = CheckStatus.Cancelled;
        }

        Status = OrderStatus.Cancelled;
        Record(now, actor, "OrderCancelled", string.IsNullOrWhiteSpace(reason) ? "No reason given" : reason.Trim());
    }

    private ScreeningCheck FindCheck(Guid checkId) =>
        _checks.FirstOrDefault(c => c.Id == checkId)
        ?? throw new DomainException($"Check {checkId} is not part of this order.");

    private void EnsureStatus(string action, params OrderStatus[] allowed)
    {
        if (!allowed.Contains(Status))
        {
            throw new DomainException($"Cannot {action} while the order is {Status}.");
        }
    }

    private void Record(DateTimeOffset at, string actor, string action, string detail)
    {
        Version++;
        _audit.Add(new AuditEvent(at, actor, action, detail));
    }
}
