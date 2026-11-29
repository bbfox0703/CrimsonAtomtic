using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;

namespace CrimsonAtomtic.Ui.Services;

/// <summary>
/// The dragon mount's element in the mercenary list: inserting the captured
/// one and filling its HP. Synchronous; callers run it off the UI thread.
/// </summary>
internal sealed class DragonService(ISaveLoader loader, string savePath, IReadOnlyList<BlockSummary> blocks)
{
    internal readonly record struct MercenaryList(
        int BlockIndex, int ListFieldIndex, IReadOnlyList<BlockDetails> Elements)
    {
        /// <summary>The dragon's position in the list, or -1.</summary>
        public int DragonIndex { get; } = FindDragon(Elements);

        private static int FindDragon(IReadOnlyList<BlockDetails> elements)
        {
            for (var i = 0; i < elements.Count; i++)
            {
                if (SaveFieldValues.Field(elements[i], SaveSchemaNames.CharacterKey) is { } key
                    && SaveFieldValues.TryU64(key) == MountCatalog.DragonCharacterKey)
                {
                    return i;
                }
            }
            return -1;
        }
    }

    /// <summary><c>MercenaryClanSaveData._mercenaryDataList</c>, or null when the save has none or it cannot be read.</summary>
    public MercenaryList? Load()
    {
        var block = blocks.FirstOrDefault(
            b => string.Equals(b.ClassName, SaveSchemaNames.MercenaryClanSaveData, StringComparison.Ordinal));
        if (block is null)
        {
            return null;
        }
        try
        {
            var list = SaveFieldValues.Field(
                loader.LoadBlockDetails(savePath, block.Index), SaveSchemaNames.MercenaryDataList);
            return list?.Elements is { } elements
                ? new MercenaryList(block.Index, list.FieldIndex, elements)
                : null;
        }
        catch (CrimsonSaveException)
        {
            return null;
        }
    }

    /// <summary>
    /// Append the dragon to <paramref name="list"/>. The whole captured
    /// element, not a clone with another charKey: the game crashes on an
    /// element whose content does not match its key. crimson-rs rebuilds it
    /// under this save's schema by field name, so it fits whichever patch
    /// wrote the save. It gets its own <c>_mercenaryNo</c> and is not the
    /// main mount. One batch, so a dragon that cannot get its own number is
    /// not kept. Returns how many template fields this schema lacks; throws
    /// <see cref="CrimsonSaveException"/> or
    /// <see cref="InvalidOperationException"/>.
    /// </summary>
    public int Insert(MercenaryList list)
    {
        var at = list.Elements.Count;
        var number = list.Elements
            .Select(e => SaveFieldValues.Field(e, SaveSchemaNames.MercenaryNo) is { } f ? SaveFieldValues.TryU64(f) : null)
            .Max() ?? 0UL;
        var template = Convert.FromHexString(MountCatalog.DragonElementTemplateHex);
        var dropped = 0;
        loader.RunDeferred(() =>
        {
            dropped = loader.ListInsertElementTemplate(
                list.BlockIndex, ReadOnlySpan<PathStep>.Empty, list.ListFieldIndex, at, template);
            // Field indices come from the element just built, i.e. from this
            // save's schema: they move between patches.
            var now = SaveFieldValues.Field(
                loader.LoadBlockDetails(savePath, list.BlockIndex), SaveSchemaNames.MercenaryDataList);
            var dragon = now?.Elements is { } elements && at < elements.Count ? elements[at] : null;
            if (dragon is null || SaveFieldValues.Field(dragon, SaveSchemaNames.MercenaryNo) is not { Present: true } no)
            {
                throw new InvalidOperationException("the inserted dragon has no _mercenaryNo to make unique");
            }
            PathStep[] path = [new PathStep((uint)list.ListFieldIndex, (uint)at)];
            loader.SetScalarField(list.BlockIndex, path, no.FieldIndex, BitConverter.GetBytes(number + 1));
            if (SaveFieldValues.Field(dragon, "_isMainMercenary") is { Present: true } isMain)
            {
                loader.SetScalarField(list.BlockIndex, path, isMain.FieldIndex, [0]);
            }
        });
        return dropped;
    }

    /// <summary>
    /// Fill the dragon's <c>_currentHp</c>; the captured element was mid-fight.
    /// True when it was raised, false when it already was full, and null
    /// when the field is not a present u64, which is then left alone.
    /// </summary>
    public bool? FillHp(MercenaryList list)
    {
        if (list.DragonIndex < 0
            || SaveFieldValues.Field(list.Elements[list.DragonIndex], "_currentHp") is not { Present: true, MetaSize: 8 } hp
            || SaveFieldValues.TryU64(hp) is not { } current)
        {
            return null;
        }
        if (current >= MountCatalog.DragonFullHp)
        {
            return false;
        }
        loader.SetScalarField(list.BlockIndex,
            [new PathStep((uint)list.ListFieldIndex, (uint)list.DragonIndex)],
            hp.FieldIndex, BitConverter.GetBytes(MountCatalog.DragonFullHp));
        return true;
    }
}
