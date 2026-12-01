using System.Runtime.InteropServices;

namespace CrimsonAtomtic.RustInterop;

/// <summary>iteminfo and stringinfo.</summary>
internal static partial class NativeMethods
{
    // ── ItemInfo bridge (iteminfo.pabgb) ────────────────────────────────────

    [LibraryImport(LibraryName, EntryPoint = "crimson_iteminfo_load_from_file",
                   StringMarshalling = StringMarshalling.Utf8)]
    public static partial int ItemInfoLoadFromFile(string path, out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_iteminfo_load_from_bytes")]
    public static unsafe partial int ItemInfoLoadFromBytes(byte* data, nuint dataLen, out IntPtr handle);

    // 2.06: item string keys live in the header. Older installs' headers are
    // rejected with BODY_PARSE — load those with the body-only entry point.
    [LibraryImport(LibraryName, EntryPoint = "crimson_iteminfo_load_from_bytes_with_header")]
    public static unsafe partial int ItemInfoLoadFromBytesWithHeader(
        byte* data, nuint dataLen, byte* header, nuint headerLen, out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_iteminfo_free")]
    public static partial void ItemInfoFree(IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_iteminfo_entry_count")]
    public static partial int ItemInfoEntryCount(CrimsonItemInfoHandle handle, out uint count);

    [LibraryImport(LibraryName, EntryPoint = "crimson_iteminfo_lookup_string_key")]
    public static unsafe partial int ItemInfoLookupStringKey(
        CrimsonItemInfoHandle handle,
        uint itemKey,
        byte* buf, nuint bufLen,
        out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_iteminfo_get_entry")]
    public static unsafe partial int ItemInfoGetEntry(
        CrimsonItemInfoHandle handle,
        uint idx,
        out uint outKey,
        byte* buf, nuint bufLen,
        out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_iteminfo_lookup_max_stack")]
    public static partial int ItemInfoLookupMaxStack(
        CrimsonItemInfoHandle handle,
        uint itemKey,
        out ulong outMaxStack);

    [LibraryImport(LibraryName, EntryPoint = "crimson_iteminfo_icon_count")]
    public static partial int ItemInfoIconCount(
        CrimsonItemInfoHandle handle,
        uint itemKey,
        out uint outCount);

    [LibraryImport(LibraryName, EntryPoint = "crimson_iteminfo_icon_at")]
    public static partial int ItemInfoIconAt(
        CrimsonItemInfoHandle handle,
        uint itemKey,
        uint idx,
        out uint outHash,
        out uint outGimmickStateCount);

    [LibraryImport(LibraryName, EntryPoint = "crimson_iteminfo_lookup_look_detail_mission_info")]
    public static partial int ItemInfoLookupLookDetailMissionInfo(
        CrimsonItemInfoHandle handle,
        uint itemKey,
        out uint outMissionKey);

    // Reverse of look_detail_mission_info: given a MissionKey, find the
    // ItemKey of the artifact whose pickup starts that challenge. 1:1
    // mapping verified by upstream (141 missions / 141 items in 1.07,
    // all named Challenge_SealedArtifact_*). Used by the catalog UI's
    // "Sealed Artifact required" badge — not strictly needed for the
    // bulk-complete-held flow (which goes artifact → mission via
    // ItemInfoLookupLookDetailMissionInfo) but bound here for symmetry.
    [LibraryImport(LibraryName, EntryPoint = "crimson_iteminfo_lookup_artifact_for_mission")]
    public static partial int ItemInfoLookupArtifactForMission(
        CrimsonItemInfoHandle handle,
        uint missionKey,
        out uint outItemKey);

    // ── ItemInfo socket caps + canonical gem set ────────────────────────────
    //
    // Gamedata-side answers for the Sockets editor v2: how many sockets
    // is this item allowed to have, and what's the canonical gem set
    // (used both as the gem-picker fallback source and the
    // gem-id-validation lookup). Save's `_validSocketCount` /
    // `_maxSocketCount` may legitimately diverge from these (CE-bumped
    // overflow); the editor surfaces the gamedata view but doesn't
    // enforce it — per user request, fills are allowed up to the slot
    // list's actual capacity regardless of gamedata.

    [LibraryImport(LibraryName, EntryPoint = "crimson_iteminfo_lookup_socket_caps")]
    public static partial int ItemInfoLookupSocketCaps(
        CrimsonItemInfoHandle handle,
        uint itemKey,
        out byte outUseSocket,
        out byte outValidCount);

    [LibraryImport(LibraryName, EntryPoint = "crimson_iteminfo_socket_allows_gem")]
    public static partial int ItemInfoSocketAllowsGem(
        CrimsonItemInfoHandle handle,
        uint itemKey,
        uint gemKey,
        out byte outAllowed);

    [LibraryImport(LibraryName, EntryPoint = "crimson_iteminfo_canonical_gem_count")]
    public static partial int ItemInfoCanonicalGemCount(
        CrimsonItemInfoHandle handle,
        out uint outCount);

    [LibraryImport(LibraryName, EntryPoint = "crimson_iteminfo_canonical_gem_at")]
    public static partial int ItemInfoCanonicalGemAt(
        CrimsonItemInfoHandle handle,
        uint idx,
        out uint outGemKey);

    // ── ItemInfo static-metadata surface (vendor 2b1307a) ──────────────────
    //
    // One-shot 80-byte snapshot of every static field the iteminfo bridge
    // tracks, plus the 27-bit flag bitmask exposed separately for callers
    // that only care about booleans. Both read from the same per-key
    // summary cache built once at handle load (no re-parse on lookup).
    //
    // The user-facing motivation: questions like "why isn't is_housing_only
    // visible when I look up an inventory item?" — that flag lives in
    // iteminfo.pabgb, not in save-side InventorySaveData. The detail pane
    // in FindItemsWindow drives off this summary.

    [LibraryImport(LibraryName, EntryPoint = "crimson_iteminfo_lookup_flags")]
    public static partial int ItemInfoLookupFlags(
        CrimsonItemInfoHandle handle,
        uint itemKey,
        out uint outFlags);

    [LibraryImport(LibraryName, EntryPoint = "crimson_iteminfo_lookup_summary")]
    public static partial int ItemInfoLookupSummary(
        CrimsonItemInfoHandle handle,
        uint itemKey,
        out ItemInfoSummary outSummary);

    // ── StringInfo bridge (stringinfo.pabgb) ────────────────────────────────

    [LibraryImport(LibraryName, EntryPoint = "crimson_string_info_load_from_file",
                   StringMarshalling = StringMarshalling.Utf8)]
    public static partial int StringInfoLoadFromFile(string path, out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_string_info_load_from_bytes")]
    public static unsafe partial int StringInfoLoadFromBytes(byte* data, nuint dataLen, out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_string_info_free")]
    public static partial void StringInfoFree(IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_string_info_entry_count")]
    public static partial int StringInfoEntryCount(CrimsonStringInfoHandle handle, out uint count);

    [LibraryImport(LibraryName, EntryPoint = "crimson_string_info_lookup_by_hash")]
    public static unsafe partial int StringInfoLookupByHash(
        CrimsonStringInfoHandle handle,
        uint hash,
        byte* buf, nuint bufLen,
        out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_string_info_get_entry")]
    public static unsafe partial int StringInfoGetEntry(
        CrimsonStringInfoHandle handle,
        uint idx,
        out uint outHash,
        byte* buf, nuint bufLen,
        out nuint required);
}
