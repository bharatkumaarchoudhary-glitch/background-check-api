using System.Collections.Concurrent;
using BackgroundCheck.Domain;

namespace BackgroundCheck.Api.Infrastructure;

public interface IOrderRepository
{
    Task AddAsync(ScreeningOrder order, CancellationToken ct);

    Task<ScreeningOrder?> GetAsync(Guid id, CancellationToken ct);

    /// <summary>
    /// Applies <paramref name="change"/> to the order as one atomic unit. If
    /// <paramref name="expectedVersion"/> is given and the stored version differs,
    /// nothing is changed and <see cref="ConcurrencyException"/> is thrown.
    /// With a database this is an UPDATE ... WHERE id = @id AND version = @expectedVersion.
    /// </summary>
    Task<ScreeningOrder?> UpdateAsync(Guid id, int? expectedVersion, Action<ScreeningOrder> change, CancellationToken ct);
}

public sealed class ConcurrencyException(int expected, int actual)
    : Exception($"The order was changed by someone else (expected version {expected}, current version {actual}).");

/// <summary>
/// In-memory store for local development and tests. Changes to one order are serialised
/// with a per-order lock, so two requests can never interleave on the same order.
/// </summary>
public sealed class InMemoryOrderRepository : IOrderRepository
{
    private readonly ConcurrentDictionary<Guid, (ScreeningOrder Order, SemaphoreSlim Gate)> _orders = new();

    public Task AddAsync(ScreeningOrder order, CancellationToken ct)
    {
        if (!_orders.TryAdd(order.Id, (order, new SemaphoreSlim(1, 1))))
        {
            throw new InvalidOperationException($"Order {order.Id} already exists.");
        }

        return Task.CompletedTask;
    }

    public Task<ScreeningOrder?> GetAsync(Guid id, CancellationToken ct) =>
        Task.FromResult(_orders.TryGetValue(id, out var entry) ? entry.Order : null);

    public async Task<ScreeningOrder?> UpdateAsync(
        Guid id, int? expectedVersion, Action<ScreeningOrder> change, CancellationToken ct)
    {
        if (!_orders.TryGetValue(id, out var entry))
        {
            return null;
        }

        await entry.Gate.WaitAsync(ct);
        try
        {
            if (expectedVersion is { } expected && expected != entry.Order.Version)
            {
                throw new ConcurrencyException(expected, entry.Order.Version);
            }

            change(entry.Order);
            return entry.Order;
        }
        finally
        {
            entry.Gate.Release();
        }
    }
}
