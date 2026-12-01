namespace CrimsonAtomtic.RustInterop;

// ─────────────────────────────────────────────────────────────────────────────
//  GimmickInfo
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>
/// <c>GimmickInfoKey (u32)</c> → internal name or PALOC-localized title
/// via the hash hop at <c>lo32 = 0x200</c>. Coexists with the legacy
/// PALOC-byte-0x00 path on the editor side — the editor consults this
/// bridge first and falls back to 0x00 when the bridge doesn't cover
/// the value (e.g. <c>LevelGimmickSceneObjectInfoKey</c> values that
/// don't appear in <c>gimmickinfo.pabgb</c> but do appear at PALOC 0x00).
/// </summary>
public sealed class NativeGimmickInfoCatalog : NativeCatalog
{
    /// <summary>PALOC <c>lo32</c> for the localized gimmick title.</summary>
    public const uint TitleLo32 = 0x200;

    private readonly CrimsonGimmickInfoHandle _handle;

    private NativeGimmickInfoCatalog(CrimsonGimmickInfoHandle handle, int entryCount) : base(handle, entryCount) => _handle = handle;

    /// <summary>
    /// Load from the table's body and header. 2.06 moved every row's name
    /// into the header, so the body alone yields no rows there; on older
    /// installs the header is ignored.
    /// </summary>
    public static NativeGimmickInfoCatalog LoadFromBytes(ReadOnlySpan<byte> body, ReadOnlySpan<byte> header)
    {
        unsafe
        {
            fixed (byte* p = body)
            fixed (byte* h = header)
            {
                var rc = NativeMethods.GimmickInfoLoadFromBytesWithHeader(
                    p, (nuint)body.Length, h, (nuint)header.Length, out var raw);
                if (rc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(rc,
                        $"crimson_gimmickinfo_load_from_bytes_with_header(len={body.Length}, header={header.Length}) failed: {NameBuffer.ErrorName(rc)}");
                }
                var handle = OwnedHandle.Own<CrimsonGimmickInfoHandle>(raw);
                var rcCount = NativeMethods.GimmickInfoEntryCount(handle, out var count);
                if (rcCount != NativeMethods.OK)
                {
                    handle.Dispose();
                    throw new CrimsonSaveException(rcCount,
                        $"crimson_gimmickinfo_entry_count failed: {NameBuffer.ErrorName(rcCount)}");
                }
                return new NativeGimmickInfoCatalog(handle, (int)count);
            }
        }
    }

    public string? LookupStringKey(uint gimmickKey)
    {
        ThrowIfDisposed();
        unsafe
        {
            return NameBuffer.ReadString(
                (byte* buf, nuint bufLen, out nuint required) =>
                    NativeMethods.GimmickInfoLookupStringKey(_handle, gimmickKey, buf, bufLen, out required),
                $"crimson_gimmickinfo_lookup_string_key({gimmickKey})");
        }
    }

    public string? LookupDisplayName(uint gimmickKey, NativePalocCatalog paloc, uint lo32 = TitleLo32)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(paloc);
        unsafe
        {
            return NameBuffer.ReadString(
                (byte* buf, nuint bufLen, out nuint required) =>
                    NativeMethods.GimmickInfoLookupDisplayName(
                        _handle, paloc.NativeHandle, gimmickKey, lo32, buf, bufLen, out required),
                $"crimson_gimmickinfo_lookup_display_name({gimmickKey}, 0x{lo32:X})");
        }
    }

    /// <summary>
    /// Two-call enumerate over the loaded gimmick entries by
    /// insertion index. Returns <c>null</c> when <paramref name="index"/>
    /// is past the catalog's end. Used by the Abyss-Gate per-gate
    /// dialog to build the allowlist of abyss / hyperspace
    /// <c>_gimmickInfoKey</c> values.
    /// </summary>
    public (uint Key, string Name)? GetEntry(int index)
    {
        ThrowIfDisposed();
        unsafe
        {
            return NameBuffer.ReadEntry(index,
                (uint i, out uint key, byte* buf, nuint bufLen, out nuint required) =>
                    NativeMethods.GimmickInfoGetEntry(_handle, i, out key, buf, bufLen, out required),
                "crimson_gimmickinfo_get_entry");
        }
    }
}

internal sealed class CrimsonGimmickInfoHandle : OwnedHandle
{
    private protected override void Free(IntPtr ptr) => NativeMethods.GimmickInfoFree(ptr);
}

// ─────────────────────────────────────────────────────────────────────────────
//  CharacterInfo  (cat-byte lo24 strip, PALOC chain at lo32 = 0x30, no hash hop)
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>
/// <c>CharacterKey (u32)</c> → internal name or PALOC-localized display
/// via the dedicated <c>characterinfo.pabgb</c> bridge. The lookup
/// strips a "cat byte" (hi-byte, <c>0x02..=0xFE</c> region / variant /
/// faction marker) before consulting the catalog — so any
/// <c>_characterKey</c> with that high byte set (FieldNPC spawn rows
/// in particular) resolves through this bridge but would have missed
/// the legacy generic PALOC byte-0x30 path that uses the raw u32.
///
/// <para>
/// Resolution preference at the editor's <c>ResolveByFieldTypeName</c>
/// level: <c>LookupDisplayName</c> at <see cref="DisplayNameLo32"/>
/// against the loaded PALOC → internal-name fallback via
/// <c>LookupStringKey</c>. Upstream measured 22% PALOC display + ~100%
/// internal-name coverage on the editor's 221-key sample save.
/// </para>
/// </summary>
public sealed class NativeCharacterInfoCatalog : NativeCatalog
{
    /// <summary>
    /// Default PALOC <c>lo32</c> for character display names. The vast
    /// majority of named characters resolve at this namespace. Pearl
    /// Abyss does ship a handful of characters with display entries at
    /// other <c>lo32</c> values; surfacing them is part of the
    /// "broader CharacterKey PALOC namespaces" follow-on documented in
    /// <c>docs/status.md</c>.
    /// </summary>
    public const uint DisplayNameLo32 = 0x30;

    private readonly CrimsonCharacterInfoHandle _handle;

    private NativeCharacterInfoCatalog(CrimsonCharacterInfoHandle handle, int entryCount) : base(handle, entryCount) => _handle = handle;

    /// <summary>
    /// The faction <paramref name="characterKey"/> belongs to (characterinfo's
    /// faction field), 0 for none, null for an unknown character.
    /// </summary>
    public uint? LookupFactionKey(uint characterKey)
    {
        ThrowIfDisposed();
        var rc = NativeMethods.CharacterInfoLookupFactionKey(_handle, characterKey, out var faction);
        return NameBuffer.NoneOrThrow(rc, "crimson_characterinfo_lookup_faction_key") ? null : faction;
    }

    /// <summary>
    /// Whether the game lets a hero marry this character (the row's
    /// <c>_isMarriageable</c>), or null for an unknown one. Several NPCs in
    /// the world can share a character row.
    /// </summary>
    public bool? LookupMarriageable(uint characterKey)
    {
        ThrowIfDisposed();
        var rc = NativeMethods.CharacterInfoLookupMarriageable(_handle, characterKey, out var marriageable);
        return NameBuffer.NoneOrThrow(rc, "crimson_characterinfo_lookup_marriageable") ? null : marriageable != 0;
    }

    /// <summary>
    /// How many characters belong to <paramref name="factionKey"/>
    /// (characterinfo's faction field). 0 for an unknown faction.
    /// </summary>
    public int FactionMemberCount(uint factionKey)
    {
        ThrowIfDisposed();
        var rc = NativeMethods.CharacterInfoFactionMemberCount(_handle, factionKey, out var count);
        return NameBuffer.NoneOrThrow(rc, "crimson_characterinfo_faction_member_count") ? 0 : (int)count;
    }

    /// <summary>
    /// Load from the table's body and header. 2.06 moved every row's name
    /// into the header, so the body alone yields no rows there; on older
    /// installs the header is ignored.
    /// </summary>
    public static NativeCharacterInfoCatalog LoadFromBytes(ReadOnlySpan<byte> body, ReadOnlySpan<byte> header)
    {
        unsafe
        {
            fixed (byte* p = body)
            fixed (byte* h = header)
            {
                var rc = NativeMethods.CharacterInfoLoadFromBytesWithHeader(
                    p, (nuint)body.Length, h, (nuint)header.Length, out var raw);
                if (rc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(rc,
                        $"crimson_characterinfo_load_from_bytes_with_header(len={body.Length}, header={header.Length}) failed: {NameBuffer.ErrorName(rc)}");
                }
                var handle = OwnedHandle.Own<CrimsonCharacterInfoHandle>(raw);
                var rcCount = NativeMethods.CharacterInfoEntryCount(handle, out var count);
                if (rcCount != NativeMethods.OK)
                {
                    handle.Dispose();
                    throw new CrimsonSaveException(rcCount,
                        $"crimson_characterinfo_entry_count failed: {NameBuffer.ErrorName(rcCount)}");
                }
                return new NativeCharacterInfoCatalog(handle, (int)count);
            }
        }
    }

    public string? LookupStringKey(uint characterKey)
    {
        ThrowIfDisposed();
        unsafe
        {
            return NameBuffer.ReadString(
                (byte* buf, nuint bufLen, out nuint required) =>
                    NativeMethods.CharacterInfoLookupStringKey(_handle, characterKey, buf, bufLen, out required),
                $"crimson_characterinfo_lookup_string_key({characterKey})");
        }
    }

    public string? LookupDisplayName(uint characterKey, NativePalocCatalog paloc, uint lo32 = DisplayNameLo32)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(paloc);
        unsafe
        {
            return NameBuffer.ReadString(
                (byte* buf, nuint bufLen, out nuint required) =>
                    NativeMethods.CharacterInfoLookupDisplayName(
                        _handle, paloc.NativeHandle, characterKey, lo32, buf, bufLen, out required),
                $"crimson_characterinfo_lookup_display_name({characterKey}, 0x{lo32:X})");
        }
    }

    /// <summary>
    /// Two-call enumerate over the loaded characterinfo entries by
    /// insertion index. Returns <c>null</c> when <paramref name="index"/>
    /// is past the catalog's end. The key is the lo24 row key (no
    /// cat-byte); save-side <c>_characterKey</c> values still need the
    /// strip before matching against these.
    /// </summary>
    public (uint Key, string Name)? GetEntry(int index)
    {
        ThrowIfDisposed();
        unsafe
        {
            return NameBuffer.ReadEntry(index,
                (uint i, out uint key, byte* buf, nuint bufLen, out nuint required) =>
                    NativeMethods.CharacterInfoGetEntry(_handle, i, out key, buf, bufLen, out required),
                "crimson_characterinfo_get_entry");
        }
    }

    /// <summary>
    /// Resolve <paramref name="characterKey"/> to its best-scoring NPC
    /// portrait DDS path against <paramref name="portraitListBuffer"/>
    /// (the raw NUL-separated buffer from
    /// <see cref="IPazExtractor.ListNpcPortraits"/>). Returns
    /// <c>null</c> when the character has no resolvable name at either
    /// the display-name or internal-name surface, or when no portrait
    /// scored above zero.
    /// </summary>
    /// <param name="characterKey">Save-side _characterKey (cat-byte tolerated).</param>
    /// <param name="paloc">Loaded PALOC for the display-name primary signal.</param>
    /// <param name="portraitListBuffer">
    /// NUL-separated UTF-8 portrait paths emitted by
    /// <c>crimson_paz_list_npc_portraits</c>. Empty span = no portraits
    /// to match against; the call short-circuits to <c>null</c>.
    /// </param>
    /// <returns>
    /// Tuple of the winning portrait's <c>&lt;dir&gt;/&lt;filename&gt;</c>
    /// path plus a confidence score (0 = no match, ~30 = noise floor,
    /// ~100 = exact normalised match). Callers apply their own
    /// threshold.
    /// </returns>
    public (string Path, int Score)? ResolvePortrait(
        uint characterKey,
        NativePalocCatalog paloc,
        ReadOnlySpan<byte> portraitListBuffer)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(paloc);
        if (portraitListBuffer.IsEmpty)
        {
            return null;
        }
        // Two-call buffer pattern inlined (vs. the NameBuffer.ReadString
        // helper used by other lookups) because C# can't capture a
        // `fixed` local in a lambda — we need the portrait-list pointer
        // pinned across both calls and that has to live in straight-
        // line code.
        unsafe
        {
            fixed (byte* listPtr = portraitListBuffer)
            {
                var listLen = (nuint)portraitListBuffer.Length;
                nuint required = 0;
                int score = 0;
                int rc = NativeMethods.CharacterInfoResolvePortrait(
                    _handle, paloc.NativeHandle, characterKey,
                    listPtr, listLen,
                    null, 0, out required,
                    out score);
                if (rc == NativeMethods.NOT_FOUND)
                {
                    return null;
                }
                if (rc != NativeMethods.BUFFER_TOO_SMALL && rc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(rc,
                        $"crimson_characterinfo_resolve_portrait({characterKey}) " +
                        $"size query failed: {NameBuffer.ErrorName(rc)}");
                }
                if (required == 0)
                {
                    return null;
                }
                Span<byte> outBuf = required <= 256
                    ? stackalloc byte[(int)required]
                    : new byte[required];
                fixed (byte* outPtr = outBuf)
                {
                    rc = NativeMethods.CharacterInfoResolvePortrait(
                        _handle, paloc.NativeHandle, characterKey,
                        listPtr, listLen,
                        outPtr, (nuint)outBuf.Length, out _,
                        out score);
                }
                if (rc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(rc,
                        $"crimson_characterinfo_resolve_portrait({characterKey}) " +
                        $"fill failed: {NameBuffer.ErrorName(rc)}");
                }
                // Strip the trailing NUL the Rust side writes for C-string
                // compatibility — mirror NameBuffer.ReadString's behaviour.
                var len = outBuf.Length;
                while (len > 0 && outBuf[len - 1] == 0)
                {
                    len--;
                }
                var path = System.Text.Encoding.UTF8.GetString(outBuf[..len]);
                return (path, score);
            }
        }
    }

    /// <summary>
    /// Merge a DLC copy of this table (e.g. <c>characterinfo.dlc_01</c>):
    /// rows whose key this table lacks are appended, so existing indices
    /// keep their place and a key in both keeps the base row. Returns the
    /// number of rows added (0 when merged twice).
    /// </summary>
    public int MergeDlcFromBytes(ReadOnlySpan<byte> body, ReadOnlySpan<byte> header)
    {
        ThrowIfDisposed();
        unsafe
        {
            fixed (byte* b = body)
            fixed (byte* h = header)
            {
                var rc = NativeMethods.CharacterInfoMergeDlcFromBytes(
                    _handle, b, (nuint)body.Length, h, (nuint)header.Length, out var added);
                if (rc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(rc,
                        $"crimson_characterinfo_merge_dlc_from_bytes(len={body.Length}, header={header.Length}) failed: {NameBuffer.ErrorName(rc)}");
                }
                if (NativeMethods.CharacterInfoEntryCount(_handle, out var count) == NativeMethods.OK)
                {
                    Rows = (int)count;
                }
                return (int)added;
            }
        }
    }
}

internal sealed class CrimsonCharacterInfoHandle : OwnedHandle
{
    private protected override void Free(IntPtr ptr) => NativeMethods.CharacterInfoFree(ptr);
}

// ─────────────────────────────────────────────────────────────────────────────
//  SubLevelInfo  (Pattern A only — no PALOC chain exposed)
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>
/// <c>SubLevelKey (u32)</c> → internal name. Sub-level entries don't
/// have a localized title bridge yet (no <c>lookup_display_name</c>
/// exported); the internal name is the user-facing label.
/// </summary>
public sealed class NativeSubLevelInfoCatalog : NativeCatalog
{
    private readonly CrimsonSubLevelInfoHandle _handle;

    private NativeSubLevelInfoCatalog(CrimsonSubLevelInfoHandle handle, int entryCount) : base(handle, entryCount) => _handle = handle;

    /// <summary>
    /// Load from the table's body and header. 2.06 moved every row's name
    /// into the header, so the body alone yields no rows there; on older
    /// installs the header is ignored.
    /// </summary>
    public static NativeSubLevelInfoCatalog LoadFromBytes(ReadOnlySpan<byte> body, ReadOnlySpan<byte> header)
    {
        unsafe
        {
            fixed (byte* p = body)
            fixed (byte* h = header)
            {
                var rc = NativeMethods.SubLevelInfoLoadFromBytesWithHeader(
                    p, (nuint)body.Length, h, (nuint)header.Length, out var raw);
                if (rc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(rc,
                        $"crimson_sublevelinfo_load_from_bytes_with_header(len={body.Length}, header={header.Length}) failed: {NameBuffer.ErrorName(rc)}");
                }
                var handle = OwnedHandle.Own<CrimsonSubLevelInfoHandle>(raw);
                var rcCount = NativeMethods.SubLevelInfoEntryCount(handle, out var count);
                if (rcCount != NativeMethods.OK)
                {
                    handle.Dispose();
                    throw new CrimsonSaveException(rcCount,
                        $"crimson_sublevelinfo_entry_count failed: {NameBuffer.ErrorName(rcCount)}");
                }
                return new NativeSubLevelInfoCatalog(handle, (int)count);
            }
        }
    }

    public string? LookupStringKey(uint subLevelKey)
    {
        ThrowIfDisposed();
        unsafe
        {
            return NameBuffer.ReadString(
                (byte* buf, nuint bufLen, out nuint required) =>
                    NativeMethods.SubLevelInfoLookupStringKey(_handle, subLevelKey, buf, bufLen, out required),
                $"crimson_sublevelinfo_lookup_string_key({subLevelKey})");
        }
    }
}

internal sealed class CrimsonSubLevelInfoHandle : OwnedHandle
{
    private protected override void Free(IntPtr ptr) => NativeMethods.SubLevelInfoFree(ptr);
}
