using System.Net.Http.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Authz.Client;

public class AuthzClient(
    HttpClient httpClient,
    IMemoryCache cache,
    IOptions<AuthzClientOptions> options,
    ILogger<AuthzClient> logger) : IAuthzClient
{
    private readonly AuthzClientOptions _options = options.Value;
    private readonly PermissionLookups _lookups = PermissionLookups.For(cache);

    public async Task<IReadOnlyCollection<string>> GetEffectivePermissionsAsync(
        string tenantCode, string subjectId, CancellationToken cancellationToken = default)
    {
        var cacheKey = BuildCacheKey(tenantCode, subjectId);

        if (cache.TryGetValue(cacheKey, out IReadOnlyCollection<string>? cached) && cached is not null)
        {
            logger.LogDebug(
                "Cache hit for effective permissions (tenant {TenantCode}, subject {SubjectId})",
                tenantCode, subjectId);
            return cached;
        }

        logger.LogDebug(
            "Cache miss for effective permissions (tenant {TenantCode}, subject {SubjectId}) — calling ms-authz",
            tenantCode, subjectId);

        var lookup = _lookups.GetOrStart(
            cache,
            cacheKey,
            new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = _options.CacheTtl, Size = 1 },
            () => FetchAsync(tenantCode, subjectId));

        return await lookup.WaitAsync(cancellationToken);
    }

    public Task InvalidateAsync(string tenantCode, string subjectId, CancellationToken cancellationToken = default)
    {
        _lookups.Invalidate(cache, BuildCacheKey(tenantCode, subjectId));

        logger.LogDebug(
            "Invalidated cached effective permissions (tenant {TenantCode}, subject {SubjectId})",
            tenantCode, subjectId);

        return Task.CompletedTask;
    }

    private async Task<IReadOnlyCollection<string>> FetchAsync(string tenantCode, string subjectId)
    {
        var requestUri = $"me/permissions?tenant={Uri.EscapeDataString(tenantCode)}&subject={Uri.EscapeDataString(subjectId)}";
        using var response = await httpClient.GetAsync(requestUri);
        response.EnsureSuccessStatusCode();

        return await response.Content.ReadFromJsonAsync<List<string>>() ?? [];
    }

    private sealed record CacheKey(string TenantCode, string SubjectId);

    private static CacheKey BuildCacheKey(string tenantCode, string subjectId)
        => new(tenantCode, subjectId);
}
