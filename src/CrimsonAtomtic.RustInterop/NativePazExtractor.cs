using System.Runtime.InteropServices;

namespace CrimsonAtomtic.RustInterop;

/// <summary>
/// <see cref="IPazExtractor"/> over the crimson-rs open-PAMT handles. A
/// pack group's manifest is megabytes, and reading and parsing it for every
/// file would dominate pulling dozens of tables or thousands of icons, so
/// the last few manifests stay open. Safe to call from several threads.
/// </summary>
/// <remarks>
/// An open manifest is reused while its file keeps the same length and
/// last-write time, so a game patch applied while the editor runs is picked
/// up by the next call. Handles hold no file open.
/// </remarks>
public sealed class NativePazExtractor : IPazExtractor, IDisposable
{
    /// <summary>
    /// Open manifests kept. Work on the game data alternates between a few
    /// groups (the base tables, a DLC's, one language, the icons).
    /// </summary>
    private const int MaxOpen = 4;

    private sealed record Open(string PamtPath, long Length, DateTime WrittenUtc, CrimsonPazHandle Handle);

    private readonly object _gate = new();

    /// <summary>Most recently used last.</summary>
    private readonly List<Open> _open = [];

    private bool _disposed;

    public byte[] ExtractFile(string pamtPath, string directory, string fileName)
    {
        ArgumentException.ThrowIfNullOrEmpty(pamtPath);
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentException.ThrowIfNullOrEmpty(fileName);

        using var lease = Rent(pamtPath);
        unsafe
        {
            int rc = NativeMethods.PazHandleExtractFile(
                lease.Handle, directory, fileName, null, 0, out var required);
            if (rc != NativeMethods.BUFFER_TOO_SMALL && rc != NativeMethods.OK)
            {
                throw new CrimsonSaveException(rc,
                    $"crimson_paz_handle_extract_file({pamtPath}, {directory}, {fileName}) " +
                    $"size query failed: {ErrorName(rc)}");
            }
            // A zero-byte file is OK with required == 0.
            if (required == 0)
            {
                return [];
            }
            var buf = new byte[required];
            fixed (byte* p = buf)
            {
                rc = NativeMethods.PazHandleExtractFile(
                    lease.Handle, directory, fileName, p, (nuint)buf.Length, out _);
            }
            if (rc != NativeMethods.OK)
            {
                throw new CrimsonSaveException(rc,
                    $"crimson_paz_handle_extract_file({pamtPath}, {directory}, {fileName}) " +
                    $"fill failed: {ErrorName(rc)}");
            }
            return buf;
        }
    }

    public (byte[] Buffer, int Count) ListNpcPortraits(string pamtPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(pamtPath);
        unsafe
        {
            nuint required = 0;
            uint count = 0;
            int rc = NativeMethods.PazListNpcPortraits(
                pamtPath, null, 0, out required, out count);
            if (rc != NativeMethods.BUFFER_TOO_SMALL && rc != NativeMethods.OK)
            {
                throw new CrimsonSaveException(rc,
                    $"crimson_paz_list_npc_portraits({pamtPath}) " +
                    $"size query failed: {ErrorName(rc)}");
            }
            if (required == 0)
            {
                // No portraits in this PAMT (or empty PAMT). Both are
                // legitimate — return an empty buffer so the resolve
                // path can short-circuit to NOT_FOUND.
                return ([], (int)count);
            }
            var buf = new byte[required];
            fixed (byte* p = buf)
            {
                rc = NativeMethods.PazListNpcPortraits(
                    pamtPath, p, (nuint)buf.Length, out _, out count);
            }
            if (rc != NativeMethods.OK)
            {
                throw new CrimsonSaveException(rc,
                    $"crimson_paz_list_npc_portraits({pamtPath}) fill failed: {ErrorName(rc)}");
            }
            return (buf, (int)count);
        }
    }

    public IReadOnlyList<PazFileEntry> ListDir(string pamtPath, string directory)
    {
        ArgumentException.ThrowIfNullOrEmpty(pamtPath);
        ArgumentNullException.ThrowIfNull(directory);
        using var lease = Rent(pamtPath);
        unsafe
        {
            int rc = NativeMethods.PazHandleListDir(
                lease.Handle, directory, null, 0, out var count);
            if (rc == NativeMethods.OK && count == 0)
            {
                return Array.Empty<PazFileEntry>();
            }
            if (rc != NativeMethods.BUFFER_TOO_SMALL)
            {
                throw new CrimsonSaveException(rc,
                    $"crimson_paz_list_dir({pamtPath}, {directory}) " +
                    $"size query failed: {ErrorName(rc)}");
            }
            var buf = new PazFileEntry[(int)count];
            fixed (PazFileEntry* p = buf)
            {
                rc = NativeMethods.PazHandleListDir(
                    lease.Handle, directory, p, count, out _);
            }
            if (rc != NativeMethods.OK)
            {
                throw new CrimsonSaveException(rc,
                    $"crimson_paz_list_dir({pamtPath}, {directory}) " +
                    $"fill failed: {ErrorName(rc)}");
            }
            return buf;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            foreach (var o in _open)
            {
                o.Handle.Dispose();
            }
            _open.Clear();
        }
    }

    /// <summary>
    /// Borrow the open manifest for <paramref name="pamtPath"/>, opening it
    /// when it is not cached or its file changed.
    /// </summary>
    private Lease Rent(string pamtPath)
    {
        var file = new FileInfo(pamtPath);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var i = _open.FindIndex(o => string.Equals(o.PamtPath, pamtPath, StringComparison.Ordinal));
            if (i >= 0)
            {
                var hit = _open[i];
                _open.RemoveAt(i);
                if (file.Exists && file.Length == hit.Length && file.LastWriteTimeUtc == hit.WrittenUtc)
                {
                    _open.Add(hit);
                    return new Lease(hit.Handle);
                }
                hit.Handle.Dispose();
            }
            var rc = NativeMethods.PazOpen(pamtPath, out var raw);
            if (rc != NativeMethods.OK)
            {
                throw new CrimsonSaveException(rc, $"crimson_paz_open({pamtPath}) failed: {ErrorName(rc)}");
            }
            var handle = CrimsonPazHandle.FromOwnedPointer(raw);
            if (_open.Count >= MaxOpen)
            {
                _open[0].Handle.Dispose();
                _open.RemoveAt(0);
            }
            if (file.Exists)
            {
                _open.Add(new Open(pamtPath, file.Length, file.LastWriteTimeUtc, handle));
            }
            return new Lease(handle);
        }
    }

    /// <summary>
    /// Keeps a handle alive across a call: another thread may evict it from
    /// the cache meanwhile, and the native side is released only once the
    /// last lease ends.
    /// </summary>
    private readonly ref struct Lease
    {
        public Lease(CrimsonPazHandle handle)
        {
            Handle = handle;
            var added = false;
            handle.DangerousAddRef(ref added);
        }

        public CrimsonPazHandle Handle { get; }

        public void Dispose() => Handle.DangerousRelease();
    }

    private static string ErrorName(int code) => CrimsonErrorCode.Name(code);
}

/// <summary>One parsed PAMT, owned (<c>crimson_paz_open</c>).</summary>
internal sealed class CrimsonPazHandle : SafeHandle
{
    public CrimsonPazHandle() : base(IntPtr.Zero, ownsHandle: true) { }

    public static CrimsonPazHandle FromOwnedPointer(IntPtr ptr)
    {
        var h = new CrimsonPazHandle();
        h.SetHandle(ptr);
        return h;
    }

    public override bool IsInvalid => handle == IntPtr.Zero;

    protected override bool ReleaseHandle()
    {
        NativeMethods.PazClose(handle);
        return true;
    }
}
