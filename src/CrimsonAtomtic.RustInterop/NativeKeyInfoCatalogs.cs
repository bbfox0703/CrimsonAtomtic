using System.Buffers;
using System.Text;

namespace CrimsonAtomtic.RustInterop;

// ─────────────────────────────────────────────────────────────────────────────
//  Bridges to the c_abi key-resolver tables (mission, quest, stage,
//  knowledge, skill, gauge and the other static-info tables). Each loads one
//  table and resolves a key to its string key and, for the tables PALOC
//  names, its display name (lookup_display_name chains through PALOC via
//  hashlittle2).
//
//  They share the two-call buffer dance for string output, which
//  [NameBuffer.ReadString] holds once; each catalog composes it with its own
//  [LibraryImport] entry points. get_entry has a NativeMethods binding but no
//  managed wrapper: the editor gets these keys from the save and never
//  enumerates a table.
// ─────────────────────────────────────────────────────────────────────────────

internal static class NameBuffer
{
    /// <summary>
    /// Run the canonical two-call buffer dance against a native getter.
    ///
    /// <para>Pass <c>(buf=null, bufLen=0)</c> first to learn the required
    /// size; allocate; pass again to fill. The pattern is identical
    /// across every <c>crimson_*_lookup_*</c> / <c>crimson_*_get_entry</c>
    /// surface, so we abstract it once and let each catalog plug in its
    /// own native delegate.</para>
    ///
    /// <para>The <c>required</c> count from native includes the trailing
    /// NUL, so the decoded string length is <c>required - 1</c>.</para>
    /// </summary>
    public static unsafe string? ReadString(NativeStringGetter call, string errPrefix)
    {
        nuint required = 0;
        var rc = call(null, 0, out required);
        if (rc == NativeMethods.NOT_FOUND)
        {
            return null;
        }
        if (rc != NativeMethods.BUFFER_TOO_SMALL && rc != NativeMethods.OK)
        {
            throw new CrimsonSaveException(rc, $"{errPrefix} size query failed: {ErrorName(rc)}");
        }
        if (required <= 1)
        {
            return string.Empty;
        }
        var rented = ArrayPool<byte>.Shared.Rent(checked((int)required));
        try
        {
            nuint written;
            fixed (byte* b = rented)
            {
                rc = call(b, (nuint)rented.Length, out written);
            }
            if (rc != NativeMethods.OK)
            {
                throw new CrimsonSaveException(rc, $"{errPrefix} fill failed: {ErrorName(rc)}");
            }
            // The fill's own length (with its NUL), not the size query's.
            return written <= 1 ? string.Empty : Encoding.UTF8.GetString(rented, 0, checked((int)written) - 1);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    /// <summary>Native getter signature shared by every two-call lookup.</summary>
    public unsafe delegate int NativeStringGetter(byte* buf, nuint bufLen, out nuint required);

    /// <summary>Native getter signature of the <c>*_get_entry</c> enumerators.</summary>
    public unsafe delegate int NativeEntryGetter(uint index, out uint key, byte* buf, nuint bufLen, out nuint required);

    /// <summary>
    /// The key and name of row <paramref name="index"/>, or null past the end,
    /// through the same two calls as <see cref="ReadString"/>.
    /// </summary>
    public static unsafe (uint Key, string Name)? ReadEntry(int index, NativeEntryGetter call, string function)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        uint key = 0;
        var past = false;
        var name = ReadString(
            (byte* buf, nuint bufLen, out nuint required) =>
            {
                var rc = call((uint)index, out key, buf, bufLen, out required);
                past = rc == NativeMethods.OUT_OF_RANGE;
                return past ? NativeMethods.NOT_FOUND : rc;
            },
            $"{function}({index})");
        return past || name is null ? null : (key, name);
    }

    /// <summary>
    /// For a lookup's status: false on <c>OK</c>, true when the key or index
    /// is simply not there (<c>NOT_FOUND</c> / <c>OUT_OF_RANGE</c>), and a
    /// <see cref="CrimsonSaveException"/> for any other code, which is a
    /// failure, not an answer.
    /// </summary>
    public static bool NoneOrThrow(int rc, string function) => rc switch
    {
        NativeMethods.OK => false,
        NativeMethods.NOT_FOUND or NativeMethods.OUT_OF_RANGE => true,
        _ => throw new CrimsonSaveException(rc, $"{function} failed: {CrimsonErrorCode.Name(rc)}"),
    };

    public static string ErrorName(int code) => CrimsonErrorCode.Name(code);
}

// ─────────────────────────────────────────────────────────────────────────────
//  MissionInfo
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>
/// <c>MissionKey (u32)</c> → internal name or PALOC-localized title.
/// Backed by <c>crimson_missioninfo_*</c>. Display-name path needs an
/// English (or alt-language) <see cref="NativePalocCatalog"/> so the
/// hash-hop chain can resolve in one FFI call.
/// </summary>
public sealed class NativeMissionInfoCatalog : NativeCatalog
{
    /// <summary>PALOC <c>lo32</c> for the individual mission title.</summary>
    public const uint TitleLo32 = 0x101;

    private readonly CrimsonMissionInfoHandle _handle;

    private NativeMissionInfoCatalog(CrimsonMissionInfoHandle handle, int entryCount) : base(handle, entryCount) => _handle = handle;

    /// <summary>
    /// Load from the table's body and header. 2.06 moved every row's name
    /// into the header, so the body alone yields no rows there; on older
    /// installs the header is ignored.
    /// </summary>
    public static NativeMissionInfoCatalog LoadFromBytes(ReadOnlySpan<byte> body, ReadOnlySpan<byte> header)
    {
        unsafe
        {
            fixed (byte* p = body)
            fixed (byte* h = header)
            {
                var rc = NativeMethods.MissionInfoLoadFromBytesWithHeader(
                    p, (nuint)body.Length, h, (nuint)header.Length, out var raw);
                if (rc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(rc,
                        $"crimson_missioninfo_load_from_bytes_with_header(len={body.Length}, header={header.Length}) failed: {NameBuffer.ErrorName(rc)}");
                }
                var handle = OwnedHandle.Own<CrimsonMissionInfoHandle>(raw);
                var rcCount = NativeMethods.MissionInfoEntryCount(handle, out var count);
                if (rcCount != NativeMethods.OK)
                {
                    handle.Dispose();
                    throw new CrimsonSaveException(rcCount,
                        $"crimson_missioninfo_entry_count failed: {NameBuffer.ErrorName(rcCount)}");
                }
                return new NativeMissionInfoCatalog(handle, (int)count);
            }
        }
    }

    /// <summary>Internal ASCII identifier (e.g. <c>Mission_Intro_Tutorial_I</c>); null if the key isn't in the table.</summary>
    public string? LookupStringKey(uint missionKey)
    {
        ThrowIfDisposed();
        unsafe
        {
            return NameBuffer.ReadString(
                (byte* buf, nuint bufLen, out nuint required) =>
                    NativeMethods.MissionInfoLookupStringKey(_handle, missionKey, buf, bufLen, out required),
                $"crimson_missioninfo_lookup_string_key({missionKey})");
        }
    }

    /// <summary>
    /// Localized display title via the hash hop. <paramref name="lo32"/>
    /// defaults to <see cref="TitleLo32"/> (individual quest title);
    /// pass <c>0x100</c> for the sub-arc heading variant.
    /// </summary>
    public string? LookupDisplayName(uint missionKey, NativePalocCatalog paloc, uint lo32 = TitleLo32)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(paloc);
        unsafe
        {
            return NameBuffer.ReadString(
                (byte* buf, nuint bufLen, out nuint required) =>
                    NativeMethods.MissionInfoLookupDisplayName(
                        _handle, paloc.NativeHandle, missionKey, lo32, buf, bufLen, out required),
                $"crimson_missioninfo_lookup_display_name({missionKey}, 0x{lo32:X})");
        }
    }

    /// <summary>
    /// Enumerate the <paramref name="index"/>'th
    /// <c>(MissionKey, internal_name)</c> pair from the table's insertion
    /// order. Returns <c>null</c> when the index is out of range. Used
    /// by Browse Challenges to walk every entry and filter by
    /// <c>internal_name</c> prefix (e.g. <c>Challenge_*</c>).
    ///
    /// <para>Caveat: the underlying anchor-scan parser may currently
    /// emit rows whose <c>internal_name</c> contains U+FFFD bytes
    /// (16% of missioninfo rows in 1.06 — see issue
    /// <c>001-missioninfo-invalid-utf8-names.md</c>). Callers that
    /// filter by ASCII prefix won't trip on those rows, but callers
    /// iterating blindly should plan to skip names containing
    /// <c>�</c>.</para>
    /// </summary>
    public (uint Key, string Name)? GetEntry(int index)
    {
        ThrowIfDisposed();
        unsafe
        {
            return NameBuffer.ReadEntry(index,
                (uint i, out uint key, byte* buf, nuint bufLen, out nuint required) =>
                    NativeMethods.MissionInfoGetEntry(_handle, i, out key, buf, bufLen, out required),
                "crimson_missioninfo_get_entry");
        }
    }
}

internal sealed class CrimsonMissionInfoHandle : OwnedHandle
{
    private protected override void Free(IntPtr ptr) => NativeMethods.MissionInfoFree(ptr);
}

// ─────────────────────────────────────────────────────────────────────────────
//  QuestInfo
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>
/// <c>QuestKey (u32)</c> → internal name or PALOC-localized arc heading.
/// Quest entries in the game's terminology are the sub-arc / region
/// headings shown above individual quests ("## Trials of Kindness", etc.).
/// </summary>
public sealed class NativeQuestInfoCatalog : NativeCatalog
{
    /// <summary>PALOC <c>lo32</c> for the quest arc heading.</summary>
    public const uint ArcLo32 = 0x100;

    private readonly CrimsonQuestInfoHandle _handle;

    private NativeQuestInfoCatalog(CrimsonQuestInfoHandle handle, int entryCount) : base(handle, entryCount) => _handle = handle;

    /// <summary>
    /// Load through the table's index, the game's own row list. The only
    /// loader: the old headerless body scan dropped rows whose name failed
    /// its validation, and on 2.06, where names moved into the index, it
    /// found no rows at all.
    /// </summary>
    public static NativeQuestInfoCatalog LoadFromBytes(ReadOnlySpan<byte> pabgb, ReadOnlySpan<byte> pabgh)
    {
        unsafe
        {
            fixed (byte* b = pabgb)
            fixed (byte* h = pabgh)
            {
                var rc = NativeMethods.QuestInfoLoadFromBytesWithPabgh(
                    b, (nuint)pabgb.Length, h, (nuint)pabgh.Length, out var raw);
                if (rc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(rc,
                        $"crimson_questinfo_load_from_bytes_with_pabgh(len={pabgb.Length}) failed: {NameBuffer.ErrorName(rc)}");
                }
                var handle = OwnedHandle.Own<CrimsonQuestInfoHandle>(raw);
                var rcCount = NativeMethods.QuestInfoEntryCount(handle, out var count);
                if (rcCount != NativeMethods.OK)
                {
                    handle.Dispose();
                    throw new CrimsonSaveException(rcCount,
                        $"crimson_questinfo_entry_count failed: {NameBuffer.ErrorName(rcCount)}");
                }
                return new NativeQuestInfoCatalog(handle, (int)count);
            }
        }
    }

    public string? LookupStringKey(uint questKey)
    {
        ThrowIfDisposed();
        unsafe
        {
            return NameBuffer.ReadString(
                (byte* buf, nuint bufLen, out nuint required) =>
                    NativeMethods.QuestInfoLookupStringKey(_handle, questKey, buf, bufLen, out required),
                $"crimson_questinfo_lookup_string_key({questKey})");
        }
    }

    public string? LookupDisplayName(uint questKey, NativePalocCatalog paloc, uint lo32 = ArcLo32)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(paloc);
        unsafe
        {
            return NameBuffer.ReadString(
                (byte* buf, nuint bufLen, out nuint required) =>
                    NativeMethods.QuestInfoLookupDisplayName(
                        _handle, paloc.NativeHandle, questKey, lo32, buf, bufLen, out required),
                $"crimson_questinfo_lookup_display_name({questKey}, 0x{lo32:X})");
        }
    }
}

internal sealed class CrimsonQuestInfoHandle : OwnedHandle
{
    private protected override void Free(IntPtr ptr) => NativeMethods.QuestInfoFree(ptr);
}

// ─────────────────────────────────────────────────────────────────────────────
//  StageInfo
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>
/// <c>StageKey (u32)</c> → internal name or PALOC-localized title /
/// description. lo32 = 0x101 for the title, 0x102 for the description.
/// </summary>
public sealed class NativeStageInfoCatalog : NativeCatalog
{
    /// <summary>PALOC <c>lo32</c> for the stage title.</summary>
    public const uint TitleLo32 = 0x101;
    /// <summary>PALOC <c>lo32</c> for the stage description / shop text.</summary>
    public const uint DescriptionLo32 = 0x102;

    private readonly CrimsonStageInfoHandle _handle;

    private NativeStageInfoCatalog(CrimsonStageInfoHandle handle, int entryCount) : base(handle, entryCount) => _handle = handle;

    /// <summary>
    /// Load through the table's index, the game's own row list. The only
    /// loader: the old headerless body scan missed thousands of rows on
    /// 2.04, and on 2.06, where names moved into the index, it found none.
    /// </summary>
    public static NativeStageInfoCatalog LoadFromBytes(ReadOnlySpan<byte> pabgb, ReadOnlySpan<byte> pabgh)
    {
        unsafe
        {
            fixed (byte* b = pabgb)
            fixed (byte* h = pabgh)
            {
                var rc = NativeMethods.StageInfoLoadFromBytesWithPabgh(
                    b, (nuint)pabgb.Length, h, (nuint)pabgh.Length, out var raw);
                if (rc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(rc,
                        $"crimson_stageinfo_load_from_bytes_with_pabgh(len={pabgb.Length}) failed: {NameBuffer.ErrorName(rc)}");
                }
                var handle = OwnedHandle.Own<CrimsonStageInfoHandle>(raw);
                var rcCount = NativeMethods.StageInfoEntryCount(handle, out var count);
                if (rcCount != NativeMethods.OK)
                {
                    handle.Dispose();
                    throw new CrimsonSaveException(rcCount,
                        $"crimson_stageinfo_entry_count failed: {NameBuffer.ErrorName(rcCount)}");
                }
                return new NativeStageInfoCatalog(handle, (int)count);
            }
        }
    }

    public string? LookupStringKey(uint stageKey)
    {
        ThrowIfDisposed();
        unsafe
        {
            return NameBuffer.ReadString(
                (byte* buf, nuint bufLen, out nuint required) =>
                    NativeMethods.StageInfoLookupStringKey(_handle, stageKey, buf, bufLen, out required),
                $"crimson_stageinfo_lookup_string_key({stageKey})");
        }
    }

    public string? LookupDisplayName(uint stageKey, NativePalocCatalog paloc, uint lo32 = TitleLo32)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(paloc);
        unsafe
        {
            return NameBuffer.ReadString(
                (byte* buf, nuint bufLen, out nuint required) =>
                    NativeMethods.StageInfoLookupDisplayName(
                        _handle, paloc.NativeHandle, stageKey, lo32, buf, bufLen, out required),
                $"crimson_stageinfo_lookup_display_name({stageKey}, 0x{lo32:X})");
        }
    }
}

internal sealed class CrimsonStageInfoHandle : OwnedHandle
{
    private protected override void Free(IntPtr ptr) => NativeMethods.StageInfoFree(ptr);
}

// ─────────────────────────────────────────────────────────────────────────────
//  KnowledgeInfo
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>
/// <c>KnowledgeKey (u32)</c> → internal name or PALOC-localized title.
/// Knowledge entries live at <c>lo32 = 0x490</c> (title) and
/// <c>0x491</c> (description).
/// </summary>
public sealed class NativeKnowledgeInfoCatalog : NativeCatalog
{
    public const uint TitleLo32 = 0x490;
    public const uint DescriptionLo32 = 0x491;

    private readonly CrimsonKnowledgeInfoHandle _handle;

    /// <summary>For bridges that resolve through a knowledge row (faction-node place names).</summary>
    internal CrimsonKnowledgeInfoHandle NativeHandle => _handle;

    private NativeKnowledgeInfoCatalog(CrimsonKnowledgeInfoHandle handle, int entryCount)
        : base(handle, entryCount) => _handle = handle;

    /// <summary>
    /// Load from the table's body and header. 2.06 moved every row's name
    /// into the header, so the body alone yields no rows there; on older
    /// installs the header is ignored.
    /// </summary>
    public static NativeKnowledgeInfoCatalog LoadFromBytes(ReadOnlySpan<byte> body, ReadOnlySpan<byte> header)
    {
        unsafe
        {
            fixed (byte* p = body)
            fixed (byte* h = header)
            {
                var rc = NativeMethods.KnowledgeInfoLoadFromBytesWithHeader(
                    p, (nuint)body.Length, h, (nuint)header.Length, out var raw);
                if (rc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(rc,
                        $"crimson_knowledgeinfo_load_from_bytes_with_header(len={body.Length}, header={header.Length}) failed: {NameBuffer.ErrorName(rc)}");
                }
                var handle = OwnedHandle.Own<CrimsonKnowledgeInfoHandle>(raw);
                var rcCount = NativeMethods.KnowledgeInfoEntryCount(handle, out var count);
                if (rcCount != NativeMethods.OK)
                {
                    handle.Dispose();
                    throw new CrimsonSaveException(rcCount,
                        $"crimson_knowledgeinfo_entry_count failed: {NameBuffer.ErrorName(rcCount)}");
                }
                return new NativeKnowledgeInfoCatalog(handle, (int)count);
            }
        }
    }

    public string? LookupStringKey(uint knowledgeKey)
    {
        ThrowIfDisposed();
        unsafe
        {
            return NameBuffer.ReadString(
                (byte* buf, nuint bufLen, out nuint required) =>
                    NativeMethods.KnowledgeInfoLookupStringKey(_handle, knowledgeKey, buf, bufLen, out required),
                $"crimson_knowledgeinfo_lookup_string_key({knowledgeKey})");
        }
    }

    public string? LookupDisplayName(uint knowledgeKey, NativePalocCatalog paloc, uint lo32 = TitleLo32)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(paloc);
        unsafe
        {
            return NameBuffer.ReadString(
                (byte* buf, nuint bufLen, out nuint required) =>
                    NativeMethods.KnowledgeInfoLookupDisplayName(
                        _handle, paloc.NativeHandle, knowledgeKey, lo32, buf, bufLen, out required),
                $"crimson_knowledgeinfo_lookup_display_name({knowledgeKey}, 0x{lo32:X})");
        }
    }

    /// <summary>
    /// Two-call enumerate over the loaded knowledge entries by
    /// insertion index. Returns <c>null</c> when <paramref name="index"/>
    /// is past the catalog's end. Used by the Abyss-Gate bulk-unlock
    /// flow to scan all knowledge keys for the abyss / hyperspace
    /// name prefixes.
    /// </summary>
    public (uint Key, string Name)? GetEntry(int index)
    {
        ThrowIfDisposed();
        unsafe
        {
            return NameBuffer.ReadEntry(index,
                (uint i, out uint key, byte* buf, nuint bufLen, out nuint required) =>
                    NativeMethods.KnowledgeInfoGetEntry(_handle, i, out key, buf, bufLen, out required),
                "crimson_knowledgeinfo_get_entry");
        }
    }

    /// <summary>
    /// Merge a DLC copy of this table (e.g. <c>knowledgeinfo.dlc_01</c>):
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
                var rc = NativeMethods.KnowledgeInfoMergeDlcFromBytes(
                    _handle, b, (nuint)body.Length, h, (nuint)header.Length, out var added);
                if (rc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(rc,
                        $"crimson_knowledgeinfo_merge_dlc_from_bytes(len={body.Length}, header={header.Length}) failed: {NameBuffer.ErrorName(rc)}");
                }
                if (NativeMethods.KnowledgeInfoEntryCount(_handle, out var count) == NativeMethods.OK)
                {
                    Rows = (int)count;
                }
                return (int)added;
            }
        }
    }
}

internal sealed class CrimsonKnowledgeInfoHandle : OwnedHandle
{
    private protected override void Free(IntPtr ptr) => NativeMethods.KnowledgeInfoFree(ptr);
}

// ─────────────────────────────────────────────────────────────────────────────
//  QuestGaugeInfo  (no PALOC chain — internal name IS the label)
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>
/// <c>QuestGaugeKey (u32)</c> → internal name. Gauges aren't in PALOC,
/// so this is the only resolution surface (no <c>LookupDisplayName</c>).
/// </summary>
public sealed class NativeQuestGaugeInfoCatalog : NativeCatalog
{
    private readonly CrimsonQuestGaugeInfoHandle _handle;

    private NativeQuestGaugeInfoCatalog(CrimsonQuestGaugeInfoHandle handle, int entryCount) : base(handle, entryCount) => _handle = handle;

    /// <summary>
    /// Load from the table's body and header. 2.06 moved every row's name
    /// into the header, so the body alone yields no rows there; on older
    /// installs the header is ignored.
    /// </summary>
    public static NativeQuestGaugeInfoCatalog LoadFromBytes(ReadOnlySpan<byte> body, ReadOnlySpan<byte> header)
    {
        unsafe
        {
            fixed (byte* p = body)
            fixed (byte* h = header)
            {
                var rc = NativeMethods.QuestGaugeInfoLoadFromBytesWithHeader(
                    p, (nuint)body.Length, h, (nuint)header.Length, out var raw);
                if (rc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(rc,
                        $"crimson_questgaugeinfo_load_from_bytes_with_header(len={body.Length}, header={header.Length}) failed: {NameBuffer.ErrorName(rc)}");
                }
                var handle = OwnedHandle.Own<CrimsonQuestGaugeInfoHandle>(raw);
                var rcCount = NativeMethods.QuestGaugeInfoEntryCount(handle, out var count);
                if (rcCount != NativeMethods.OK)
                {
                    handle.Dispose();
                    throw new CrimsonSaveException(rcCount,
                        $"crimson_questgaugeinfo_entry_count failed: {NameBuffer.ErrorName(rcCount)}");
                }
                return new NativeQuestGaugeInfoCatalog(handle, (int)count);
            }
        }
    }

    public string? LookupStringKey(uint gaugeKey)
    {
        ThrowIfDisposed();
        unsafe
        {
            return NameBuffer.ReadString(
                (byte* buf, nuint bufLen, out nuint required) =>
                    NativeMethods.QuestGaugeInfoLookupStringKey(_handle, gaugeKey, buf, bufLen, out required),
                $"crimson_questgaugeinfo_lookup_string_key({gaugeKey})");
        }
    }
}

internal sealed class CrimsonQuestGaugeInfoHandle : OwnedHandle
{
    private protected override void Free(IntPtr ptr) => NativeMethods.QuestGaugeInfoFree(ptr);
}

// ─────────────────────────────────────────────────────────────────────────────
//  SkillInfo  (two-file load — pabgh + pabgb — and no PALOC chain)
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>
/// <c>SkillKey (u32)</c> → internal name. Loaded from the pair
/// <c>skill.pabgh</c> (index) + <c>skill.pabgb</c> (body). Skills don't
/// resolve through PALOC in the current model, so the internal name is
/// the user-facing label.
/// </summary>
public sealed class NativeSkillInfoCatalog : NativeCatalog
{
    private readonly CrimsonSkillInfoHandle _handle;

    private NativeSkillInfoCatalog(CrimsonSkillInfoHandle handle, int entryCount) : base(handle, entryCount) => _handle = handle;

    public static NativeSkillInfoCatalog LoadFromBytes(ReadOnlySpan<byte> pabgb, ReadOnlySpan<byte> pabgh)
    {
        unsafe
        {
            fixed (byte* ph = pabgh)
            fixed (byte* pb = pabgb)
            {
                var rc = NativeMethods.SkillInfoLoadFromBytes(
                    ph, (nuint)pabgh.Length, pb, (nuint)pabgb.Length, out var raw);
                if (rc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(rc,
                        $"crimson_skillinfo_load_from_bytes(pabgh={pabgh.Length},pabgb={pabgb.Length}) failed: {NameBuffer.ErrorName(rc)}");
                }
                var handle = OwnedHandle.Own<CrimsonSkillInfoHandle>(raw);
                var rcCount = NativeMethods.SkillInfoEntryCount(handle, out var count);
                if (rcCount != NativeMethods.OK)
                {
                    handle.Dispose();
                    throw new CrimsonSaveException(rcCount,
                        $"crimson_skillinfo_entry_count failed: {NameBuffer.ErrorName(rcCount)}");
                }
                return new NativeSkillInfoCatalog(handle, (int)count);
            }
        }
    }

    public string? LookupStringKey(uint skillKey)
    {
        ThrowIfDisposed();
        unsafe
        {
            return NameBuffer.ReadString(
                (byte* buf, nuint bufLen, out nuint required) =>
                    NativeMethods.SkillInfoLookupStringKey(_handle, skillKey, buf, bufLen, out required),
                $"crimson_skillinfo_lookup_string_key({skillKey})");
        }
    }
}

internal sealed class CrimsonSkillInfoHandle : OwnedHandle
{
    private protected override void Free(IntPtr ptr) => NativeMethods.SkillInfoFree(ptr);
}

// ─────────────────────────────────────────────────────────────────────────────
//  StoreInfo  (two-file load — pabgb + pabgh — and no PALOC chain)
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>
/// <c>StoreKey (u16-widened-u32)</c> → row internal name
/// (e.g. <c>"Store_Her_General"</c>, <c>"Store_BlackMarket"</c>). 292
/// rows in 1.07. Name-only — no <c>LookupDisplayName</c> entry point,
/// stores aren't (yet) on a PALOC chain. The internal template name is
/// what the editor surfaces; future work could probe PALOC for
/// localized store titles.
/// </summary>
public sealed class NativeStoreInfoCatalog : NativeCatalog
{
    private readonly CrimsonStoreInfoHandle _handle;

    private NativeStoreInfoCatalog(CrimsonStoreInfoHandle handle, int entryCount) : base(handle, entryCount) => _handle = handle;

    public static NativeStoreInfoCatalog LoadFromBytes(
        ReadOnlySpan<byte> pabgb, ReadOnlySpan<byte> pabgh)
    {
        unsafe
        {
            fixed (byte* pb = pabgb)
            fixed (byte* ph = pabgh)
            {
                var rc = NativeMethods.StoreInfoLoadFromBytes(
                    pb, (nuint)pabgb.Length, ph, (nuint)pabgh.Length, out var raw);
                if (rc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(rc,
                        $"crimson_store_info_load_from_bytes(pabgb={pabgb.Length},pabgh={pabgh.Length}) " +
                        $"failed: {NameBuffer.ErrorName(rc)}");
                }
                var handle = OwnedHandle.Own<CrimsonStoreInfoHandle>(raw);
                var rcCount = NativeMethods.StoreInfoEntryCount(handle, out var count);
                if (rcCount != NativeMethods.OK)
                {
                    handle.Dispose();
                    throw new CrimsonSaveException(rcCount,
                        $"crimson_store_info_entry_count failed: {NameBuffer.ErrorName(rcCount)}");
                }
                return new NativeStoreInfoCatalog(handle, (int)count);
            }
        }
    }

    public string? LookupStringKey(uint storeKey)
    {
        ThrowIfDisposed();
        unsafe
        {
            return NameBuffer.ReadString(
                (byte* buf, nuint bufLen, out nuint required) =>
                    NativeMethods.StoreInfoLookupStringKey(_handle, storeKey, buf, bufLen, out required),
                $"crimson_store_info_lookup_string_key({storeKey})");
        }
    }

    /// <summary>
    /// Two-call enumeration by insertion index. Returns <c>null</c> when
    /// <paramref name="index"/> is past the catalog's end. Drives the
    /// Vendor Buyback dialog's distinct-store dropdown.
    /// </summary>
    public (uint Key, string Name)? GetEntry(int index)
    {
        ThrowIfDisposed();
        unsafe
        {
            return NameBuffer.ReadEntry(index,
                (uint i, out uint key, byte* buf, nuint bufLen, out nuint required) =>
                    NativeMethods.StoreInfoGetEntry(_handle, i, out key, buf, bufLen, out required),
                "crimson_store_info_get_entry");
        }
    }
}

internal sealed class CrimsonStoreInfoHandle : OwnedHandle
{
    private protected override void Free(IntPtr ptr) => NativeMethods.StoreInfoFree(ptr);
}
