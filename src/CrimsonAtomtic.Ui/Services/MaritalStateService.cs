using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;

namespace CrimsonAtomtic.Ui.Services;

/// <summary>
/// One hero's entry on an NPC that reads Divorced, addressed by its place in
/// the save.
/// </summary>
internal readonly record struct DivorcedEntry(
    int BlockIndex, int ListFieldIndex, int ElementIndex, uint NpcKey, uint HeroKey, bool IsParty);

/// <summary>The divorced entries of a save: those that may be reset, and how many may not.</summary>
internal sealed record DivorcedScan(IReadOnlyList<DivorcedEntry> Resettable, int Withheld);

/// <summary>
/// Puts an NPC a hero is divorced from back to no relationship, by making the
/// hero's <c>_maritalState</c> and <c>_isParty</c> absent: the shape the game
/// writes for a hero who never had one. It is the one marital change this tool makes;
/// the generic field editor writes any state as a raw edit.
/// Marrying is quick in the game, ending a marriage also has to resume the
/// quests the wedding suspended, and a witch's romance is a quest line, so a
/// witch is refused whatever her state. <paramref name="isMarriageable"/> is
/// the game data's flag, null when unknown, which refuses too. Synchronous;
/// callers run it off the UI thread.
/// </summary>
internal sealed class MaritalStateService(
    ISaveLoader loader, string savePath, IReadOnlyList<BlockSummary> blocks, Func<uint, bool?> isMarriageable)
{
    /// <summary><c>NpcMaritalStateType</c>, in the order the game registers the names. Single is written as absent.</summary>
    internal const byte Single = 0;
    internal const byte Dating = 1;
    internal const byte Married = 2;
    internal const byte Divorced = 3;

    /// <summary>Areciel, Elowen, Bari and Lyselia.</summary>
    internal static readonly IReadOnlySet<uint> Witches = new HashSet<uint> { 1002938, 1002939, 1002940, 1002941 };

    public DivorcedScan Scan()
    {
        var resettable = new List<DivorcedEntry>();
        var withheld = 0;
        foreach (var b in blocks)
        {
            if (!string.Equals(b.ClassName, SaveSchemaNames.FieldNpcSaveData, StringComparison.Ordinal))
            {
                continue;
            }
            BlockDetails npc;
            try { npc = loader.LoadBlockDetails(savePath, b.Index); }
            catch (CrimsonSaveException) { continue; }
            foreach (var entry in DivorcedOf(b.Index, npc))
            {
                if (MayReset(entry.NpcKey))
                {
                    resettable.Add(entry);
                }
                else
                {
                    withheld++;
                }
            }
        }
        return new DivorcedScan(resettable, withheld);
    }

    /// <summary>
    /// Reset <paramref name="entries"/> in one batch, all or none. Throws
    /// <see cref="InvalidOperationException"/> without writing when one of
    /// them is not a divorce that may be reset in the save as it stands.
    /// </summary>
    public void Reset(IReadOnlyList<DivorcedEntry> entries)
    {
        var ops = new List<ScalarPresentBatchOp>(entries.Count * 2);
        foreach (var entry in entries)
        {
            var npc = loader.LoadBlockDetails(savePath, entry.BlockIndex);
            if (!MayReset(entry.NpcKey) || !DivorcedOf(entry.BlockIndex, npc).Contains(entry))
            {
                throw new InvalidOperationException(UiText.Format("MaritalErrNotDivorced",
                    "Character {0} is not a divorced NPC that can be reset.", entry.NpcKey));
            }
            var element = npc.Fields[entry.ListFieldIndex].Elements![entry.ElementIndex];
            PathStep[] path = [new PathStep((uint)entry.ListFieldIndex, (uint)entry.ElementIndex)];
            foreach (var name in (string[])[SaveSchemaNames.MaritalState, SaveSchemaNames.IsParty])
            {
                if (SaveFieldValues.Field(element, name) is { Present: true } field)
                {
                    ops.Add(new ScalarPresentBatchOp(entry.BlockIndex, path, field.FieldIndex, MakePresent: false, []));
                }
            }
        }
        loader.SetScalarFieldsPresentBatch(ops);
    }

    private bool MayReset(uint npcKey) => !Witches.Contains(npcKey) && isMarriageable(npcKey) == true;

    private static IEnumerable<DivorcedEntry> DivorcedOf(int blockIndex, BlockDetails npc)
    {
        if (!string.Equals(npc.ClassName, SaveSchemaNames.FieldNpcSaveData, StringComparison.Ordinal)
            || SaveFieldValues.Field(npc, SaveSchemaNames.CharacterKey) is not { } keyField
            || SaveFieldValues.TryU64(keyField) is not { } npcKey
            || SaveFieldValues.Field(npc, SaveSchemaNames.NpcMaritalStateDataList) is not { Elements: { } heroes } list)
        {
            yield break;
        }
        for (var i = 0; i < heroes.Count; i++)
        {
            if (SaveFieldValues.Field(heroes[i], SaveSchemaNames.MaritalState) is { } state
                && SaveFieldValues.TryU64(state) == Divorced
                && SaveFieldValues.Field(heroes[i], SaveSchemaNames.PlayableCharacterKey) is { } heroField
                && SaveFieldValues.TryU64(heroField) is { } heroKey)
            {
                var party = SaveFieldValues.Field(heroes[i], SaveSchemaNames.IsParty);
                yield return new DivorcedEntry(blockIndex, list.FieldIndex, i, (uint)npcKey, (uint)heroKey,
                    party is not null && SaveFieldValues.TryFlag(party) == true);
            }
        }
    }
}
