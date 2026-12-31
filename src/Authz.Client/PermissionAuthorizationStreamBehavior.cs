using System.Runtime.CompilerServices;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Authz.Client;

/// <summary>
/// Enforces <see cref="RequirePermissionAttribute"/> on <see cref="IStreamRequest{TResponse}"/>, which
/// MediatR sends through a separate pipeline. The check runs before the handler produces anything.
/// </summary>
public class PermissionAuthorizationStreamBehavior<TRequest, TResponse>(
    IAuthzClient authzClient,
    IAuthzRequestContextAccessor requestContextAccessor,
    IOptions<AuthzClientOptions> options,
    ILogger<PermissionAuthorizationStreamBehavior<TRequest, TResponse>> logger)
    : IStreamPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    public async IAsyncEnumerable<TResponse> Handle(
        TRequest request, StreamHandlerDelegate<TResponse> next, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await PermissionCheck.EnsureAllowedAsync(
            typeof(TRequest), authzClient, requestContextAccessor, options.Value.DefaultTenantCode, logger, cancellationToken);

        await foreach (var item in next().WithCancellation(cancellationToken))
            yield return item;
    }
}
