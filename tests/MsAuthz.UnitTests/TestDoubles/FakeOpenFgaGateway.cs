using MsAuthz.Application.Interfaces;

namespace MsAuthz.UnitTests.TestDoubles;

/// <summary>
/// In-memory stand-in for OpenFGA. Mirrors the two behaviors that matter for the tests in this
/// project: applying changes is a set operation (so re-writing the same tuple, or deleting a missing
/// one, is a no-op, exactly like the real gateway's conflict options), and Read returns whatever is
/// currently stored with no notion of tenant — exactly like OpenFGA, which only ever sees opaque ids.
/// </summary>
public class FakeOpenFgaGateway : IOpenFgaGateway
{
    private readonly Lock _sync = new();
    private readonly HashSet<(string User, string Relation, string Object)> _tuples = [];

    public TimeSpan ReadDelay { get; init; }
    public Exception? NextApplyFailure { get; set; }
    public int ApplyCallCount { get; private set; }
    public CancellationToken LastApplyToken { get; private set; }

    public IReadOnlyCollection<(string User, string Relation, string Object)> Tuples
    {
        get
        {
            lock (_sync)
                return _tuples.ToList();
        }
    }

    public Task ApplyTupleChangesAsync(
        IReadOnlyCollection<OpenFgaTupleKey> deletes,
        IReadOnlyCollection<OpenFgaTupleKey> writes,
        CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            ApplyCallCount++;
            LastApplyToken = cancellationToken;

            if (NextApplyFailure is { } failure)
            {
                NextApplyFailure = null;
                return Task.FromException(failure);
            }

            foreach (var t in deletes)
                _tuples.Remove((t.User, t.Relation, t.Object));
            foreach (var t in writes)
                _tuples.Add((t.User, t.Relation, t.Object));
        }

        return Task.CompletedTask;
    }

    public Exception? ReadyFailure { get; set; }

    public Task EnsureReadyAsync(CancellationToken cancellationToken = default)
        => ReadyFailure is null ? Task.CompletedTask : Task.FromException(ReadyFailure);

    public async Task<IReadOnlyList<string>> ReadObjectsForUserAsync(
        string user, string relation, string objectType, CancellationToken cancellationToken = default)
    {
        List<string> result;
        lock (_sync)
        {
            result = _tuples
                .Where(t => t.User == user && t.Relation == relation && t.Object.StartsWith($"{objectType}:", StringComparison.Ordinal))
                .Select(t => t.Object)
                .ToList();
        }

        if (ReadDelay > TimeSpan.Zero)
            await Task.Delay(ReadDelay, cancellationToken);

        return result;
    }

    /// <summary>Seeds a tuple directly, bypassing ApplyTupleChangesAsync — used to set up fixture state.</summary>
    public void Seed(string user, string relation, string @object)
    {
        lock (_sync)
            _tuples.Add((user, relation, @object));
    }
}
