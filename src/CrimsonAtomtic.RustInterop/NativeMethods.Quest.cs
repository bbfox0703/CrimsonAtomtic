using System.Runtime.InteropServices;

namespace CrimsonAtomtic.RustInterop;

/// <summary>Main- and side-quest rollups.</summary>
internal static partial class NativeMethods
{
    // ── Main quest chapter rollup (curated static table) ────────────────────
    //
    // No handle, no file load — pure static data backed by the curated
    // (chapter, arc, mission) rows in
    // vendor/crimson-rs/docs/ref-gamedata/main-quest-list.md. ~170 rows
    // across Prologue + 12 chapters + Epilogue.

    [LibraryImport(LibraryName, EntryPoint = "crimson_main_quest_table_entry_count")]
    public static partial int MainQuestTableEntryCount(out uint outCount);

    [LibraryImport(LibraryName, EntryPoint = "crimson_main_quest_table_get_entry")]
    public static unsafe partial int MainQuestTableGetEntry(
        uint idx,
        byte* chapterBuf, nuint chapterBufLen, out nuint chapterRequired,
        byte* arcBuf, nuint arcBufLen, out nuint arcRequired,
        byte* missionBuf, nuint missionBufLen, out nuint missionRequired);

    [LibraryImport(LibraryName, EntryPoint = "crimson_main_quest_chapter_for_arc",
                   StringMarshalling = StringMarshalling.Utf8)]
    public static unsafe partial int MainQuestChapterForArc(
        string arcTitle, byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_main_quest_chapter_for_mission",
                   StringMarshalling = StringMarshalling.Utf8)]
    public static unsafe partial int MainQuestChapterForMission(
        string missionTitle, byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_main_quest_arc_for_mission",
                   StringMarshalling = StringMarshalling.Utf8)]
    public static unsafe partial int MainQuestArcForMission(
        string missionTitle, byte* buf, nuint bufLen, out nuint required);

    // Key lookups (crimson-rs 2.02 reconciliation). Every curated row now
    // records the game row its title comes from, so the MissionKey /
    // QuestKey a save stores resolves without going through a display
    // string — it survives a retitle and is exact for the repeated titles.
    // The two key spaces overlap numerically, hence one entry point per
    // kind. Kind codes from *_get_entry_keys: 0 unresolved, 1 MissionKey,
    // 2 QuestKey (see QuestRollupKeyKind).

    [LibraryImport(LibraryName, EntryPoint = "crimson_main_quest_chapter_for_mission_key")]
    public static unsafe partial int MainQuestChapterForMissionKey(
        uint missionKey, byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_main_quest_arc_for_mission_key")]
    public static unsafe partial int MainQuestArcForMissionKey(
        uint missionKey, byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_main_quest_chapter_for_quest_key")]
    public static unsafe partial int MainQuestChapterForQuestKey(
        uint questKey, byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_main_quest_table_get_entry_keys")]
    public static partial int MainQuestTableGetEntryKeys(
        uint idx,
        out uint outArcKind, out uint outArcKey,
        out uint outEntryKind, out uint outEntryKey);

    // ── Side quest faction rollup (curated static table) ────────────────────
    //
    // Sibling of main_quest_chapter — flat (quest_title, faction_name)
    // rollup from vendor/crimson-rs/docs/ref-gamedata/side-quest-list.md.
    // 84 rows across 23 factions.

    [LibraryImport(LibraryName, EntryPoint = "crimson_side_quest_table_entry_count")]
    public static partial int SideQuestTableEntryCount(out uint outCount);

    [LibraryImport(LibraryName, EntryPoint = "crimson_side_quest_table_get_entry")]
    public static unsafe partial int SideQuestTableGetEntry(
        uint idx,
        byte* questBuf, nuint questBufLen, out nuint questRequired,
        byte* factionBuf, nuint factionBufLen, out nuint factionRequired);

    [LibraryImport(LibraryName, EntryPoint = "crimson_side_quest_faction_for_quest",
                   StringMarshalling = StringMarshalling.Utf8)]
    public static unsafe partial int SideQuestFactionForQuest(
        string questTitle, byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_side_quest_quest_count_for_faction",
                   StringMarshalling = StringMarshalling.Utf8)]
    public static partial int SideQuestQuestCountForFaction(
        string factionName, out uint outCount);

    [LibraryImport(LibraryName, EntryPoint = "crimson_side_quest_quest_at_for_faction",
                   StringMarshalling = StringMarshalling.Utf8)]
    public static unsafe partial int SideQuestQuestAtForFaction(
        string factionName, uint idx,
        byte* buf, nuint bufLen, out nuint required);

    // Key lookups — same contract as the main-quest ones above. Every
    // side-quest row resolves (kind 1 or 2); 64 of the 84 are missions.

    [LibraryImport(LibraryName, EntryPoint = "crimson_side_quest_faction_for_mission_key")]
    public static unsafe partial int SideQuestFactionForMissionKey(
        uint missionKey, byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_side_quest_faction_for_quest_key")]
    public static unsafe partial int SideQuestFactionForQuestKey(
        uint questKey, byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_side_quest_table_get_entry_key")]
    public static partial int SideQuestTableGetEntryKey(
        uint idx, out uint outKind, out uint outKey);
}
