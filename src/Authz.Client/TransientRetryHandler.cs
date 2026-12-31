using Microsoft.Extensions.Logging;

namespace Authz.Client;

/// <summary>
/// Retries reads against ms-authz twice on a connection failure or a 5xx, so a restart does not fail
/// the host's requests. Writes are never retried: the first attempt may have been applied, and
/// repeating a role replace could undo a newer one. <see cref="AuthzClientOptions.RequestTimeout"/>
/// bounds all the attempts together.
/// </summary>
internal sealed class TransientRetryHandler(ILogger<TransientRetryHandler> logger) : DelegatingHandler
{
    private static readonly TimeSpan[] Delays = [TimeSpan.FromMilliseconds(250), TimeSpan.FromSeconds(1)];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method != HttpMethod.Get)
            return await base.SendAsync(request, cancellationToken);

        foreach (var delay in Delays)
        {
            try
            {
                var response = await base.SendAsync(request, cancellationToken);
                if ((int)response.StatusCode < 500)
                    return response;

                logger.LogWarning("ms-authz answered {StatusCode}; retrying in {Delay} ms",
                    (int)response.StatusCode, delay.TotalMilliseconds);
                response.Dispose();
            }
            catch (HttpRequestException ex)
            {
                logger.LogWarning(ex, "Could not reach ms-authz; retrying in {Delay} ms", delay.TotalMilliseconds);
            }

            await Task.Delay(delay, cancellationToken);
        }

        return await base.SendAsync(request, cancellationToken);
    }
}
