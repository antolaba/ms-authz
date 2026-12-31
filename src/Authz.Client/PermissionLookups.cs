using System.Runtime.CompilerServices;
using Microsoft.Extensions.Caching.Memory;

namespace Authz.Client;

/// <summary>
/// Lookups to ms-authz currently in flight for one <see cref="IMemoryCache"/>. Callers asking for the
/// same subject share one request, and invalidating a subject detaches its running lookup, so an answer
/// read before a role change never reaches the cache afterwards.
/// </summary>
internal sealed class PermissionLookups
{
    private static readonly ConditionalWeakTable<IMemoryCache, PermissionLookups> PerCache = new();

    private readonly Lock _sync = new();
    private readonly Dictionary<object, Lookup> _running = [];

    public static PermissionLookups For(IMemoryCache cache) => PerCache.GetValue(cache, _ => new PermissionLookups());

    public Task<IReadOnlyCollection<string>> GetOrStart(
        IMemoryCache cache,
        object key,
        MemoryCacheEntryOptions entryOptions,
        Func<Task<IReadOnlyCollection<string>>> fetch)
    {
        lock (_sync)
        {
            if (cache.TryGetValue(key, out IReadOnlyCollection<string>? cached) && cached is not null)
                return Task.FromResult(cached);

            if (_running.TryGetValue(key, out var running))
                return running.Result;

            var lookup = new Lookup();
            _running[key] = lookup;
            lookup.Result = Task.Run(() => RunAsync(lookup, cache, key, entryOptions, fetch));
            _ = lookup.Result.ContinueWith(
                t => t.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            return lookup.Result;
        }
    }

    public void Invalidate(IMemoryCache cache, object key)
    {
        lock (_sync)
        {
            _running.Remove(key);
            cache.Remove(key);
        }
    }

    private async Task<IReadOnlyCollection<string>> RunAsync(
        Lookup lookup,
        IMemoryCache cache,
        object key,
        MemoryCacheEntryOptions entryOptions,
        Func<Task<IReadOnlyCollection<string>>> fetch)
    {
        try
        {
            var permissions = await fetch();

            lock (_sync)
            {
                if (IsCurrent(lookup, key))
                    cache.Set(key, permissions, entryOptions);
            }

            return permissions;
        }
        finally
        {
            lock (_sync)
            {
                if (IsCurrent(lookup, key))
                    _running.Remove(key);
            }
        }
    }

    private bool IsCurrent(Lookup lookup, object key)
        => _running.TryGetValue(key, out var current) && ReferenceEquals(current, lookup);

    private sealed class Lookup
    {
        public Task<IReadOnlyCollection<string>> Result { get; set; } = null!;
    }
}
