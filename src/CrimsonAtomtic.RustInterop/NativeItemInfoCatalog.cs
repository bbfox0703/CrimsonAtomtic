using System.Buffers;
using System.Text;

namespace CrimsonAtomtic.RustInterop;

/// <summary>
/// <see cref="IItemInfoCatalog"/> backed by the crimson-rs C ABI
/// (<c>vendor/crimson-rs</c>, <c>--features c_abi</c>). Mirrors the
/// <see cref="NativePalocCatalog"/> shape: a SafeHandle wraps the
/// native pointer; <see cref="LoadFromBytes"/> is the preferred
/// entry point because the caller pulls bytes through
/// <see cref="IPazExtractor"/> first.
/// </summary>
public sealed class NativeItemInfoCatalog : IItemInfoCatalog
{
    private readonly CrimsonItemInfoHandle _handle;
    private readonly int _entryCount;
    private bool _disposed;

    private NativeItemInfoCatalog(CrimsonItemInfoHandle handle, int entryCount)
    {
        _handle = handle;
        _entryCount = entryCount;
    }

    /// <summary>Load iteminfo bytes from a pre-extracted file on disk.</summary>
    /// <remarks>
    /// The raw <c>iteminfo.pabgb</c> in a Steam install lives at
    /// <c>0008/0.paz</c> under
    /// <c>gamedata/binary__/client/bin/iteminfo.pabgb</c> and is
    /// PAZ-wrapped; use <see cref="LoadFromBytes"/> after extracting.
    /// </remarks>
    public static NativeItemInfoCatalog LoadFromFile(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var rc = NativeMethods.ItemInfoLoadFromFile(path, out var raw);
        if (rc != NativeMethods.OK)
        {
            throw new CrimsonSaveException(rc,
                $"crimson_iteminfo_load_from_file({path}) failed: {ErrorName(rc)}");
        }
        return Build(OwnedHandle.Own<CrimsonItemInfoHandle>(raw));
    }

    /// <summary>Load iteminfo from already-extracted bytes (preferred).</summary>
    public static NativeItemInfoCatalog LoadFromBytes(ReadOnlySpan<byte> bytes)
    {
        unsafe
        {
            fixed (byte* p = bytes)
            {
                var rc = NativeMethods.ItemInfoLoadFromBytes(p, (nuint)bytes.Length, out var raw);
                if (rc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(rc,
                        $"crimson_iteminfo_load_from_bytes(bytes={bytes.Length}) failed: {ErrorName(rc)}");
                }
                return Build(OwnedHandle.Own<CrimsonItemInfoHandle>(raw));
            }
        }
    }

    /// <summary>
    /// Load iteminfo from its body and header. 2.06 keeps every item's string
    /// key in the header; without it the rows parse but their names are
    /// empty. crimson-rs rejects a pre-2.06 header with <c>BODY_PARSE</c>,
    /// and those installs keep their names in the body, so that case falls
    /// back to the body-only loader. Rows that all come back nameless are
    /// refused with <c>BODY_PARSE</c>, whichever way they were loaded.
    /// </summary>
    public static NativeItemInfoCatalog LoadFromBytes(ReadOnlySpan<byte> body, ReadOnlySpan<byte> header)
    {
        unsafe
        {
            fixed (byte* p = body)
            fixed (byte* h = header)
            {
                var rc = NativeMethods.ItemInfoLoadFromBytesWithHeader(
                    p, (nuint)body.Length, h, (nuint)header.Length, out var raw);
                if (rc == NativeMethods.BODY_PARSE)
                {
                    // Pre-2.06 data: the names are in the body. If the body-only
                    // load names nothing, the header was a 2.06 one the parser
                    // refused, and nameless items would only hide that.
                    var bodyOnly = LoadFromBytes(body);
                    if (!bodyOnly.NamesAnyOfFirst(64))
                    {
                        bodyOnly.Dispose();
                        throw new CrimsonSaveException(rc,
                            "crimson_iteminfo_load_from_bytes_with_header refused the header "
                            + $"({ErrorName(rc)}), and the body alone names no item.");
                    }
                    return bodyOnly;
                }
                if (rc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(rc,
                        $"crimson_iteminfo_load_from_bytes_with_header(bytes={body.Length}, header={header.Length}) failed: {ErrorName(rc)}");
                }
                var catalog = Build(OwnedHandle.Own<CrimsonItemInfoHandle>(raw));
                // crimson-rs accepts an empty header and leaves every name empty.
                if (catalog.EntryCount > 0 && !catalog.NamesAnyOfFirst(64))
                {
                    catalog.Dispose();
                    throw new CrimsonSaveException(NativeMethods.BODY_PARSE,
                        $"The iteminfo header ({header.Length} bytes) names no item.");
                }
                return catalog;
            }
        }
    }

    // True when at least one of the first <paramref name="sample"/> rows has a name.
    private bool NamesAnyOfFirst(int sample)
    {
        for (var i = 0; i < sample; i++)
        {
            if (GetEntry(i) is not { } e)
            {
                return false;
            }
            if (!string.IsNullOrEmpty(e.StringKey))
            {
                return true;
            }
        }
        return false;
    }

    private static NativeItemInfoCatalog Build(CrimsonItemInfoHandle handle)
    {
        var rc = NativeMethods.ItemInfoEntryCount(handle, out var count);
        if (rc != NativeMethods.OK)
        {
            handle.Dispose();
            throw new CrimsonSaveException(rc,
                $"crimson_iteminfo_entry_count failed: {ErrorName(rc)}");
        }
        return new NativeItemInfoCatalog(handle, (int)count);
    }

    public int EntryCount
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _entryCount;
        }
    }

    public string? LookupStringKey(uint itemKey)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        unsafe
        {
            nuint required = 0;
            var rc = NativeMethods.ItemInfoLookupStringKey(_handle, itemKey,
                null, 0, out required);
            if (rc == NativeMethods.NOT_FOUND)
            {
                return null;
            }
            if (rc != NativeMethods.BUFFER_TOO_SMALL && rc != NativeMethods.OK)
            {
                throw new CrimsonSaveException(rc,
                    $"crimson_iteminfo_lookup_string_key({itemKey}) size query failed: {ErrorName(rc)}");
            }
            if (required <= 1)
            {
                return string.Empty;
            }
            var rented = ArrayPool<byte>.Shared.Rent((int)required);
            try
            {
                fixed (byte* b = rented)
                {
                    rc = NativeMethods.ItemInfoLookupStringKey(_handle, itemKey,
                        b, (nuint)rented.Length, out _);
                }
                if (rc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(rc,
                        $"crimson_iteminfo_lookup_string_key({itemKey}) fill failed: {ErrorName(rc)}");
                }
                return Encoding.UTF8.GetString(rented, 0, (int)required - 1);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }

    public ulong? LookupMaxStackCount(uint itemKey)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var rc = NativeMethods.ItemInfoLookupMaxStack(_handle, itemKey, out var max);
        if (rc == NativeMethods.NOT_FOUND)
        {
            return null;
        }
        if (rc != NativeMethods.OK)
        {
            throw new CrimsonSaveException(rc,
                $"crimson_iteminfo_lookup_max_stack({itemKey}) failed: {ErrorName(rc)}");
        }
        return max;
    }

    public IReadOnlyList<uint> LookupIconPathHashes(uint itemKey)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var rc = NativeMethods.ItemInfoIconCount(_handle, itemKey, out var count);
        if (rc == NativeMethods.NOT_FOUND)
        {
            return [];
        }
        if (rc != NativeMethods.OK)
        {
            throw new CrimsonSaveException(rc,
                $"crimson_iteminfo_icon_count({itemKey}) failed: {ErrorName(rc)}");
        }
        var hashes = new uint[count];
        for (var i = 0u; i < count; i++)
        {
            rc = NativeMethods.ItemInfoIconAt(_handle, itemKey, i, out hashes[i], out _);
            if (rc != NativeMethods.OK)
            {
                throw new CrimsonSaveException(rc,
                    $"crimson_iteminfo_icon_at({itemKey}, {i}) failed: {ErrorName(rc)}");
            }
        }
        return hashes;
    }

    public uint? LookupLookDetailMissionInfo(uint itemKey)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var rc = NativeMethods.ItemInfoLookupLookDetailMissionInfo(_handle, itemKey, out var mk);
        if (rc == NativeMethods.NOT_FOUND)
        {
            return null;
        }
        if (rc != NativeMethods.OK)
        {
            throw new CrimsonSaveException(rc,
                $"crimson_iteminfo_lookup_look_detail_mission_info({itemKey}) failed: {ErrorName(rc)}");
        }
        return mk;
    }

    /// <summary>
    /// Reverse of <see cref="LookupLookDetailMissionInfo"/>: given a
    /// <paramref name="missionKey"/>, return the artifact ItemKey
    /// whose pickup triggers that challenge. Returns <c>null</c> for
    /// non-artifact-gated missions (the ~96% of missions that start
    /// by dialogue / kills / exploration). 1:1 invariant verified
    /// upstream against 1.07's 141 artifact-gated challenges.
    /// </summary>
    public uint? LookupArtifactForMission(uint missionKey)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var rc = NativeMethods.ItemInfoLookupArtifactForMission(_handle, missionKey, out var ik);
        if (rc == NativeMethods.NOT_FOUND)
        {
            return null;
        }
        if (rc != NativeMethods.OK)
        {
            throw new CrimsonSaveException(rc,
                $"crimson_iteminfo_lookup_artifact_for_mission({missionKey}) failed: {ErrorName(rc)}");
        }
        return ik;
    }

    /// <summary>
    /// Gamedata socket caps for <paramref name="itemKey"/>. Returns
    /// <c>null</c> when the item isn't in iteminfo; otherwise
    /// <c>(UseSocket, ValidCount)</c> — <c>UseSocket</c> is non-zero
    /// when the item is socket-capable, <c>ValidCount</c> is the
    /// gamedata-defined max socket count (only meaningful when
    /// <c>UseSocket != 0</c>).
    /// </summary>
    public (byte UseSocket, byte ValidCount)? LookupSocketCaps(uint itemKey)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var rc = NativeMethods.ItemInfoLookupSocketCaps(
            _handle, itemKey, out var useSocket, out var validCount);
        if (rc == NativeMethods.NOT_FOUND)
        {
            return null;
        }
        if (rc != NativeMethods.OK)
        {
            throw new CrimsonSaveException(rc,
                $"crimson_iteminfo_lookup_socket_caps({itemKey}) failed: {ErrorName(rc)}");
        }
        return (useSocket, validCount);
    }

    /// <summary>
    /// Advisory check — does <paramref name="itemKey"/>'s
    /// gamedata-defined allowed-gem list contain
    /// <paramref name="gemKey"/>? Returns <c>null</c> when
    /// <paramref name="itemKey"/> is missing from iteminfo; <c>true</c>
    /// / <c>false</c> when known. CE-bypassed gems load cleanly in
    /// the game even when this returns false; callers decide whether
    /// to warn.
    /// </summary>
    public bool? SocketAllowsGem(uint itemKey, uint gemKey)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var rc = NativeMethods.ItemInfoSocketAllowsGem(
            _handle, itemKey, gemKey, out var allowed);
        if (rc == NativeMethods.NOT_FOUND)
        {
            return null;
        }
        if (rc != NativeMethods.OK)
        {
            throw new CrimsonSaveException(rc,
                $"crimson_iteminfo_socket_allows_gem({itemKey},{gemKey}) failed: {ErrorName(rc)}");
        }
        return allowed != 0;
    }

    /// <summary>
    /// One-shot static-metadata snapshot for <paramref name="itemKey"/>.
    /// Returns <c>null</c> when the item isn't in iteminfo. Read-from a
    /// per-key cache built at handle-load time, so this is the cheapest
    /// way to grab all of the static fields (flags + scalars) at once
    /// — pair with the dedicated <see cref="LookupStringKey"/> /
    /// <see cref="LookupSocketCaps"/> for the variable-length data the
    /// summary intentionally omits.
    /// </summary>
    /// <remarks>
    /// Backs the FindItems detail pane: when the user selects a row,
    /// the VM calls this once and surfaces the 28-bit flag set + key
    /// scalars (item_type, tier, equipable_level, max_endurance,
    /// cooltime, respawn) without 20 round-trips through individual
    /// getters.
    /// </remarks>
    public ItemInfoSummary? LookupSummary(uint itemKey)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var rc = NativeMethods.ItemInfoLookupSummary(_handle, itemKey, out var summary);
        if (rc == NativeMethods.NOT_FOUND)
        {
            return null;
        }
        if (rc != NativeMethods.OK)
        {
            throw new CrimsonSaveException(rc,
                $"crimson_iteminfo_lookup_summary({itemKey}) failed: {ErrorName(rc)}");
        }
        return summary;
    }

    /// <summary>
    /// Convenience getter that returns just the 28-bit flag bitmask
    /// for <paramref name="itemKey"/>. Equivalent to
    /// <c>LookupSummary(itemKey)?.Flags</c> but uses a slimmer FFI
    /// surface — useful for hot paths that only need the booleans.
    /// </summary>
    public ItemInfoFlags? LookupFlags(uint itemKey)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var rc = NativeMethods.ItemInfoLookupFlags(_handle, itemKey, out var bits);
        if (rc == NativeMethods.NOT_FOUND)
        {
            return null;
        }
        if (rc != NativeMethods.OK)
        {
            throw new CrimsonSaveException(rc,
                $"crimson_iteminfo_lookup_flags({itemKey}) failed: {ErrorName(rc)}");
        }
        return (ItemInfoFlags)bits;
    }

    /// <summary>
    /// Number of itemkeys in the canonical gem set (sorted-ascending
    /// union of every item's <c>socket_item_list</c>). Drives the
    /// gem-picker dropdown.
    /// </summary>
    public int CanonicalGemCount
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var rc = NativeMethods.ItemInfoCanonicalGemCount(_handle, out var count);
            if (rc != NativeMethods.OK)
            {
                throw new CrimsonSaveException(rc,
                    $"crimson_iteminfo_canonical_gem_count failed: {ErrorName(rc)}");
            }
            return (int)count;
        }
    }

    /// <summary>
    /// Read the canonical gem itemkey at sorted-ascending index
    /// <paramref name="index"/>. Returns <c>null</c> past the end.
    /// </summary>
    public uint? GetCanonicalGemKey(int index)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        var rc = NativeMethods.ItemInfoCanonicalGemAt(_handle, (uint)index, out var k);
        if (rc == NativeMethods.OUT_OF_RANGE)
        {
            return null;
        }
        if (rc != NativeMethods.OK)
        {
            throw new CrimsonSaveException(rc,
                $"crimson_iteminfo_canonical_gem_at({index}) failed: {ErrorName(rc)}");
        }
        return k;
    }

    public (uint ItemKey, string StringKey)? GetEntry(int index)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegative(index);

        unsafe
        {
            uint outKey = 0;
            nuint required = 0;
            var rc = NativeMethods.ItemInfoGetEntry(_handle, (uint)index,
                out outKey, null, 0, out required);
            if (rc == NativeMethods.OUT_OF_RANGE)
            {
                return null;
            }
            if (rc != NativeMethods.BUFFER_TOO_SMALL && rc != NativeMethods.OK)
            {
                throw new CrimsonSaveException(rc,
                    $"crimson_iteminfo_get_entry({index}) size query failed: {ErrorName(rc)}");
            }
            if (required <= 1)
            {
                return (outKey, string.Empty);
            }
            var rented = ArrayPool<byte>.Shared.Rent((int)required);
            try
            {
                fixed (byte* b = rented)
                {
                    rc = NativeMethods.ItemInfoGetEntry(_handle, (uint)index,
                        out outKey, b, (nuint)rented.Length, out required);
                }
                if (rc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(rc,
                        $"crimson_iteminfo_get_entry({index}) fill failed: {ErrorName(rc)}");
                }
                return (outKey, Encoding.UTF8.GetString(rented, 0, (int)required - 1));
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _handle.Dispose();
    }

    private static string ErrorName(int code) => CrimsonErrorCode.Name(code);
}

/// <summary>
/// SafeHandle wrapper for the native <c>CrimsonItemInfoHandle*</c>.
/// Releases via <c>crimson_iteminfo_free</c>.
/// </summary>
internal sealed class CrimsonItemInfoHandle : OwnedHandle
{
    private protected override void Free(IntPtr ptr) => NativeMethods.ItemInfoFree(ptr);
}
