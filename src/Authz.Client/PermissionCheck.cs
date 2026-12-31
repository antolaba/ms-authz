using Authz.Client.Exceptions;
using Authz.Client.Extensions;
using Microsoft.Extensions.Logging;

namespace Authz.Client;

/// <summary>The one permission check behind both the request and the stream pipeline behaviors.</summary>
internal static class PermissionCheck
{
    public static async Task EnsureAllowedAsync(
        Type requestType,
        IAuthzClient authzClient,
        IAuthzRequestContextAccessor requestContextAccessor,
        string? defaultTenantCode,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        if (!requestType.RequiresPermission())
            return;

        var requiredCodes = requestType.GetRequiredPermissionCodes();

        if (requiredCodes.Length == 0 || requiredCodes.Any(string.IsNullOrWhiteSpace))
            throw new InvalidOperationException(
                $"[RequirePermission] on {requestType.Name} must declare at least one permission code and no blank ones.");

        var tenantCode = requestContextAccessor.TenantCode ?? defaultTenantCode;
        var subjectId = requestContextAccessor.SubjectId;

        if (string.IsNullOrEmpty(tenantCode) || string.IsNullOrEmpty(subjectId))
        {
            logger.LogWarning(
                "Denying {RequestType}: no tenant/subject context available to evaluate required permission(s) {RequiredCodes}",
                requestType.Name, requiredCodes);
            throw new AuthzForbiddenAccessException(
                $"No authenticated tenant/subject context to evaluate required permissions for {requestType.Name}.");
        }

        var effectivePermissions = await authzClient.GetEffectivePermissionsAsync(tenantCode, subjectId, cancellationToken);
        var missingCodes = requiredCodes.Where(code => !effectivePermissions.Contains(code)).ToArray();

        if (missingCodes.Length > 0)
        {
            logger.LogWarning(
                "Denying {RequestType} for subject {SubjectId} in tenant {TenantCode}: missing permission(s) {MissingCodes}",
                requestType.Name, subjectId, tenantCode, missingCodes);
            throw new AuthzForbiddenAccessException(
                $"Subject is missing required permission(s): {string.Join(", ", missingCodes)}.");
        }

        logger.LogDebug(
            "Authorized {RequestType} for subject {SubjectId} in tenant {TenantCode}: required permission(s) {RequiredCodes} present",
            requestType.Name, subjectId, tenantCode, requiredCodes);
    }
}
