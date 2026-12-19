using BackgroundCheck.Domain;

namespace BackgroundCheck.Tests;

public class ScreeningOrderTests
{
    // Monday 7 December 2026, 10:00 UTC.
    private static readonly DateTimeOffset Monday = new(2026, 12, 7, 10, 0, 0, TimeSpan.Zero);
    private static readonly BusinessCalendar Calendar = new();

    private static ScreeningOrder NewOrder(params CheckType[] checks) => ScreeningOrder.Create(
        "REQ-1",
        new Candidate("Jordan Ellis", "jordan@example.com", new DateOnly(1990, 6, 15), "4821"),
        checks.Length > 0 ? checks : [CheckType.CriminalCounty, CheckType.EmploymentVerification],
        "recruiter",
        Monday);

    private static ScreeningOrder OrderAwaitingReview()
    {
        var order = NewOrder();
        order.RecordResult(order.Checks[0].Id, CheckResult.Consider, "Record found", "vendor", Monday);
        order.RecordResult(order.Checks[1].Id, CheckResult.Clear, "Verified", "vendor", Monday);
        return order;
    }

    [Fact]
    public void All_clear_results_complete_the_order()
    {
        var order = NewOrder();

        order.StartCheck(order.Checks[0].Id, "vendor", Monday);
        order.RecordResult(order.Checks[0].Id, CheckResult.Clear, "No records", "vendor", Monday);
        Assert.Equal(OrderStatus.InProgress, order.Status);

        order.RecordResult(order.Checks[1].Id, CheckResult.Clear, "Dates confirmed", "vendor", Monday);
        Assert.Equal(OrderStatus.Completed, order.Status);
    }

    [Fact]
    public void A_consider_result_sends_the_order_to_review()
    {
        Assert.Equal(OrderStatus.ReviewRequired, OrderAwaitingReview().Status);
    }

    [Fact]
    public void Duplicate_check_types_are_ordered_once()
    {
        var order = NewOrder(CheckType.DrugTest, CheckType.DrugTest, CheckType.CriminalNational);

        Assert.Equal(2, order.Checks.Count);
    }

    [Fact]
    public void A_result_cannot_be_recorded_twice()
    {
        var order = NewOrder();
        var checkId = order.Checks[0].Id;
        order.RecordResult(checkId, CheckResult.Clear, "No records", "vendor", Monday);

        var error = Assert.Throws<DomainException>(() =>
            order.RecordResult(checkId, CheckResult.Consider, "Changed mind", "vendor", Monday));
        Assert.Contains("already has a result", error.Message);
    }

    [Fact]
    public void Adjudication_is_only_allowed_once_results_need_review()
    {
        var order = NewOrder();

        Assert.Throws<DomainException>(() =>
            order.Adjudicate(AdjudicationDecision.Proceed, "adjudicator", Monday, Calendar, 5));
    }

    [Fact]
    public void Proceeding_after_review_completes_the_order()
    {
        var order = OrderAwaitingReview();

        order.Adjudicate(AdjudicationDecision.Proceed, "adjudicator", Monday, Calendar, 5);

        Assert.Equal(OrderStatus.Completed, order.Status);
    }

    [Fact]
    public void Pre_adverse_notice_opens_a_response_window_in_business_days()
    {
        var order = OrderAwaitingReview();

        order.Adjudicate(AdjudicationDecision.StartAdverseAction, "adjudicator", Monday, Calendar, 5);

        Assert.Equal(OrderStatus.PreAdverseAction, order.Status);
        Assert.Equal(Monday, order.PreAdverseNoticeSentAt);
        Assert.Equal(new DateOnly(2026, 12, 14), order.ResponseWindowEndsOn); // 5 business days after Monday 7th
    }

    [Fact]
    public void Final_adverse_action_is_blocked_until_the_window_has_passed()
    {
        var order = OrderAwaitingReview();
        order.Adjudicate(AdjudicationDecision.StartAdverseAction, "adjudicator", Monday, Calendar, 5);

        var lastDayOfWindow = new DateTimeOffset(2026, 12, 14, 23, 0, 0, TimeSpan.Zero);
        Assert.Throws<DomainException>(() => order.FinalizeAdverseAction("adjudicator", lastDayOfWindow));

        order.FinalizeAdverseAction("adjudicator", lastDayOfWindow.AddHours(2));
        Assert.Equal(OrderStatus.AdverseActionFinal, order.Status);
    }

    [Fact]
    public void A_corrected_record_after_dispute_clears_the_candidate()
    {
        var order = OrderAwaitingReview();
        order.Adjudicate(AdjudicationDecision.StartAdverseAction, "adjudicator", Monday, Calendar, 5);

        order.OpenDispute("Record belongs to someone else", "candidate via recruiter", Monday.AddDays(1));
        Assert.Equal(OrderStatus.Disputed, order.Status);
        Assert.Throws<DomainException>(() => order.FinalizeAdverseAction("adjudicator", Monday.AddDays(30)));

        order.ResolveDispute(DisputeOutcome.RecordCorrected, "adjudicator", Monday.AddDays(2));

        Assert.Equal(OrderStatus.Completed, order.Status);
        Assert.All(order.Checks, c => Assert.Equal(CheckStatus.Clear, c.Status));
        Assert.Contains("Corrected after dispute", order.Checks[0].Summary);
    }

    [Fact]
    public void A_confirmed_record_after_dispute_allows_final_action_immediately()
    {
        var order = OrderAwaitingReview();
        order.Adjudicate(AdjudicationDecision.StartAdverseAction, "adjudicator", Monday, Calendar, 5);
        order.OpenDispute("I believe this is wrong", "candidate via recruiter", Monday.AddDays(1));

        order.ResolveDispute(DisputeOutcome.RecordConfirmed, "adjudicator", Monday.AddDays(2));
        order.FinalizeAdverseAction("adjudicator", Monday.AddDays(2));

        Assert.Equal(OrderStatus.AdverseActionFinal, order.Status);
    }

    [Fact]
    public void Cancelling_cancels_unfinished_checks_and_is_final()
    {
        var order = NewOrder();
        order.RecordResult(order.Checks[0].Id, CheckResult.Clear, "No records", "vendor", Monday);

        order.Cancel("Candidate withdrew", "recruiter", Monday);

        Assert.Equal(OrderStatus.Cancelled, order.Status);
        Assert.Equal(CheckStatus.Clear, order.Checks[0].Status);
        Assert.Equal(CheckStatus.Cancelled, order.Checks[1].Status);
        Assert.Throws<DomainException>(() => order.Cancel("again", "recruiter", Monday));
    }

    [Fact]
    public void Every_change_is_audited_and_bumps_the_version()
    {
        var order = NewOrder();
        Assert.Equal(1, order.Version);

        order.StartCheck(order.Checks[0].Id, "County Records Partner (Vendor)", Monday);

        Assert.Equal(2, order.Version);
        var last = order.AuditTrail[^1];
        Assert.Equal("CheckStarted", last.Action);
        Assert.Equal("County Records Partner (Vendor)", last.Actor);
        Assert.Equal(Monday, last.At);
    }

    [Fact]
    public void An_order_needs_at_least_one_check()
    {
        Assert.Throws<DomainException>(() => ScreeningOrder.Create(
            "REQ-1",
            new Candidate("Jordan Ellis", "jordan@example.com", new DateOnly(1990, 6, 15), "4821"),
            Array.Empty<CheckType>(),
            "recruiter",
            Monday));
    }
}
