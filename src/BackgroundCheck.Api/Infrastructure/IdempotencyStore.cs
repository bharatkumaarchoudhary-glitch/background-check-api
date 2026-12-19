using System.Collections.Concurrent;

namespace BackgroundCheck.Api.Infrastructure;

/// <summary>
/// Remembers which order an Idempotency-Key created, so a client that retries a POST after
/// a timeout gets the original order back instead of a duplicate (and a duplicate charge).
/// </summary>
public interface IIdempotencyStore
{
    /// <summary>
    /// Runs <paramref name="create"/> only the first time a key is seen; concurrent and later
    /// calls with the same key get the same result.
    /// </summary>
    Task<(Guid OrderId, bool Created)> GetOrCreateAsync(string key, Func<Task<Guid>> create);
}

public sealed class InMemoryIdempotencyStore : IIdempotencyStore
{
    private readonly ConcurrentDictionary<string, Lazy<Task<Guid>>> _keys = new(StringComparer.Ordinal);

    public async Task<(Guid OrderId, bool Created)> GetOrCreateAsync(string key, Func<Task<Guid>> create)
    {
        var created = false;
        var lazy = _keys.GetOrAdd(key, _ => new Lazy<Task<Guid>>(() =>
        {
            created = true;
            return create();
        }));

        try
        {
            var id = await lazy.Value;
            return (id, created);
        }
        catch
        {
            // Let the client retry a request that failed (e.g. validation) with the same key.
            _keys.TryRemove(new KeyValuePair<string, Lazy<Task<Guid>>>(key, lazy));
            throw;
        }
    }
}
