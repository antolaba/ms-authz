namespace MsAuthz.Application.Services;

/// <summary>
/// Serializes role replacements for the same OpenFGA user within this process. Users share a fixed
/// set of slots, so memory stays bounded and two users may occasionally wait for each other. It does
/// not coordinate several ms-authz instances.
/// </summary>
public sealed class UserRoleUpdateLock
{
    private const int SlotCount = 256;

    private readonly SemaphoreSlim[] _slots =
        Enumerable.Range(0, SlotCount).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    public async Task<IDisposable> AcquireAsync(string user, CancellationToken cancellationToken = default)
    {
        var slot = _slots[(uint)StringComparer.Ordinal.GetHashCode(user) % SlotCount];
        await slot.WaitAsync(cancellationToken);
        return new Releaser(slot);
    }

    private sealed class Releaser(SemaphoreSlim slot) : IDisposable
    {
        private SemaphoreSlim? _slot = slot;

        public void Dispose() => Interlocked.Exchange(ref _slot, null)?.Release();
    }
}
