namespace CrimsonAtomtic.RustInterop;

/// <summary>What every loaded game-data table shares: its handle's lifetime and its row count.</summary>
public abstract class NativeCatalog : IDisposable
{
    private readonly OwnedHandle _owned;
    private bool _disposed;

    private protected NativeCatalog(OwnedHandle handle, int entryCount)
    {
        _owned = handle;
        Rows = entryCount;
    }

    /// <summary>Rows in the table; a DLC merge raises it.</summary>
    private protected int Rows { get; set; }

    public int EntryCount
    {
        get
        {
            ThrowIfDisposed();
            return Rows;
        }
    }

    private protected void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _owned.Dispose();
        GC.SuppressFinalize(this);
    }
}
