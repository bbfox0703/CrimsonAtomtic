using System.Runtime.InteropServices;

namespace CrimsonAtomtic.RustInterop;

/// <summary>Key-resolver tables.</summary>
internal static partial class NativeMethods
{
    // ── MissionInfo bridge (missioninfo.pabgb) ──────────────────────────────
    //
    // Mission / Quest / Stage / Knowledge all share the same shape: load
    // (file/bytes) + free + entry_count + lookup_string_key (internal name
    // fallback) + lookup_display_name (PALOC-resolved title via the
    // hashlittle2 hash hop, takes a CrimsonPalocHandle + lo32 namespace
    // selector) + get_entry. lo32 namespace values vary by table —
    // documented in vendor/crimson-rs/docs/save-editor-keys-plan.md.

    [LibraryImport(LibraryName, EntryPoint = "crimson_missioninfo_load_from_file",
                   StringMarshalling = StringMarshalling.Utf8)]
    public static partial int MissionInfoLoadFromFile(string path, out IntPtr handle);

    // 2.06: row names live in the header; the body-only loader finds no rows.
    [LibraryImport(LibraryName, EntryPoint = "crimson_missioninfo_load_from_bytes_with_header")]
    public static unsafe partial int MissionInfoLoadFromBytesWithHeader(
        byte* data, nuint dataLen, byte* header, nuint headerLen, out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_missioninfo_free")]
    public static partial void MissionInfoFree(IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_missioninfo_entry_count")]
    public static partial int MissionInfoEntryCount(CrimsonMissionInfoHandle handle, out uint count);

    [LibraryImport(LibraryName, EntryPoint = "crimson_missioninfo_lookup_string_key")]
    public static unsafe partial int MissionInfoLookupStringKey(
        CrimsonMissionInfoHandle handle, uint missionKey,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_missioninfo_lookup_display_name")]
    public static unsafe partial int MissionInfoLookupDisplayName(
        CrimsonMissionInfoHandle handle,
        CrimsonPalocHandle palocHandle,
        uint missionKey, uint lo32Namespace,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_missioninfo_get_entry")]
    public static unsafe partial int MissionInfoGetEntry(
        CrimsonMissionInfoHandle handle, uint idx, out uint outKey,
        byte* buf, nuint bufLen, out nuint required);

    // ── QuestInfo bridge (questinfo.pabgb) ──────────────────────────────────

    [LibraryImport(LibraryName, EntryPoint = "crimson_questinfo_load_from_file",
                   StringMarshalling = StringMarshalling.Utf8)]
    public static partial int QuestInfoLoadFromFile(string path, out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_questinfo_load_from_bytes_with_pabgh")]
    public static unsafe partial int QuestInfoLoadFromBytesWithPabgh(
        byte* pabgb, nuint pabgbLen, byte* pabgh, nuint pabghLen, out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_questinfo_free")]
    public static partial void QuestInfoFree(IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_questinfo_entry_count")]
    public static partial int QuestInfoEntryCount(CrimsonQuestInfoHandle handle, out uint count);

    [LibraryImport(LibraryName, EntryPoint = "crimson_questinfo_lookup_string_key")]
    public static unsafe partial int QuestInfoLookupStringKey(
        CrimsonQuestInfoHandle handle, uint questKey,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_questinfo_lookup_display_name")]
    public static unsafe partial int QuestInfoLookupDisplayName(
        CrimsonQuestInfoHandle handle,
        CrimsonPalocHandle palocHandle,
        uint questKey, uint lo32Namespace,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_questinfo_get_entry")]
    public static unsafe partial int QuestInfoGetEntry(
        CrimsonQuestInfoHandle handle, uint idx, out uint outKey,
        byte* buf, nuint bufLen, out nuint required);

    // ── StageInfo bridge (stageinfo.pabgb) ──────────────────────────────────

    [LibraryImport(LibraryName, EntryPoint = "crimson_stageinfo_load_from_file",
                   StringMarshalling = StringMarshalling.Utf8)]
    public static partial int StageInfoLoadFromFile(string path, out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_stageinfo_load_from_bytes_with_pabgh")]
    public static unsafe partial int StageInfoLoadFromBytesWithPabgh(
        byte* pabgb, nuint pabgbLen, byte* pabgh, nuint pabghLen, out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_stageinfo_free")]
    public static partial void StageInfoFree(IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_stageinfo_entry_count")]
    public static partial int StageInfoEntryCount(CrimsonStageInfoHandle handle, out uint count);

    [LibraryImport(LibraryName, EntryPoint = "crimson_stageinfo_lookup_string_key")]
    public static unsafe partial int StageInfoLookupStringKey(
        CrimsonStageInfoHandle handle, uint stageKey,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_stageinfo_lookup_display_name")]
    public static unsafe partial int StageInfoLookupDisplayName(
        CrimsonStageInfoHandle handle,
        CrimsonPalocHandle palocHandle,
        uint stageKey, uint lo32Namespace,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_stageinfo_get_entry")]
    public static unsafe partial int StageInfoGetEntry(
        CrimsonStageInfoHandle handle, uint idx, out uint outKey,
        byte* buf, nuint bufLen, out nuint required);

    // ── KnowledgeInfo bridge (knowledgeinfo.pabgb) ──────────────────────────

    [LibraryImport(LibraryName, EntryPoint = "crimson_knowledgeinfo_load_from_file",
                   StringMarshalling = StringMarshalling.Utf8)]
    public static partial int KnowledgeInfoLoadFromFile(string path, out IntPtr handle);

    // 2.06: row names live in the header; the body-only loader finds no rows.
    [LibraryImport(LibraryName, EntryPoint = "crimson_knowledgeinfo_load_from_bytes_with_header")]
    public static unsafe partial int KnowledgeInfoLoadFromBytesWithHeader(
        byte* data, nuint dataLen, byte* header, nuint headerLen, out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_knowledgeinfo_free")]
    public static partial void KnowledgeInfoFree(IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_knowledgeinfo_entry_count")]
    public static partial int KnowledgeInfoEntryCount(CrimsonKnowledgeInfoHandle handle, out uint count);

    // Append the rows of a DLC copy of the table whose keys the handle lacks
    // (indices of existing rows don't move; shared keys keep the base row).
    [LibraryImport(LibraryName, EntryPoint = "crimson_knowledgeinfo_merge_dlc_from_bytes")]
    public static unsafe partial int KnowledgeInfoMergeDlcFromBytes(
        CrimsonKnowledgeInfoHandle handle, byte* body, nuint bodyLen, byte* header, nuint headerLen, out uint added);

    [LibraryImport(LibraryName, EntryPoint = "crimson_knowledgeinfo_lookup_string_key")]
    public static unsafe partial int KnowledgeInfoLookupStringKey(
        CrimsonKnowledgeInfoHandle handle, uint knowledgeKey,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_knowledgeinfo_lookup_display_name")]
    public static unsafe partial int KnowledgeInfoLookupDisplayName(
        CrimsonKnowledgeInfoHandle handle,
        CrimsonPalocHandle palocHandle,
        uint knowledgeKey, uint lo32Namespace,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_knowledgeinfo_get_entry")]
    public static unsafe partial int KnowledgeInfoGetEntry(
        CrimsonKnowledgeInfoHandle handle, uint idx, out uint outKey,
        byte* buf, nuint bufLen, out nuint required);

    // ── QuestGaugeInfo bridge (questgaugeinfo.pabgb) ────────────────────────
    //
    // Pattern A only — gauges aren't in PALOC, so there's no
    // lookup_display_name. The bridge returns the internal name as the
    // user-facing label.

    [LibraryImport(LibraryName, EntryPoint = "crimson_questgaugeinfo_load_from_file",
                   StringMarshalling = StringMarshalling.Utf8)]
    public static partial int QuestGaugeInfoLoadFromFile(string path, out IntPtr handle);

    // 2.06: row names live in the header; the body-only loader finds no rows.
    [LibraryImport(LibraryName, EntryPoint = "crimson_questgaugeinfo_load_from_bytes_with_header")]
    public static unsafe partial int QuestGaugeInfoLoadFromBytesWithHeader(
        byte* data, nuint dataLen, byte* header, nuint headerLen, out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_questgaugeinfo_free")]
    public static partial void QuestGaugeInfoFree(IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_questgaugeinfo_entry_count")]
    public static partial int QuestGaugeInfoEntryCount(CrimsonQuestGaugeInfoHandle handle, out uint count);

    [LibraryImport(LibraryName, EntryPoint = "crimson_questgaugeinfo_lookup_string_key")]
    public static unsafe partial int QuestGaugeInfoLookupStringKey(
        CrimsonQuestGaugeInfoHandle handle, uint gaugeKey,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_questgaugeinfo_get_entry")]
    public static unsafe partial int QuestGaugeInfoGetEntry(
        CrimsonQuestGaugeInfoHandle handle, uint idx, out uint outKey,
        byte* buf, nuint bufLen, out nuint required);

    // ── SkillInfo bridge (skill.pabgb + skill.pabgh — two files) ────────────
    //
    // Pattern A only. The internal-name fallback IS the user-facing label
    // (skills don't sit at a PALOC byte that resolves through the hash
    // hop, at least not yet). Loader takes both pabgh + pabgb halves; the
    // editor extracts them via two PAZ calls.

    [LibraryImport(LibraryName, EntryPoint = "crimson_skillinfo_load_from_file",
                   StringMarshalling = StringMarshalling.Utf8)]
    public static partial int SkillInfoLoadFromFile(string pabghPath, string pabgbPath, out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_skillinfo_load_from_bytes")]
    public static unsafe partial int SkillInfoLoadFromBytes(
        byte* pabghData, nuint pabghLen,
        byte* pabgbData, nuint pabgbLen,
        out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_skillinfo_free")]
    public static partial void SkillInfoFree(IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_skillinfo_entry_count")]
    public static partial int SkillInfoEntryCount(CrimsonSkillInfoHandle handle, out uint count);

    [LibraryImport(LibraryName, EntryPoint = "crimson_skillinfo_lookup_string_key")]
    public static unsafe partial int SkillInfoLookupStringKey(
        CrimsonSkillInfoHandle handle, uint skillKey,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_skillinfo_get_entry")]
    public static unsafe partial int SkillInfoGetEntry(
        CrimsonSkillInfoHandle handle, uint idx, out uint outKey,
        byte* buf, nuint bufLen, out nuint required);

    // ── StoreInfo bridge (storeinfo.pabgb + storeinfo.pabgh — two files) ────
    //
    // Resolves save-side StoreKey (u16-widened-u32) → row internal name
    // ("Store_Her_General", "Store_BlackMarket", …). 292 rows in 1.07.
    // Name-only — no PALOC chain (no LookupDisplayName entry point).
    // Same load/free/entry_count/lookup_string_key/get_entry shape as
    // QuestGaugeInfo / SubLevelInfo, but two-file like Skill because the
    // .pabgh index is required to find each row in the .pabgb body.

    [LibraryImport(LibraryName, EntryPoint = "crimson_store_info_load_from_file",
                   StringMarshalling = StringMarshalling.Utf8)]
    public static partial int StoreInfoLoadFromFile(
        string pabgbPath, string pabghPath, out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_store_info_load_from_bytes")]
    public static unsafe partial int StoreInfoLoadFromBytes(
        byte* pabgbData, nuint pabgbLen,
        byte* pabghData, nuint pabghLen,
        out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_store_info_free")]
    public static partial void StoreInfoFree(IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_store_info_entry_count")]
    public static partial int StoreInfoEntryCount(CrimsonStoreInfoHandle handle, out uint count);

    [LibraryImport(LibraryName, EntryPoint = "crimson_store_info_lookup_string_key")]
    public static unsafe partial int StoreInfoLookupStringKey(
        CrimsonStoreInfoHandle handle, uint storeKey,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_store_info_get_entry")]
    public static unsafe partial int StoreInfoGetEntry(
        CrimsonStoreInfoHandle handle, uint idx, out uint outKey,
        byte* buf, nuint bufLen, out nuint required);

    // ── Name-only bridges generated by impl_name_only_bridge! ────────────
    //
    // Each block exposes the same 5-call surface as StoreInfo above
    // (load_from_bytes / free / entry_count / lookup_string_key /
    // get_entry — load_from_file omitted, see hard-constraint note). All
    // u16/u32 keys are widened to u32 on the Rust side; pass the raw save
    // value through. None ship a PALOC chain — internal name is the
    // user-facing label.

    // ── HouseInfo bridge (houseinfo.pabgb + houseinfo.pabgh) ────────────────

    [LibraryImport(LibraryName, EntryPoint = "crimson_house_info_load_from_bytes")]
    public static unsafe partial int HouseInfoLoadFromBytes(
        byte* pabgbData, nuint pabgbLen,
        byte* pabghData, nuint pabghLen,
        out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_house_info_free")]
    public static partial void HouseInfoFree(IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_house_info_entry_count")]
    public static partial int HouseInfoEntryCount(CrimsonHouseInfoHandle handle, out uint count);

    [LibraryImport(LibraryName, EntryPoint = "crimson_house_info_lookup_string_key")]
    public static unsafe partial int HouseInfoLookupStringKey(
        CrimsonHouseInfoHandle handle, uint houseKey,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_house_info_get_entry")]
    public static unsafe partial int HouseInfoGetEntry(
        CrimsonHouseInfoHandle handle, uint idx, out uint outKey,
        byte* buf, nuint bufLen, out nuint required);

    // ── FactionNodeInfo bridge (factionnode.pabgb + factionnode.pabgh) ──────

    [LibraryImport(LibraryName, EntryPoint = "crimson_factionnode_load_from_bytes")]
    public static unsafe partial int FactionNodeInfoLoadFromBytes(
        byte* pabgbData, nuint pabgbLen,
        byte* pabghData, nuint pabghLen,
        out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_factionnode_free")]
    public static partial void FactionNodeInfoFree(IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_factionnode_entry_count")]
    public static partial int FactionNodeInfoEntryCount(CrimsonFactionNodeInfoHandle handle, out uint count);

    // Append the rows of a DLC copy of the table whose keys the handle lacks
    // (indices of existing rows don't move; shared keys keep the base row).
    [LibraryImport(LibraryName, EntryPoint = "crimson_factionnode_merge_dlc_from_bytes")]
    public static unsafe partial int FactionNodeInfoMergeDlcFromBytes(
        CrimsonFactionNodeInfoHandle handle, byte* body, nuint bodyLen, byte* header, nuint headerLen, out uint added);

    [LibraryImport(LibraryName, EntryPoint = "crimson_factionnode_lookup_string_key")]
    public static unsafe partial int FactionNodeInfoLookupStringKey(
        CrimsonFactionNodeInfoHandle handle, uint factionNodeKey,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_factionnode_get_entry")]
    public static unsafe partial int FactionNodeInfoGetEntry(
        CrimsonFactionNodeInfoHandle handle, uint idx, out uint outKey,
        byte* buf, nuint bufLen, out nuint required);

    // The node's place name: the title of the knowledge row it names
    // (PALOC (hashlittle2(name) << 32) | 0x490), in the language of palocHandle.
    [LibraryImport(LibraryName, EntryPoint = "crimson_factionnode_lookup_display_name")]
    public static unsafe partial int FactionNodeInfoLookupDisplayName(
        CrimsonFactionNodeInfoHandle handle, CrimsonKnowledgeInfoHandle knowledgeHandle,
        CrimsonPalocHandle palocHandle, uint factionNodeKey,
        byte* buf, nuint bufLen, out nuint required);

    // ── RoyalSupplyInfo bridge (royalsupply.pabgb + royalsupply.pabgh) ──────

    [LibraryImport(LibraryName, EntryPoint = "crimson_royal_supply_info_load_from_bytes")]
    public static unsafe partial int RoyalSupplyInfoLoadFromBytes(
        byte* pabgbData, nuint pabgbLen,
        byte* pabghData, nuint pabghLen,
        out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_royal_supply_info_free")]
    public static partial void RoyalSupplyInfoFree(IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_royal_supply_info_entry_count")]
    public static partial int RoyalSupplyInfoEntryCount(CrimsonRoyalSupplyInfoHandle handle, out uint count);

    [LibraryImport(LibraryName, EntryPoint = "crimson_royal_supply_info_lookup_string_key")]
    public static unsafe partial int RoyalSupplyInfoLookupStringKey(
        CrimsonRoyalSupplyInfoHandle handle, uint royalSupplyKey,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_royal_supply_info_get_entry")]
    public static unsafe partial int RoyalSupplyInfoGetEntry(
        CrimsonRoyalSupplyInfoHandle handle, uint idx, out uint outKey,
        byte* buf, nuint bufLen, out nuint required);

    // ── CraftToolInfo bridge (crafttoolinfo.pabgb + crafttoolinfo.pabgh) ────

    [LibraryImport(LibraryName, EntryPoint = "crimson_craft_tool_info_load_from_bytes")]
    public static unsafe partial int CraftToolInfoLoadFromBytes(
        byte* pabgbData, nuint pabgbLen,
        byte* pabghData, nuint pabghLen,
        out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_craft_tool_info_free")]
    public static partial void CraftToolInfoFree(IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_craft_tool_info_entry_count")]
    public static partial int CraftToolInfoEntryCount(CrimsonCraftToolInfoHandle handle, out uint count);

    [LibraryImport(LibraryName, EntryPoint = "crimson_craft_tool_info_lookup_string_key")]
    public static unsafe partial int CraftToolInfoLookupStringKey(
        CrimsonCraftToolInfoHandle handle, uint craftToolKey,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_craft_tool_info_get_entry")]
    public static unsafe partial int CraftToolInfoGetEntry(
        CrimsonCraftToolInfoHandle handle, uint idx, out uint outKey,
        byte* buf, nuint bufLen, out nuint required);

    // ── CraftToolGroupInfo bridge (crafttoolgroupinfo.pabgb + .pabgh) ───────

    [LibraryImport(LibraryName, EntryPoint = "crimson_craft_tool_group_info_load_from_bytes")]
    public static unsafe partial int CraftToolGroupInfoLoadFromBytes(
        byte* pabgbData, nuint pabgbLen,
        byte* pabghData, nuint pabghLen,
        out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_craft_tool_group_info_free")]
    public static partial void CraftToolGroupInfoFree(IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_craft_tool_group_info_entry_count")]
    public static partial int CraftToolGroupInfoEntryCount(CrimsonCraftToolGroupInfoHandle handle, out uint count);

    [LibraryImport(LibraryName, EntryPoint = "crimson_craft_tool_group_info_lookup_string_key")]
    public static unsafe partial int CraftToolGroupInfoLookupStringKey(
        CrimsonCraftToolGroupInfoHandle handle, uint craftToolGroupKey,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_craft_tool_group_info_get_entry")]
    public static unsafe partial int CraftToolGroupInfoGetEntry(
        CrimsonCraftToolGroupInfoHandle handle, uint idx, out uint outKey,
        byte* buf, nuint bufLen, out nuint required);

    // ── TriggerRegionInfo bridge (triggerregioninfo.pabgb + .pabgh) ─────────

    [LibraryImport(LibraryName, EntryPoint = "crimson_trigger_region_info_load_from_bytes")]
    public static unsafe partial int TriggerRegionInfoLoadFromBytes(
        byte* pabgbData, nuint pabgbLen,
        byte* pabghData, nuint pabghLen,
        out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_trigger_region_info_free")]
    public static partial void TriggerRegionInfoFree(IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_trigger_region_info_entry_count")]
    public static partial int TriggerRegionInfoEntryCount(CrimsonTriggerRegionInfoHandle handle, out uint count);

    [LibraryImport(LibraryName, EntryPoint = "crimson_trigger_region_info_lookup_string_key")]
    public static unsafe partial int TriggerRegionInfoLookupStringKey(
        CrimsonTriggerRegionInfoHandle handle, uint triggerRegionKey,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_trigger_region_info_get_entry")]
    public static unsafe partial int TriggerRegionInfoGetEntry(
        CrimsonTriggerRegionInfoHandle handle, uint idx, out uint outKey,
        byte* buf, nuint bufLen, out nuint required);

    // ── GamePlayVariableInfo bridge (gameplayvariableinfo.pabgb + .pabgh) ───

    [LibraryImport(LibraryName, EntryPoint = "crimson_gameplay_variable_info_load_from_bytes")]
    public static unsafe partial int GamePlayVariableInfoLoadFromBytes(
        byte* pabgbData, nuint pabgbLen,
        byte* pabghData, nuint pabghLen,
        out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_gameplay_variable_info_free")]
    public static partial void GamePlayVariableInfoFree(IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_gameplay_variable_info_entry_count")]
    public static partial int GamePlayVariableInfoEntryCount(CrimsonGamePlayVariableInfoHandle handle, out uint count);

    [LibraryImport(LibraryName, EntryPoint = "crimson_gameplay_variable_info_lookup_string_key")]
    public static unsafe partial int GamePlayVariableInfoLookupStringKey(
        CrimsonGamePlayVariableInfoHandle handle, uint gamePlayVariableKey,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_gameplay_variable_info_get_entry")]
    public static unsafe partial int GamePlayVariableInfoGetEntry(
        CrimsonGamePlayVariableInfoHandle handle, uint idx, out uint outKey,
        byte* buf, nuint bufLen, out nuint required);

    // ── GlobalGameEventInfo bridge (globalgameevent.pabgb + .pabgh) ─────────

    [LibraryImport(LibraryName, EntryPoint = "crimson_global_game_event_info_load_from_bytes")]
    public static unsafe partial int GlobalGameEventInfoLoadFromBytes(
        byte* pabgbData, nuint pabgbLen,
        byte* pabghData, nuint pabghLen,
        out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_global_game_event_info_free")]
    public static partial void GlobalGameEventInfoFree(IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_global_game_event_info_entry_count")]
    public static partial int GlobalGameEventInfoEntryCount(CrimsonGlobalGameEventInfoHandle handle, out uint count);

    [LibraryImport(LibraryName, EntryPoint = "crimson_global_game_event_info_lookup_string_key")]
    public static unsafe partial int GlobalGameEventInfoLookupStringKey(
        CrimsonGlobalGameEventInfoHandle handle, uint globalGameEventInfoKey,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_global_game_event_info_lookup_group_key")]
    public static partial int GlobalGameEventInfoLookupGroupKey(
        CrimsonGlobalGameEventInfoHandle handle, uint globalGameEventInfoKey,
        out uint outGroupKey);

    [LibraryImport(LibraryName, EntryPoint = "crimson_global_game_event_info_lookup_paloc_key")]
    public static partial int GlobalGameEventInfoLookupPalocKey(
        CrimsonGlobalGameEventInfoHandle handle, uint globalGameEventInfoKey,
        out ulong outPalocKey);

    [LibraryImport(LibraryName, EntryPoint = "crimson_global_game_event_info_get_entry")]
    public static unsafe partial int GlobalGameEventInfoGetEntry(
        CrimsonGlobalGameEventInfoHandle handle, uint idx, out uint outKey,
        byte* buf, nuint bufLen, out nuint required);

    // ── GlobalGameEventGroupInfo bridge (globalgameeventgroup.pabgb + .pabgh) ──

    [LibraryImport(LibraryName, EntryPoint = "crimson_global_game_event_group_info_load_from_bytes")]
    public static unsafe partial int GlobalGameEventGroupInfoLoadFromBytes(
        byte* pabgbData, nuint pabgbLen,
        byte* pabghData, nuint pabghLen,
        out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_global_game_event_group_info_free")]
    public static partial void GlobalGameEventGroupInfoFree(IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_global_game_event_group_info_entry_count")]
    public static partial int GlobalGameEventGroupInfoEntryCount(CrimsonGlobalGameEventGroupInfoHandle handle, out uint count);

    [LibraryImport(LibraryName, EntryPoint = "crimson_global_game_event_group_info_lookup_string_key")]
    public static unsafe partial int GlobalGameEventGroupInfoLookupStringKey(
        CrimsonGlobalGameEventGroupInfoHandle handle, uint globalGameEventGroupKey,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_global_game_event_group_info_get_entry")]
    public static unsafe partial int GlobalGameEventGroupInfoGetEntry(
        CrimsonGlobalGameEventGroupInfoHandle handle, uint idx, out uint outKey,
        byte* buf, nuint bufLen, out nuint required);

    // ── GameAdviceInfo bridge (gameadviceinfo.pabgb + .pabgh) ───────────────

    [LibraryImport(LibraryName, EntryPoint = "crimson_game_advice_info_load_from_bytes")]
    public static unsafe partial int GameAdviceInfoLoadFromBytes(
        byte* pabgbData, nuint pabgbLen,
        byte* pabghData, nuint pabghLen,
        out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_game_advice_info_free")]
    public static partial void GameAdviceInfoFree(IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_game_advice_info_entry_count")]
    public static partial int GameAdviceInfoEntryCount(CrimsonGameAdviceInfoHandle handle, out uint count);

    [LibraryImport(LibraryName, EntryPoint = "crimson_game_advice_info_lookup_string_key")]
    public static unsafe partial int GameAdviceInfoLookupStringKey(
        CrimsonGameAdviceInfoHandle handle, uint gameAdviceInfoKey,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_game_advice_info_get_entry")]
    public static unsafe partial int GameAdviceInfoGetEntry(
        CrimsonGameAdviceInfoHandle handle, uint idx, out uint outKey,
        byte* buf, nuint bufLen, out nuint required);

    // ── GameAdviceGroupInfo bridge (gameadvicegroupinfo.pabgb + .pabgh) ─────

    [LibraryImport(LibraryName, EntryPoint = "crimson_game_advice_group_info_load_from_bytes")]
    public static unsafe partial int GameAdviceGroupInfoLoadFromBytes(
        byte* pabgbData, nuint pabgbLen,
        byte* pabghData, nuint pabghLen,
        out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_game_advice_group_info_free")]
    public static partial void GameAdviceGroupInfoFree(IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_game_advice_group_info_entry_count")]
    public static partial int GameAdviceGroupInfoEntryCount(CrimsonGameAdviceGroupInfoHandle handle, out uint count);

    [LibraryImport(LibraryName, EntryPoint = "crimson_game_advice_group_info_lookup_string_key")]
    public static unsafe partial int GameAdviceGroupInfoLookupStringKey(
        CrimsonGameAdviceGroupInfoHandle handle, uint gameAdviceGroupKey,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_game_advice_group_info_get_entry")]
    public static unsafe partial int GameAdviceGroupInfoGetEntry(
        CrimsonGameAdviceGroupInfoHandle handle, uint idx, out uint outKey,
        byte* buf, nuint bufLen, out nuint required);

    // ── ReserveSlotInfo bridge (reserveslot.pabgb + reserveslot.pabgh) ──────

    [LibraryImport(LibraryName, EntryPoint = "crimson_reserve_slot_info_load_from_bytes")]
    public static unsafe partial int ReserveSlotInfoLoadFromBytes(
        byte* pabgbData, nuint pabgbLen,
        byte* pabghData, nuint pabghLen,
        out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_reserve_slot_info_free")]
    public static partial void ReserveSlotInfoFree(IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_reserve_slot_info_entry_count")]
    public static partial int ReserveSlotInfoEntryCount(CrimsonReserveSlotInfoHandle handle, out uint count);

    [LibraryImport(LibraryName, EntryPoint = "crimson_reserve_slot_info_lookup_string_key")]
    public static unsafe partial int ReserveSlotInfoLookupStringKey(
        CrimsonReserveSlotInfoHandle handle, uint reserveSlotKey,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_reserve_slot_info_get_entry")]
    public static unsafe partial int ReserveSlotInfoGetEntry(
        CrimsonReserveSlotInfoHandle handle, uint idx, out uint outKey,
        byte* buf, nuint bufLen, out nuint required);

    // ── RegionInfo bridge (regioninfo.pabgb + regioninfo.pabgh) ─────────────

    [LibraryImport(LibraryName, EntryPoint = "crimson_region_info_load_from_bytes")]
    public static unsafe partial int RegionInfoLoadFromBytes(
        byte* pabgbData, nuint pabgbLen,
        byte* pabghData, nuint pabghLen,
        out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_region_info_free")]
    public static partial void RegionInfoFree(IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_region_info_entry_count")]
    public static partial int RegionInfoEntryCount(CrimsonRegionInfoHandle handle, out uint count);

    [LibraryImport(LibraryName, EntryPoint = "crimson_region_info_lookup_string_key")]
    public static unsafe partial int RegionInfoLookupStringKey(
        CrimsonRegionInfoHandle handle, uint regionKey,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_region_info_get_entry")]
    public static unsafe partial int RegionInfoGetEntry(
        CrimsonRegionInfoHandle handle, uint idx, out uint outKey,
        byte* buf, nuint bufLen, out nuint required);

    // ── FactionInfo bridge (faction.pabgb + faction.pabgh) ──────────────────

    [LibraryImport(LibraryName, EntryPoint = "crimson_faction_info_load_from_bytes")]
    public static unsafe partial int FactionInfoLoadFromBytes(
        byte* pabgbData, nuint pabgbLen,
        byte* pabghData, nuint pabghLen,
        out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_faction_info_free")]
    public static partial void FactionInfoFree(IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_faction_info_entry_count")]
    public static partial int FactionInfoEntryCount(CrimsonFactionInfoHandle handle, out uint count);

    // Append the rows of a DLC copy of the table whose keys the handle lacks
    // (indices of existing rows don't move; shared keys keep the base row).
    [LibraryImport(LibraryName, EntryPoint = "crimson_faction_info_merge_dlc_from_bytes")]
    public static unsafe partial int FactionInfoMergeDlcFromBytes(
        CrimsonFactionInfoHandle handle, byte* body, nuint bodyLen, byte* header, nuint headerLen, out uint added);

    [LibraryImport(LibraryName, EntryPoint = "crimson_faction_info_lookup_string_key")]
    public static unsafe partial int FactionInfoLookupStringKey(
        CrimsonFactionInfoHandle handle, uint factionKey,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_faction_info_get_entry")]
    public static unsafe partial int FactionInfoGetEntry(
        CrimsonFactionInfoHandle handle, uint idx, out uint outKey,
        byte* buf, nuint bufLen, out nuint required);

    // Localized name of the faction's factiongroup (PALOC (group << 32) | 0x214).
    [LibraryImport(LibraryName, EntryPoint = "crimson_faction_info_lookup_display_name")]
    public static unsafe partial int FactionInfoLookupDisplayName(
        CrimsonFactionInfoHandle handle, CrimsonPalocHandle palocHandle, uint factionKey,
        byte* buf, nuint bufLen, out nuint required);

    // FactionKey of a character (0 = none); NOT_FOUND when the character is unknown.
    [LibraryImport(LibraryName, EntryPoint = "crimson_characterinfo_lookup_faction_key")]
    public static partial int CharacterInfoLookupFactionKey(
        CrimsonCharacterInfoHandle handle, uint characterKey, out uint factionKey);

    // The row's _isMarriageable flag (1 or 0); NOT_FOUND when the character is unknown.
    [LibraryImport(LibraryName, EntryPoint = "crimson_characterinfo_lookup_marriageable")]
    public static partial int CharacterInfoLookupMarriageable(
        CrimsonCharacterInfoHandle handle, uint characterKey, out byte marriageable);

    // Number of characterinfo rows whose FactionKey equals factionKey (always OK).
    [LibraryImport(LibraryName, EntryPoint = "crimson_characterinfo_faction_member_count")]
    public static partial int CharacterInfoFactionMemberCount(
        CrimsonCharacterInfoHandle handle, uint factionKey, out uint count);

    // ── FactionRelationGroupInfo bridge (factionrelationgroup.pabgb + .pabgh) ─

    [LibraryImport(LibraryName, EntryPoint = "crimson_factionrelationgroup_load_from_bytes")]
    public static unsafe partial int FactionRelationGroupLoadFromBytes(
        byte* pabgbData, nuint pabgbLen,
        byte* pabghData, nuint pabghLen,
        out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_factionrelationgroup_free")]
    public static partial void FactionRelationGroupFree(IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_factionrelationgroup_entry_count")]
    public static partial int FactionRelationGroupEntryCount(CrimsonFactionRelationGroupHandle handle, out uint count);

    // FactionRelationType between two distinct relation groups (1 War / 3 BloodAlly);
    // NOT_FOUND for an unknown group or a group with itself.
    [LibraryImport(LibraryName, EntryPoint = "crimson_factionrelationgroup_lookup_relation")]
    public static partial int FactionRelationGroupLookupRelation(
        CrimsonFactionRelationGroupHandle handle, uint groupA, uint groupB, out uint relationType);

    [LibraryImport(LibraryName, EntryPoint = "crimson_factionrelationgroup_lookup_string_key")]
    public static unsafe partial int FactionRelationGroupLookupStringKey(
        CrimsonFactionRelationGroupHandle handle, uint relationGroupKey,
        byte* buf, nuint bufLen, out nuint required);

    // ── ItemGroupInfo bridge (itemgroupinfo.pabgb + itemgroupinfo.pabgh) ────

    [LibraryImport(LibraryName, EntryPoint = "crimson_item_group_info_load_from_bytes")]
    public static unsafe partial int ItemGroupInfoLoadFromBytes(
        byte* pabgbData, nuint pabgbLen,
        byte* pabghData, nuint pabghLen,
        out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_item_group_info_free")]
    public static partial void ItemGroupInfoFree(IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_item_group_info_entry_count")]
    public static partial int ItemGroupInfoEntryCount(CrimsonItemGroupInfoHandle handle, out uint count);

    [LibraryImport(LibraryName, EntryPoint = "crimson_item_group_info_lookup_string_key")]
    public static unsafe partial int ItemGroupInfoLookupStringKey(
        CrimsonItemGroupInfoHandle handle, uint itemGroupKey,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_item_group_info_get_entry")]
    public static unsafe partial int ItemGroupInfoGetEntry(
        CrimsonItemGroupInfoHandle handle, uint idx, out uint outKey,
        byte* buf, nuint bufLen, out nuint required);

    // ── GimmickInfo bridge (gimmickinfo.pabgb) ──────────────────────────────
    //
    // Mirrors mission/quest/stage/knowledge: load + free + entry_count +
    // lookup_string_key + lookup_display_name (hash hop at lo32=0x200) +
    // get_entry. Co-resident with the existing PALOC-byte-0x00 path for
    // GimmickInfoKey / LevelGimmickSceneObjectInfoKey — the editor prefers
    // the bridge (canonical hash hop) and falls back to PALOC 0x00 when
    // the bridge doesn't cover the value.

    [LibraryImport(LibraryName, EntryPoint = "crimson_gimmickinfo_load_from_file",
                   StringMarshalling = StringMarshalling.Utf8)]
    public static partial int GimmickInfoLoadFromFile(string path, out IntPtr handle);

    // 2.06: row names live in the header; the body-only loader finds no rows.
    [LibraryImport(LibraryName, EntryPoint = "crimson_gimmickinfo_load_from_bytes_with_header")]
    public static unsafe partial int GimmickInfoLoadFromBytesWithHeader(
        byte* data, nuint dataLen, byte* header, nuint headerLen, out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_gimmickinfo_free")]
    public static partial void GimmickInfoFree(IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_gimmickinfo_entry_count")]
    public static partial int GimmickInfoEntryCount(CrimsonGimmickInfoHandle handle, out uint count);

    [LibraryImport(LibraryName, EntryPoint = "crimson_gimmickinfo_lookup_string_key")]
    public static unsafe partial int GimmickInfoLookupStringKey(
        CrimsonGimmickInfoHandle handle, uint gimmickKey,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_gimmickinfo_lookup_display_name")]
    public static unsafe partial int GimmickInfoLookupDisplayName(
        CrimsonGimmickInfoHandle handle,
        CrimsonPalocHandle palocHandle,
        uint gimmickKey, uint lo32Namespace,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_gimmickinfo_get_entry")]
    public static unsafe partial int GimmickInfoGetEntry(
        CrimsonGimmickInfoHandle handle, uint idx, out uint outKey,
        byte* buf, nuint bufLen, out nuint required);

    // ── CharacterInfo bridge (characterinfo.pabgb) ──────────────────────────
    //
    // Resolves save-side CharacterKey (u32) via three layers: internal
    // name from the characterinfo entry, PALOC display name at
    // `((charkey & 0x00FF_FFFF) << 32) | lo32` (default lo32 = 0x30 —
    // 24-bit row key with cat-byte hi-byte STRIPPED, no Jenkins hash
    // hop unlike Mission / Quest / Stage / Knowledge), and a high-level
    // resolve_portrait matcher that chains the display name against
    // the NPC portrait DDS list emitted by
    // crimson_paz_list_npc_portraits. The bridge supersedes the
    // generic PALOC byte-0x30 path for CharacterKey because it does
    // the cat-byte strip we don't, and falls back to the internal
    // name when PALOC misses.

    [LibraryImport(LibraryName, EntryPoint = "crimson_characterinfo_load_from_file",
                   StringMarshalling = StringMarshalling.Utf8)]
    public static partial int CharacterInfoLoadFromFile(string path, out IntPtr handle);

    // 2.06: row names live in the header; the body-only loader finds no rows.
    [LibraryImport(LibraryName, EntryPoint = "crimson_characterinfo_load_from_bytes_with_header")]
    public static unsafe partial int CharacterInfoLoadFromBytesWithHeader(
        byte* data, nuint dataLen, byte* header, nuint headerLen, out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_characterinfo_free")]
    public static partial void CharacterInfoFree(IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_characterinfo_entry_count")]
    public static partial int CharacterInfoEntryCount(CrimsonCharacterInfoHandle handle, out uint count);

    // Append the rows of a DLC copy of the table whose keys the handle lacks
    // (indices of existing rows don't move; shared keys keep the base row).
    [LibraryImport(LibraryName, EntryPoint = "crimson_characterinfo_merge_dlc_from_bytes")]
    public static unsafe partial int CharacterInfoMergeDlcFromBytes(
        CrimsonCharacterInfoHandle handle, byte* body, nuint bodyLen, byte* header, nuint headerLen, out uint added);

    [LibraryImport(LibraryName, EntryPoint = "crimson_characterinfo_lookup_string_key")]
    public static unsafe partial int CharacterInfoLookupStringKey(
        CrimsonCharacterInfoHandle handle, uint characterKey,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_characterinfo_lookup_display_name")]
    public static unsafe partial int CharacterInfoLookupDisplayName(
        CrimsonCharacterInfoHandle handle,
        CrimsonPalocHandle palocHandle,
        uint characterKey, uint lo32Namespace,
        byte* buf, nuint bufLen, out nuint required);

    // Two-call enumerate over the loaded characterinfo entries by
    // insertion index. The lo24 row key + internal name pair drives
    // the Browse Characters dialog.
    [LibraryImport(LibraryName, EntryPoint = "crimson_characterinfo_get_entry")]
    public static unsafe partial int CharacterInfoGetEntry(
        CrimsonCharacterInfoHandle handle, uint idx, out uint outKey,
        byte* buf, nuint bufLen, out nuint required);

    // High-level CharacterKey → portrait DDS path matcher. Chains the
    // display name + internal name against the portrait list returned
    // by PazListNpcPortraits, scores each candidate (0–100), and
    // returns the best match. out_score is informational; callers can
    // apply their own threshold (~30 = noise floor, ~50 = suggestive,
    // higher = exact normalised match).
    [LibraryImport(LibraryName, EntryPoint = "crimson_characterinfo_resolve_portrait")]
    public static unsafe partial int CharacterInfoResolvePortrait(
        CrimsonCharacterInfoHandle handle,
        CrimsonPalocHandle palocHandle,
        uint characterKey,
        byte* portraitListBuf, nuint portraitListLen,
        byte* outBuf, nuint outBufLen,
        out nuint outRequired,
        out int outScore);

    // ── SubLevelInfo bridge (sublevelinfo.pabgb) ────────────────────────────
    //
    // Pattern A only — no lookup_display_name exposed yet. SubLevelKey
    // wasn't in any catalog before this bridge; internal-name resolution
    // alone closes the 7-distinct-key handoff worklist for slot0.

    [LibraryImport(LibraryName, EntryPoint = "crimson_sublevelinfo_load_from_file",
                   StringMarshalling = StringMarshalling.Utf8)]
    public static partial int SubLevelInfoLoadFromFile(string path, out IntPtr handle);

    // 2.06: row names live in the header; the body-only loader finds no rows.
    [LibraryImport(LibraryName, EntryPoint = "crimson_sublevelinfo_load_from_bytes_with_header")]
    public static unsafe partial int SubLevelInfoLoadFromBytesWithHeader(
        byte* data, nuint dataLen, byte* header, nuint headerLen, out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_sublevelinfo_free")]
    public static partial void SubLevelInfoFree(IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_sublevelinfo_entry_count")]
    public static partial int SubLevelInfoEntryCount(CrimsonSubLevelInfoHandle handle, out uint count);

    [LibraryImport(LibraryName, EntryPoint = "crimson_sublevelinfo_lookup_string_key")]
    public static unsafe partial int SubLevelInfoLookupStringKey(
        CrimsonSubLevelInfoHandle handle, uint subLevelKey,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_sublevelinfo_get_entry")]
    public static unsafe partial int SubLevelInfoGetEntry(
        CrimsonSubLevelInfoHandle handle, uint idx, out uint outKey,
        byte* buf, nuint bufLen, out nuint required);
}
