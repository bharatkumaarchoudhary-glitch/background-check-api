using BackgroundCheck.Api.Infrastructure;
using BackgroundCheck.Domain;

namespace BackgroundCheck.Tests;

public class BusinessCalendarTests
{
    [Theory]
    [InlineData("2026-12-07", 5, "2026-12-14")] // Monday + 5 -> next Monday
    [InlineData("2026-12-11", 1, "2026-12-14")] // Friday + 1 -> Monday
    [InlineData("2026-12-12", 1, "2026-12-14")] // Saturday + 1 -> Monday
    [InlineData("2026-12-07", 0, "2026-12-07")]
    public void Adds_business_days_skipping_weekends(string start, int days, string expected)
    {
        var result = new BusinessCalendar().AddBusinessDays(DateOnly.Parse(start), days);

        Assert.Equal(DateOnly.Parse(expected), result);
    }

    [Fact]
    public void Skips_configured_holidays()
    {
        var calendar = new BusinessCalendar([new DateOnly(2026, 12, 25)]);

        // Monday 21 Dec + 5 business days: 22, 23, 24, (25 is a holiday), 28, 29.
        Assert.Equal(new DateOnly(2026, 12, 29), calendar.AddBusinessDays(new DateOnly(2026, 12, 21), 5));
    }
}

public class CandidateTests
{
    [Theory]
    [InlineData("123")]
    [InlineData("12345")]
    [InlineData("12a4")]
    public void Rejects_anything_but_four_digits_of_national_id(string last4)
    {
        Assert.Throws<DomainException>(() =>
            new Candidate("Jordan Ellis", "jordan@example.com", new DateOnly(1990, 6, 15), last4));
    }

    [Fact]
    public void ToString_never_prints_personal_data()
    {
        var candidate = new Candidate("Jordan Ellis", "jordan@example.com", new DateOnly(1990, 6, 15), "4821");

        var text = candidate.ToString();

        Assert.DoesNotContain("Jordan", text);
        Assert.DoesNotContain("example.com", text);
        Assert.DoesNotContain("1990", text);
        Assert.Contains("***-**-4821", text);
    }
}

public class InfrastructureTests
{
    private static ScreeningOrder NewOrder() => ScreeningOrder.Create(
        "REQ-1",
        new Candidate("Jordan Ellis", "jordan@example.com", new DateOnly(1990, 6, 15), "4821"),
        [CheckType.DrugTest],
        "recruiter",
        DateTimeOffset.UtcNow);

    [Fact]
    public async Task Update_with_a_stale_version_is_rejected_and_changes_nothing()
    {
        var repository = new InMemoryOrderRepository();
        var order = NewOrder();
        await repository.AddAsync(order, CancellationToken.None);

        await Assert.ThrowsAsync<ConcurrencyException>(() => repository.UpdateAsync(
            order.Id, expectedVersion: 99, o => o.Cancel("x", "recruiter", DateTimeOffset.UtcNow), CancellationToken.None));

        Assert.Equal(OrderStatus.Submitted, order.Status);
    }

    [Fact]
    public async Task Update_of_an_unknown_order_returns_null()
    {
        var repository = new InMemoryOrderRepository();

        var result = await repository.UpdateAsync(Guid.NewGuid(), null, _ => { }, CancellationToken.None);

        Assert.Null(result);
    }

    [Fact]
    public async Task Concurrent_requests_with_one_idempotency_key_create_one_order()
    {
        var store = new InMemoryIdempotencyStore();
        var creations = 0;

        var calls = Enumerable.Range(0, 20).Select(_ => store.GetOrCreateAsync("same-key", async () =>
        {
            Interlocked.Increment(ref creations);
            await Task.Delay(10);
            return Guid.NewGuid();
        }));
        var results = await Task.WhenAll(calls);

        Assert.Equal(1, creations);
        Assert.Single(results.Select(r => r.OrderId).Distinct());
        Assert.Single(results, r => r.Created);
    }

    [Fact]
    public async Task A_failed_creation_can_be_retried_with_the_same_key()
    {
        var store = new InMemoryIdempotencyStore();

        await Assert.ThrowsAsync<DomainException>(() =>
            store.GetOrCreateAsync("key", () => throw new DomainException("bad input")));
        var (id, created) = await store.GetOrCreateAsync("key", () => Task.FromResult(Guid.NewGuid()));

        Assert.True(created);
        Assert.NotEqual(Guid.Empty, id);
    }
}
