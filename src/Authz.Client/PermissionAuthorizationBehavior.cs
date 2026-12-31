using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Authz.Client;

/// <summary>
/// MediatR pipeline behavior enforcing <see cref="RequirePermissionAttribute"/>. Copied in form from
/// EstudioContable.Application/Common/Behaviours/TenantUserAuthorizationBehavior.cs
/// (MS-AUTHZ-SPEC.md §8, §9): a request with no attribute passes straight through; one with the
/// attribute and a missing permission logs a warning and throws.
///
/// Registration order matters in the host's own pipeline: this must run AFTER whatever behavior
/// resolves tenant/user context (TenantUserAuthorizationBehavior in estudio-contable-backend), since
/// <see cref="IAuthzRequestContextAccessor"/> depends on that context already being set. It does not see
/// stream requests: <see cref="PermissionAuthorizationStreamBehavior{TRequest,TResponse}"/> covers those.
/// </summary>
public class PermissionAuthorizationBehavior<TRequest, TResponse>(
    IAuthzClient authzClient,
    IAuthzRequestContextAccessor requestContextAccessor,
    IOptions<AuthzClientOptions> options,
    ILogger<PermissionAuthorizationBehavior<TRequest, TResponse>> logger)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        await PermissionCheck.EnsureAllowedAsync(
            typeof(TRequest), authzClient, requestContextAccessor, options.Value.DefaultTenantCode, logger, cancellationToken);

        return await next(cancellationToken);
    }
}
