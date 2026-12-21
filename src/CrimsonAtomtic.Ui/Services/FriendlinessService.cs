using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;

namespace CrimsonAtomtic.Ui.Services;

/// <summary>Whose friendliness a raise touches.</summary>
public enum FriendlinessGroup
{
    /// <summary>Characters whose characterinfo name starts with <see cref="FriendlinessService.AnimalNamePrefix"/>.</summary>
    Animals,

    /// <summary>Every other character, the heroes left out.</summary>
    Npcs,
}

/// <summary>One friendliness value below the target, addressed by its place in the save.</summary>
internal readonly record struct FriendlinessEntry(int BlockIndex, PathStep[] Path, int ExpFieldIndex, uint CharacterKey);

/// <summary>
/// The friendliness values of one group: those below the target, how many
/// already reach it, and how many characters the game data could not name,
/// so they belong to neither group and are left alone.
/// </summary>
internal sealed record FriendlinessScan(IReadOnlyList<FriendlinessEntry> Below, int AtOrAbove, int Unnamed);

/// <summary>
/// Raises friendliness (the <c>_exp</c> of an <c>ExperienceLevelSaveData</c>,
/// 0 to 100 in the saves seen) to <see cref="Target"/> where it is lower.
/// The value lives in two places: each world NPC or animal the hero met has
/// its own in <c>FieldNPCSaveData._friendly</c>, and a named character also
/// has one in <c>FriendlySaveData._friendlyDataList</c>. Both are raised, so
/// neither copy is left behind. An absent <c>_exp</c> stays absent: the game
/// leaves it so on characters it does not track friendliness for (the
/// criminals, Ashton, Devan) and drops a list entry written for one, while
/// every NPC it tracks holds a value from the first meeting.
/// The value is read signed: a character the hero angered holds a negative one.
/// Synchronous; callers run it off the UI thread.
/// </summary>
internal sealed class FriendlinessService(
    ISaveLoader loader, string savePath, IReadOnlyList<BlockSummary> blocks, Func<uint, string?> internalName)
{
    /// <summary>The value a raise writes.</summary>
    internal const long Target = 95;

    /// <summary>
    /// The characterinfo name prefix of every animal: the strays that can
    /// become pets, the farm animals and the pets themselves.
    /// </summary>
    internal const string AnimalNamePrefix = "Animal_";

    public FriendlinessScan Scan(FriendlinessGroup group)
    {
        var below = new List<FriendlinessEntry>();
        int atOrAbove = 0, unnamed = 0;
        var heroes = new HashSet<uint>();
        var found = new List<(FriendlinessEntry Entry, long Value)>();
        foreach (var b in blocks)
        {
            var isNpc = string.Equals(b.ClassName, SaveSchemaNames.FieldNpcSaveData, StringComparison.Ordinal);
            if (!isNpc && !string.Equals(b.ClassName, SaveSchemaNames.FriendlySaveData, StringComparison.Ordinal))
            {
                continue;
            }
            BlockDetails block;
            try { block = loader.LoadBlockDetails(savePath, b.Index); }
            catch (CrimsonSaveException) { continue; }
            if (isNpc)
            {
                CollectHeroes(block, heroes);
                if (FromFieldNpc(b.Index, block) is { } one)
                {
                    found.Add(one);
                }
            }
            else
            {
                found.AddRange(FromFriendlyList(b.Index, block));
            }
        }
        foreach (var (entry, value) in found)
        {
            if (heroes.Contains(entry.CharacterKey))
            {
                continue;
            }
            if (internalName(entry.CharacterKey) is not { } name)
            {
                unnamed++;
                continue;
            }
            var isAnimal = name.StartsWith(AnimalNamePrefix, StringComparison.Ordinal);
            if (isAnimal != (group == FriendlinessGroup.Animals))
            {
                continue;
            }
            if (value < Target)
            {
                below.Add(entry);
            }
            else
            {
                atOrAbove++;
            }
        }
        return new FriendlinessScan(below, atOrAbove, unnamed);
    }

    /// <summary>
    /// Scan <paramref name="group"/> again and raise every value below the
    /// target in one batch, all or none. Returns how many were raised.
    /// </summary>
    public int Raise(FriendlinessGroup group)
    {
        var entries = Scan(group).Below;
        if (entries.Count == 0)
        {
            return 0;
        }
        var writes = new List<ScalarBatchOp>(entries.Count);
        foreach (var e in entries)
        {
            var holder = Descend(loader.LoadBlockDetails(savePath, e.BlockIndex), e.Path)
                ?? throw new InvalidOperationException($"Block {e.BlockIndex} no longer holds character {e.CharacterKey}.");
            writes.Add(new ScalarBatchOp(e.BlockIndex, e.Path, e.ExpFieldIndex,
                SaveFieldValues.EncodeLike(holder, e.ExpFieldIndex, (ulong)Target)));
        }
        loader.SetScalarFieldsBatch(writes);
        return entries.Count;
    }

    /// <summary>The heroes an NPC's marital list names; they are the player, not NPCs.</summary>
    private static void CollectHeroes(BlockDetails npc, HashSet<uint> heroes)
    {
        if (SaveFieldValues.Field(npc, SaveSchemaNames.NpcMaritalStateDataList) is not { Elements: { } list })
        {
            return;
        }
        foreach (var hero in list)
        {
            if (SaveFieldValues.Field(hero, SaveSchemaNames.PlayableCharacterKey) is { } f
                && SaveFieldValues.TryU64(f) is { } key)
            {
                heroes.Add((uint)key);
            }
        }
    }

    private static (FriendlinessEntry, long)? FromFieldNpc(int blockIndex, BlockDetails npc)
    {
        if (SaveFieldValues.Field(npc, SaveSchemaNames.CharacterKey) is not { } keyField
            || SaveFieldValues.TryU64(keyField) is not { } key
            || SaveFieldValues.Field(npc, SaveSchemaNames.Friendly) is not { Present: true, Child: { } level } friendly)
        {
            return null;
        }
        return Entry(blockIndex, [new PathStep((uint)friendly.FieldIndex, 0)], level, (uint)key);
    }

    private static IEnumerable<(FriendlinessEntry, long)> FromFriendlyList(int blockIndex, BlockDetails friendly)
    {
        if (SaveFieldValues.Field(friendly, SaveSchemaNames.FriendlyDataList) is not { Elements: { } list } listField)
        {
            yield break;
        }
        for (var i = 0; i < list.Count; i++)
        {
            if (SaveFieldValues.Field(list[i], SaveSchemaNames.CharacterKey) is { } keyField
                && SaveFieldValues.TryU64(keyField) is { } key
                && SaveFieldValues.Field(list[i], SaveSchemaNames.LevelData) is { Present: true, Child: { } level } levelField
                && Entry(blockIndex,
                    [new PathStep((uint)listField.FieldIndex, (uint)i), new PathStep((uint)levelField.FieldIndex, 0)],
                    level, (uint)key) is { } entry)
            {
                yield return entry;
            }
        }
    }

    private static (FriendlinessEntry, long)? Entry(int blockIndex, PathStep[] path, BlockDetails level, uint key)
    {
        if (!string.Equals(level.ClassName, SaveSchemaNames.ExperienceLevelSaveData, StringComparison.Ordinal)
            || SaveFieldValues.Field(level, SaveSchemaNames.Exp) is not { ScalarTag: not null } exp
            || SaveFieldValues.TryU64(exp) is not { } raw)
        {
            return null;
        }
        // The field is unsigned in the schema; an angered character holds a
        // negative value stored in two's complement.
        return (new FriendlinessEntry(blockIndex, path, exp.FieldIndex, key), unchecked((long)raw));
    }

    /// <summary>The block <paramref name="path"/> leads to from <paramref name="top"/>, or null.</summary>
    private static BlockDetails? Descend(BlockDetails top, PathStep[] path)
    {
        var block = top;
        foreach (var step in path)
        {
            if ((int)step.FieldIndex >= block.Fields.Count)
            {
                return null;
            }
            var f = block.Fields[(int)step.FieldIndex];
            block = f.Child ?? (f.Elements is { } els && step.ElementIndex < els.Count ? els[(int)step.ElementIndex] : null);
            if (block is null)
            {
                return null;
            }
        }
        return block;
    }
}
