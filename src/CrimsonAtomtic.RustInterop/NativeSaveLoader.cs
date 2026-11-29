using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using CrimsonAtomtic.SaveModel;

namespace CrimsonAtomtic.RustInterop;

/// <summary>
/// <see cref="ISaveLoader"/> backed by the crimson-rs C ABI
/// (vendor/crimson-rs, --features c_abi). Uses
/// <see cref="LibraryImportAttribute"/> source generators so the
/// marshalling is AOT-safe (no reflection at runtime).
/// </summary>
/// <remarks>
/// <para>
/// Keeps a live <see cref="CrimsonSaveHandle"/> cached after
/// <see cref="Load"/> so subsequent <see cref="LoadBlockDetails"/> calls
/// (one per block click in the UI) reuse it instead of re-parsing the
/// .save file. <see cref="Load"/> with a different path frees the old
/// handle automatically; <see cref="Dispose"/> tears the cache down on
/// app exit.
/// </para>
/// <para>
/// Cache reads / swaps are guarded by an internal lock for defensive
/// concurrency, even though Avalonia's VM dispatcher is single-threaded.
/// The SafeHandle's AddRef/Release semantics keep concurrent calls
/// during a Dispose race correct on top of the lock.
/// </para>
/// </remarks>
public sealed partial class NativeSaveLoader : ISaveLoader, IDisposable
{
    private readonly object _cacheLock = new();
    private string? _cachedPath;
    private CrimsonSaveHandle? _cachedHandle;

    // BlockDetails cache keyed by blockIndex. Each entry pairs the
    // decoded BlockDetails with the handle's mutation_version at the
    // moment the snapshot was taken. Reads validate by re-reading the
    // current mutation_version: equal → cache hit, mismatched →
    // refetch + replace.
    //
    // Version-based invalidation replaces the older "every mutation
    // entry point clears the cache" pattern that needed manual
    // bookkeeping on each new C ABI mutation surface (per
    // `vendor/crimson-rs/docs/save-mutation-version.md`: "Hardcoding
    // 'invalidate the cache on every save mutation we know about' is
    // fragile — easy to miss an FFI path. Version check is the
    // ground-truth.").
    //
    // For a save like QuestSaveData with 4341 mission elements, one
    // fetch costs ~1-2 s (Rust JSON serialize + C# deserialize);
    // subsequent re-clicks are O(1) — one u64 read for the version
    // check — until the next mutation bumps the version. WriteToFile
    // is intentionally NOT a cache buster — it doesn't touch the body
    // (and doesn't bump the version on the Rust side either).
    //
    // Load(path) and Dispose still clear the cache outright because
    // the mutation_version of a fresh handle starts back at 0 — a
    // stale entry whose stored version happens to equal 0 would
    // otherwise falsely cache-hit against the new handle.
    private readonly Dictionary<int, (ulong Version, BlockDetails Details)> _detailsCache = new();

    // Set by any length-changing / structural mutation (list insert /
    // clone / remove / transplant, present-toggle, dynamic-array grow).
    // Reset on Load / Dispose. Surfaced via HasStructuralEdit so the UI
    // can warn before writing such a save — see the interface remarks.
    // volatile: written on the (background) mutation thread, read on the
    // UI thread at save time; a torn read is impossible for a bool and a
    // stale read only costs/skips one warning, so no lock is needed.
    private volatile bool _structuralEditMade;

    public bool HasStructuralEdit => _structuralEditMade;

    // Flag the current save as having a length-changing edit. Called from
    // every structural mutation entry point after the FFI call succeeds.
    private void MarkStructuralEdit() => _structuralEditMade = true;

    public SaveSummary Load(string savePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(savePath);
        cancellationToken.ThrowIfCancellationRequested();

        var newHandle = OpenHandle(savePath);

        SaveSummary summary;
        try
        {
            summary = BuildSummary(newHandle, savePath, cancellationToken);
        }
        catch
        {
            newHandle.Dispose();
            throw;
        }

        // Swap into cache: free the old handle, take ownership of the new one.
        // The details cache is keyed by blockIndex against the previous handle,
        // so it must be cleared too — even if the new path matches the old,
        // the underlying bytes could have changed on disk between loads.
        CrimsonSaveHandle? previous;
        lock (_cacheLock)
        {
            previous = _cachedHandle;
            _cachedHandle = newHandle;
            _cachedPath = savePath;
            _detailsCache.Clear();
            _structuralEditMade = false;
            _rolledBackMoves = 0;
        }
        previous?.Dispose();

        return summary;
    }

    public BlockDetails LoadBlockDetails(string savePath, int blockIndex, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(savePath);
        ArgumentOutOfRangeException.ThrowIfNegative(blockIndex);
        cancellationToken.ThrowIfCancellationRequested();

        // Fast path: same save still loaded — reuse the cached handle and
        // the per-block details cache. SafeHandle.AddRef'd implicitly when
        // crossing the LibraryImport boundary, so a Dispose race can't yank
        // the native handle out from under the FFI call.
        //
        // Cache validation: each entry pairs (mutation_version,
        // BlockDetails). On hit, query the current version via FFI
        // (one u64 read) and compare. Match → return cached. Mismatch
        // → re-fetch + replace. This catches every mutation path
        // automatically without per-entry-point manual invalidation.
        CrimsonSaveHandle? live = null;
        ulong versionBeforeRead = 0;
        lock (_cacheLock)
        {
            if (PathsMatch(_cachedPath, savePath)
                && _cachedHandle is { IsInvalid: false } cached)
            {
                versionBeforeRead = ReadMutationVersionOrThrow(cached);
                if (_detailsCache.TryGetValue(blockIndex, out var hit)
                    && hit.Version == versionBeforeRead)
                {
                    return hit.Details;
                }
                live = cached;
            }
        }
        if (live is not null)
        {
            // The decode takes up to a couple of seconds on a big block, so
            // it runs outside the lock. It is cached under the version read
            // before it: if an edit lands meanwhile, the version has moved
            // and the entry is never served.
            var details = ReadBlockDetails(live, (uint)blockIndex);
            lock (_cacheLock)
            {
                if (ReferenceEquals(_cachedHandle, live))
                {
                    _detailsCache[blockIndex] = (versionBeforeRead, details);
                }
            }
            return details;
        }

        // Slow path: the cache hasn't been primed for this save (e.g.
        // LoadBlockDetails called before Load, or with a different
        // path). Open transiently and tear down at scope end. Transient
        // reads aren't cached — they don't share state with the live
        // handle and could go stale undetectably.
        using var handle = OpenHandle(savePath);
        return ReadBlockDetails(handle, (uint)blockIndex);
    }

    public void SetScalarField(int blockIndex, int fieldIndex, ReadOnlySpan<byte> bytes) =>
        SetScalarField(blockIndex, ReadOnlySpan<PathStep>.Empty, fieldIndex, bytes);

    public void SetScalarField(int blockIndex, ReadOnlySpan<PathStep> path, int fieldIndex, ReadOnlySpan<byte> bytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(blockIndex);
        ArgumentOutOfRangeException.ThrowIfNegative(fieldIndex);

        // No manual cache invalidation needed — the Rust side bumps
        // mutation_version on the success path, and LoadBlockDetails
        // validates cache entries against it on every read.
        var cached = RequireLoaded(nameof(SetScalarField));

        unsafe
        {
            fixed (byte* pBytes = bytes)
            fixed (PathStep* pPath = path)
            {
                var rc = NativeMethods.SetScalarFieldPath(
                    cached,
                    (uint)blockIndex,
                    pPath,
                    (nuint)path.Length,
                    (uint)fieldIndex,
                    pBytes,
                    (nuint)bytes.Length);
                if (rc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(rc,
                        $"crimson_save_set_scalar_field_path(block={blockIndex}, path_len={path.Length}, " +
                        $"field={fieldIndex}, bytes={bytes.Length}) failed: {ErrorName(rc)}");
                }
            }
        }
    }

    public void DynamicArraySetU32Elements(
        int blockIndex,
        ReadOnlySpan<PathStep> path,
        int fieldIndex,
        ReadOnlySpan<uint> newElements)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(blockIndex);
        ArgumentOutOfRangeException.ThrowIfNegative(fieldIndex);

        var cached = RequireLoaded(nameof(DynamicArraySetU32Elements));
        unsafe
        {
            fixed (PathStep* pPath = path)
            fixed (uint* pElems = newElements)
            {
                var rc = NativeMethods.DynamicArraySetU32Elements(
                    cached,
                    (uint)blockIndex,
                    pPath,
                    (nuint)path.Length,
                    (uint)fieldIndex,
                    pElems,
                    (nuint)newElements.Length);
                if (rc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(rc,
                        $"crimson_save_dynamic_array_set_u32_elements(block={blockIndex}, "
                        + $"path_len={path.Length}, field={fieldIndex}, count={newElements.Length}) failed: "
                        + $"{ErrorName(rc)}");
                }
            }
        }
        MarkStructuralEdit();
    }

    public void SetInlineBytesField(
        int blockIndex,
        ReadOnlySpan<PathStep> path,
        int fieldIndex,
        ReadOnlySpan<byte> newBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(blockIndex);
        ArgumentOutOfRangeException.ThrowIfNegative(fieldIndex);

        var cached = RequireLoaded(nameof(SetInlineBytesField));
        unsafe
        {
            fixed (PathStep* pPath = path)
            fixed (byte* pBytes = newBytes)
            {
                var rc = NativeMethods.SetInlineBytesField(
                    cached,
                    (uint)blockIndex,
                    pPath,
                    (nuint)path.Length,
                    (uint)fieldIndex,
                    pBytes,
                    (nuint)newBytes.Length);
                if (rc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(rc,
                        $"crimson_save_set_inline_bytes_field(block={blockIndex}, "
                        + $"path_len={path.Length}, field={fieldIndex}, bytes_len={newBytes.Length}) failed: "
                        + $"{ErrorName(rc)}");
                }
            }
        }
        MarkStructuralEdit();
    }

    public byte[] GetInlineBytesField(
        int blockIndex,
        ReadOnlySpan<PathStep> path,
        int fieldIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(blockIndex);
        ArgumentOutOfRangeException.ThrowIfNegative(fieldIndex);

        var cached = RequireLoaded(nameof(GetInlineBytesField));
        unsafe
        {
            // Two-call: size query first (buf_len = 0 reports the count).
            nuint required = 0;
            fixed (PathStep* pPath = path)
            {
                var sizeRc = NativeMethods.GetInlineBytesField(
                    cached, (uint)blockIndex, pPath, (nuint)path.Length,
                    (uint)fieldIndex, null, 0, out required);
                if (sizeRc != NativeMethods.BUFFER_TOO_SMALL && sizeRc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(sizeRc,
                        $"crimson_save_get_inline_bytes_field(block={blockIndex}, "
                        + $"path_len={path.Length}, field={fieldIndex}) size query failed: "
                        + $"{ErrorName(sizeRc)}");
                }
            }
            if (required == 0)
            {
                return Array.Empty<byte>();
            }

            var buf = new byte[(int)required];
            fixed (PathStep* pPath = path)
            fixed (byte* pBuf = buf)
            {
                var rc = NativeMethods.GetInlineBytesField(
                    cached, (uint)blockIndex, pPath, (nuint)path.Length,
                    (uint)fieldIndex, pBuf, (nuint)buf.Length, out _);
                if (rc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(rc,
                        $"crimson_save_get_inline_bytes_field(block={blockIndex}, "
                        + $"path_len={path.Length}, field={fieldIndex}) fill failed: "
                        + $"{ErrorName(rc)}");
                }
            }
            return buf;
        }
    }

    public uint[] DynamicArrayGetU32Elements(
        int blockIndex,
        ReadOnlySpan<PathStep> path,
        int fieldIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(blockIndex);
        ArgumentOutOfRangeException.ThrowIfNegative(fieldIndex);

        var cached = RequireLoaded(nameof(DynamicArrayGetU32Elements));
        unsafe
        {
            // Two-call: size query first.
            nuint required = 0;
            fixed (PathStep* pPath = path)
            {
                var sizeRc = NativeMethods.DynamicArrayGetU32Elements(
                    cached, (uint)blockIndex, pPath, (nuint)path.Length,
                    (uint)fieldIndex, null, 0, out required);
                if (sizeRc != NativeMethods.BUFFER_TOO_SMALL && sizeRc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(sizeRc,
                        $"crimson_save_dynamic_array_get_u32_elements(block={blockIndex}, "
                        + $"path_len={path.Length}, field={fieldIndex}) size query failed: "
                        + $"{ErrorName(sizeRc)}");
                }
            }
            if (required == 0)
            {
                return Array.Empty<uint>();
            }

            var buf = new uint[(int)required];
            fixed (PathStep* pPath = path)
            fixed (uint* pBuf = buf)
            {
                var rc = NativeMethods.DynamicArrayGetU32Elements(
                    cached, (uint)blockIndex, pPath, (nuint)path.Length,
                    (uint)fieldIndex, pBuf, (nuint)buf.Length, out _);
                if (rc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(rc,
                        $"crimson_save_dynamic_array_get_u32_elements(block={blockIndex}, "
                        + $"path_len={path.Length}, field={fieldIndex}) fill failed: "
                        + $"{ErrorName(rc)}");
                }
            }
            return buf;
        }
    }

    public void WriteToFile(string destinationPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(destinationPath);

        CrimsonSaveHandle? cached;
        lock (_cacheLock)
        {
            cached = _cachedHandle;
        }
        if (cached is null || cached.IsInvalid)
        {
            throw new InvalidOperationException(
                "No save is currently loaded. Call Load(savePath) before WriteToFile.");
        }

        var rc = NativeMethods.WriteToFile(cached, destinationPath);
        if (rc != NativeMethods.OK)
        {
            throw new CrimsonSaveException(rc,
                $"crimson_save_write_to_file({destinationPath}) failed: {ErrorName(rc)}");
        }
    }

    public void SetAllowHmacRewrap(bool allow)
    {
        CrimsonSaveHandle? cached;
        lock (_cacheLock)
        {
            cached = _cachedHandle;
        }
        if (cached is null || cached.IsInvalid)
        {
            throw new InvalidOperationException(
                "No save is currently loaded. Call Load(savePath) before SetAllowHmacRewrap.");
        }

        var rc = NativeMethods.SetAllowHmacRewrap(cached, allow ? (byte)1 : (byte)0);
        if (rc != NativeMethods.OK)
        {
            throw new CrimsonSaveException(rc,
                $"crimson_save_set_allow_hmac_rewrap failed: {ErrorName(rc)}");
        }
    }

    /// <summary>
    /// Validate a save is loaded and return its cached handle.
    /// </summary>
    /// <remarks>
    /// Mutation entry points used to pass a <c>invalidateDetailsCache</c>
    /// flag to drop the per-block details cache atomically with the
    /// handle read. That flag is gone — the cache now validates entries
    /// against the handle's <c>mutation_version</c> on every read, so
    /// stale data can't survive a mutation regardless of which entry
    /// point committed it.
    /// </remarks>
    private CrimsonSaveHandle RequireLoaded(string caller)
    {
        CrimsonSaveHandle? cached;
        lock (_cacheLock)
        {
            cached = _cachedHandle;
        }
        if (cached is null || cached.IsInvalid)
        {
            throw new InvalidOperationException(
                $"No save is currently loaded. Call Load(savePath) before {caller}.");
        }
        return cached;
    }

    /// <summary>
    /// Read the live mutation_version on the cached handle, throwing
    /// if the FFI call rejects. Called by <see cref="LoadBlockDetails"/>
    /// to validate cache entries; lifted out so the cache-check path
    /// stays under the lock without re-entering the public method
    /// (and its own RequireLoaded).
    /// </summary>
    private static ulong ReadMutationVersionOrThrow(CrimsonSaveHandle handle)
    {
        var rc = NativeMethods.GetMutationVersion(handle, out var v);
        if (rc != NativeMethods.OK)
        {
            throw new CrimsonSaveException(rc,
                $"crimson_save_get_mutation_version failed: {ErrorName(rc)}");
        }
        return v;
    }

    public void Dispose()
    {
        CrimsonSaveHandle? toDispose;
        lock (_cacheLock)
        {
            toDispose = _cachedHandle;
            _cachedHandle = null;
            _cachedPath = null;
            _detailsCache.Clear();
            _structuralEditMade = false;
            _rolledBackMoves = 0;
        }
        toDispose?.Dispose();
    }

    private static CrimsonSaveHandle OpenHandle(string savePath)
    {
        var rc = NativeMethods.LoadFromFile(savePath, out var rawHandle);
        if (rc != NativeMethods.OK)
        {
            throw new CrimsonSaveException(rc, $"crimson_save_load_from_file failed: {ErrorName(rc)}");
        }
        return OwnedHandle.Own<CrimsonSaveHandle>(rawHandle);
    }

    private static bool PathsMatch(string? a, string b) =>
        // Windows: file system is case-insensitive. Linux/macOS file
        // systems are case-sensitive, but Crimson Desert ships Windows
        // only — match that platform's behavior.
        a is not null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static SaveSummary BuildSummary(CrimsonSaveHandle handle, string savePath, CancellationToken cancellationToken)
    {
        var version          = ReadU16(handle, NativeMethods.GetVersion,         "version");
        var flags            = ReadU16(handle, NativeMethods.GetFlags,           "flags");
        var hmacOk           = ReadI32(handle, NativeMethods.GetHmacOk,          "hmac_ok") != 0;
        var payloadSize      = ReadU32(handle, NativeMethods.GetPayloadSize,     "payload_size");
        var uncompressedSize = ReadU32(handle, NativeMethods.GetUncompressedSize,"uncompressed_size");
        var schemaTypeCount  = ReadU32(handle, NativeMethods.GetSchemaTypeCount, "schema_type_count");
        var tocEntryCount    = ReadU32(handle, NativeMethods.GetTocEntryCount,   "toc_entry_count");
        var blockCount       = ReadU32(handle, NativeMethods.GetBlockCount,      "block_count");

        var blocks = new List<BlockSummary>((int)blockCount);
        long totalBlockBytes = 0;
        for (uint i = 0; i < blockCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var infoRc = NativeMethods.GetBlockInfo(handle, i, out var info);
            if (infoRc != NativeMethods.OK)
            {
                throw new CrimsonSaveException(infoRc,
                    $"crimson_save_get_block_info[{i}] failed: {ErrorName(infoRc)}");
            }

            var className = ReadBlockClassName(handle, i);
            totalBlockBytes += info.DataSize;
            blocks.Add(new BlockSummary(
                Index:          (int)i,
                ClassIndex:     (int)info.ClassIndex,
                ClassName:      className,
                DataOffset:     info.DataOffset,
                DataSize:       info.DataSize,
                FieldsPresent:  (int)info.FieldsPresent,
                FieldsDecoded:  (int)info.FieldsDecoded));
        }

        return new SaveSummary(
            Source:           savePath,
            SlotName:         Path.GetFileName(Path.GetDirectoryName(savePath)) ?? string.Empty,
            Version:          version,
            Flags:            flags,
            PayloadSize:      payloadSize,
            UncompressedSize: uncompressedSize,
            HmacOk:           hmacOk,
            SchemaTypeCount:  (int)schemaTypeCount,
            TocEntryCount:    (int)tocEntryCount,
            TotalBlockBytes:  totalBlockBytes,
            Blocks:           blocks);
    }

    private static BlockDetails ReadBlockDetails(CrimsonSaveHandle handle, uint blockIndex)
    {
        var json = ReadBlockJson(handle, blockIndex);
        return JsonSerializer.Deserialize(json, SaveModelJsonContext.Default.BlockDetails)
            ?? throw new CrimsonSaveException(
                NativeMethods.PANIC,
                "crimson_save_get_block_json returned a JSON document that deserialized to null.");
    }

    private static unsafe string ReadBlockJson(CrimsonSaveHandle h, uint index)
    {
        // Two-call pattern, same as class_name. Blocks emit a few hundred
        // bytes typical, with the biggest known one (StoreSaveData) at
        // ~30 KB — well past the stack threshold, so this always rents
        // from the pool.
        nuint required = 0;
        var sizeRc = NativeMethods.GetBlockJson(h, index, null, 0, out required);
        if (sizeRc != NativeMethods.BUFFER_TOO_SMALL && sizeRc != NativeMethods.OK)
        {
            throw new CrimsonSaveException(sizeRc,
                $"crimson_save_get_block_json[{index}] (size query) failed: {ErrorName(sizeRc)}");
        }
        if (required <= 1)
        {
            return "{}";
        }

        var rented = ArrayPool<byte>.Shared.Rent(checked((int)required));
        try
        {
            nuint written;
            fixed (byte* p = rented)
            {
                var rc = NativeMethods.GetBlockJson(h, index, p, (nuint)rented.Length, out written);
                if (rc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(rc,
                        $"crimson_save_get_block_json[{index}] failed: {ErrorName(rc)}");
                }
            }
            // The fill's own length, which an edit between the two calls can
            // change; it counts the trailing NUL.
            return written <= 1 ? "{}" : Encoding.UTF8.GetString(rented, 0, checked((int)written) - 1);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private delegate int GetU16(CrimsonSaveHandle h, out ushort value);
    private delegate int GetU32(CrimsonSaveHandle h, out uint value);
    private delegate int GetI32(CrimsonSaveHandle h, out int value);

    private static ushort ReadU16(CrimsonSaveHandle h, GetU16 fn, string label)
    {
        var rc = fn(h, out var v);
        if (rc != NativeMethods.OK)
        {
            throw new CrimsonSaveException(rc, $"crimson_save_get_{label} failed: {ErrorName(rc)}");
        }
        return v;
    }

    private static uint ReadU32(CrimsonSaveHandle h, GetU32 fn, string label)
    {
        var rc = fn(h, out var v);
        if (rc != NativeMethods.OK)
        {
            throw new CrimsonSaveException(rc, $"crimson_save_get_{label} failed: {ErrorName(rc)}");
        }
        return v;
    }

    private static int ReadI32(CrimsonSaveHandle h, GetI32 fn, string label)
    {
        var rc = fn(h, out var v);
        if (rc != NativeMethods.OK)
        {
            throw new CrimsonSaveException(rc, $"crimson_save_get_{label} failed: {ErrorName(rc)}");
        }
        return v;
    }

    private static unsafe string ReadBlockClassName(CrimsonSaveHandle h, uint index)
    {
        // Two-call pattern: first call sizes the buffer, second fills it.
        // class names observed in 1.06 are all < 64 bytes, so we stack-
        // allocate up to that and fall back to ArrayPool for longer ones.
        nuint required = 0;
        var sizeRc = NativeMethods.GetBlockClassName(h, index, null, 0, out required);
        if (sizeRc != NativeMethods.BUFFER_TOO_SMALL && sizeRc != NativeMethods.OK)
        {
            throw new CrimsonSaveException(sizeRc,
                $"crimson_save_get_block_class_name[{index}] (size query) failed: {ErrorName(sizeRc)}");
        }
        if (required <= 1)
        {
            return string.Empty;
        }

        const int StackThreshold = 64;
        if (required <= StackThreshold)
        {
            Span<byte> stack = stackalloc byte[StackThreshold];
            fixed (byte* p = stack)
            {
                var rc = NativeMethods.GetBlockClassName(h, index, p, (nuint)stack.Length, out _);
                if (rc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(rc,
                        $"crimson_save_get_block_class_name[{index}] failed: {ErrorName(rc)}");
                }
            }
            return Encoding.UTF8.GetString(stack[..((int)required - 1)]);
        }

        var rented = ArrayPool<byte>.Shared.Rent((int)required);
        try
        {
            fixed (byte* p = rented)
            {
                var rc = NativeMethods.GetBlockClassName(h, index, p, (nuint)rented.Length, out _);
                if (rc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(rc,
                        $"crimson_save_get_block_class_name[{index}] failed: {ErrorName(rc)}");
                }
            }
            return Encoding.UTF8.GetString(rented, 0, (int)required - 1);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static string ErrorName(int code) => CrimsonErrorCode.Name(code);
}

/// <summary>
/// Owns the raw <c>CrimsonSaveHandle*</c> returned by the Rust ABI and
/// releases it via <c>crimson_save_free</c>. Using SafeHandle prevents
/// double-free and gives us implicit AddRef/Release across all P/Invoke
/// calls that take a handle parameter.
/// </summary>
internal sealed class CrimsonSaveHandle : OwnedHandle
{
    private protected override void Free(IntPtr ptr) => NativeMethods.Free(ptr);
}
