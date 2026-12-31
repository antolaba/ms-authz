using Microsoft.Extensions.Logging;
using MsAuthz.Application.Common.Exceptions;
using MsAuthz.Application.Interfaces;
using OpenFga.Sdk.Client;
using OpenFga.Sdk.Client.Model;
using OpenFga.Sdk.Exceptions;

namespace MsAuthz.Infrastructure.OpenFga;

/// <summary>
/// The only class in ms-authz that reads or writes OpenFGA tuples. Everything else goes through
/// <see cref="IOpenFgaGateway"/>.
/// </summary>
public class OpenFgaGateway(OpenFgaClient client, ILogger<OpenFgaGateway> logger) : IOpenFgaGateway
{
    /// <summary>
    /// OpenFGA rejects a Write with more than 100 operations in a single transaction, so writes are
    /// chunked. Kept below the limit rather than at it, since the cap is a server-side setting.
    /// </summary>
    private const int MaxOperationsPerWrite = 50;

    public async Task ApplyTupleChangesAsync(
        IReadOnlyCollection<OpenFgaTupleKey> deletes,
        IReadOnlyCollection<OpenFgaTupleKey> writes,
        CancellationToken cancellationToken = default)
    {
        var options = new ClientWriteOptions
        {
            Conflict = new ConflictOptions
            {
                OnDuplicateWrites = OnDuplicateWrites.Ignore,
                OnMissingDeletes = OnMissingDeletes.Ignore,
            },
        };

        var changes = deletes.Select(tuple => (Tuple: tuple, IsDelete: true))
            .Concat(writes.Select(tuple => (Tuple: tuple, IsDelete: false)));

        foreach (var batch in changes.Chunk(MaxOperationsPerWrite))
        {
            var request = new ClientWriteRequest
            {
                Deletes = batch
                    .Where(c => c.IsDelete)
                    .Select(c => new ClientTupleKeyWithoutCondition { User = c.Tuple.User, Relation = c.Tuple.Relation, Object = c.Tuple.Object })
                    .ToList(),
                Writes = batch
                    .Where(c => !c.IsDelete)
                    .Select(c => new ClientTupleKey { User = c.Tuple.User, Relation = c.Tuple.Relation, Object = c.Tuple.Object })
                    .ToList(),
            };

            await CallAsync(() => client.Write(request, options, cancellationToken), cancellationToken);
        }

        logger.LogDebug("Applied {DeleteCount} delete(s) and {WriteCount} write(s) to OpenFGA in batches of {BatchSize}",
            deletes.Count, writes.Count, MaxOperationsPerWrite);
    }

    public async Task<IReadOnlyList<string>> ReadObjectsForUserAsync(
        string user, string relation, string objectType, CancellationToken cancellationToken = default)
    {
        var objects = new List<string>();
        string? continuationToken = null;

        do
        {
            // Object must carry at least the type. OpenFGA rejects a Read whose tuple_key has a user
            // and relation but no object with "the 'tuple_key' field was provided but the object type
            // field is required and both the object id and user cannot be empty". The convention for
            // "every object of this type" is the type followed by a colon and an empty id.
            var request = new ClientReadRequest { User = user, Relation = relation, Object = $"{objectType}:" };
            var options = new ClientReadOptions { ContinuationToken = continuationToken };

            var response = await CallAsync(() => client.Read(request, options, cancellationToken), cancellationToken);

            objects.AddRange((response.Tuples ?? []).Select(t => t.Key.Object));
            continuationToken = string.IsNullOrEmpty(response.ContinuationToken) ? null : response.ContinuationToken;
        } while (continuationToken is not null);

        return objects;
    }

    public Task EnsureReadyAsync(CancellationToken cancellationToken = default)
        => CallAsync(() => client.GetStore(cancellationToken: cancellationToken), cancellationToken);

    private static async Task<T> CallAsync<T>(Func<Task<T>> call, CancellationToken cancellationToken)
    {
        try
        {
            return await call();
        }
        catch (Exception ex) when (IsUnavailable(ex) && !cancellationToken.IsCancellationRequested)
        {
            throw new AssignmentStoreUnavailableException(ex);
        }
    }

    private static bool IsUnavailable(Exception exception)
        => exception is HttpRequestException or OperationCanceledException
            or FgaApiInternalError or FgaApiRateLimitExceededError or FgaApiNotFoundError;
}
