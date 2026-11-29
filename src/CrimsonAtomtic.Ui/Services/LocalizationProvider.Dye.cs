using CrimsonAtomtic.RustInterop;

namespace CrimsonAtomtic.Ui.Services;

/// <summary>
/// Dye tables and each item's dye slots.
/// </summary>
public sealed partial class LocalizationProvider
{
    /// <summary>
    /// True iff all three dye gamedata bridges are loaded. False
    /// degrades the Dye editor to a "raw key" mode (no resolved
    /// names in dropdowns).
    /// </summary>
    public bool HasDyeGamedata =>
        _dyeColorGroupInfo is not null
        && _dyeTexturePalleteInfo is not null
        && _dyeSlotInfo is not null;

    /// <summary>
    /// Direct access to <c>dyecolorgroupinfo</c>. <c>null</c> when the
    /// bridge isn't loaded.
    /// </summary>
    public NativeDyeColorGroupInfoCatalog? DyeColorGroupInfo => _dyeColorGroupInfo;

    /// <summary>
    /// Direct access to <c>storeinfo</c>. <c>null</c> when the bridge
    /// isn't loaded (no game install configured, or storeinfo.pabgb
    /// missing from the install). Consumed by the Vendor Buyback
    /// dialog to enumerate distinct stores + label rows.
    /// </summary>
    public NativeStoreInfoCatalog? StoreInfo => _storeInfo;

    /// <summary>
    /// Direct access to <c>partprefabdyetexturepalleteinfo</c>.
    /// <c>null</c> when the bridge isn't loaded.
    /// </summary>
    public NativePartPrefabDyeTexturePalleteCatalog? DyeTexturePalleteInfo =>
        _dyeTexturePalleteInfo;

    /// <summary>
    /// Direct access to <c>partprefabdyeslotinfo</c>. <c>null</c> when
    /// the bridge isn't loaded. Consumed transitively through
    /// <see cref="LookupDyeSlotCount"/>; the catalog accessor stays
    /// public for diagnostics + per-prefab default-material reads.
    /// </summary>
    public NativePartPrefabDyeSlotInfoCatalog? DyeSlotInfo => _dyeSlotInfo;

    /// <summary>
    /// Direct access to the <c>ItemKey → PartPrefabKey[]</c> join.
    /// <c>null</c> when any of the four backing tables (iteminfo,
    /// stringinfo, partprefabdyeslotinfo .pabgb/.pabgh) failed to load.
    /// </summary>
    public NativeItemPartPrefabCatalog? ItemPartPrefab => _itemPartPrefab;

    private NativeItemPartPrefabCatalog? _itemDyeJoin;
    private bool _itemDyeJoinTried;
    private readonly object _itemDyeJoinLock = new();

    /// <summary>
    /// The item → dye-row join through each item's <c>.prefab</c> files
    ///, built on first use because it reads group 0009
    /// and takes about 2 s. It reaches body-type armour, which the name join
    /// behind <see cref="ItemPartPrefab"/> misses (909 of 917 dyeable items
    /// on 2.06, against 70). Null when the install can't provide it.
    /// </summary>
    private NativeItemPartPrefabCatalog? ItemDyeJoin()
    {
        lock (_itemDyeJoinLock)
        {
            if (_itemDyeJoinTried)
            {
                return _itemDyeJoin;
            }
            _itemDyeJoinTried = true;
            if (_gameRoot is not { } root)
            {
                return null;
            }
            var pamt = Path.Combine(root, GameDataLayout.GameDataGroup, "0.pamt");
            var prefabPamt = Path.Combine(root, PrefabGroup, "0.pamt");
            if (!File.Exists(pamt) || !File.Exists(prefabPamt))
            {
                return null;
            }
            try
            {
                _itemDyeJoin = NativeItemPartPrefabCatalog.LoadFromBytes(
                    _paz.ExtractFile(pamt, _layout.BinDirectory, _layout.Body(ItemInfoTable)),
                    _paz.ExtractFile(pamt, _layout.BinDirectory, _layout.Body(StringInfoTable)),
                    _paz.ExtractFile(pamt, _layout.BinDirectory, _layout.Body(DyeSlotInfoTable)),
                    _paz.ExtractFile(pamt, _layout.BinDirectory, _layout.Header(DyeSlotInfoTable)),
                    prefabPamt);
            }
            catch (CrimsonSaveException ex) { NoteLoadFailure(ex); }
            catch (IOException ex) { NoteLoadFailure(ex); }
            if (_itemDyeJoin is { } join)
            {
                MergeDlcDyeJoin(root, join);
            }
            return _itemDyeJoin;
        }
    }

    /// <summary>
    /// Merge each installed DLC's items into the dye join:
    /// on 2.06 dlc_01 adds 89 items, 82 of its 85 DLC-only dyeable ones; the
    /// DLC meshes' dye rows are already in the base table. Skipped without the
    /// DLC's prefab group; a failed merge leaves the join as it was.
    /// </summary>
    private void MergeDlcDyeJoin(string root, NativeItemPartPrefabCatalog join)
    {
        foreach (var dlc in GameDataLayout.DlcNames(root))
        {
            var dlcRoot = Path.Combine(root, GameDataLayout.DlcDirectory, dlc);
            var dlcPamt = Path.Combine(dlcRoot, GameDataLayout.GameDataGroup, "0.pamt");
            var dlcPrefabPamt = Path.Combine(dlcRoot, PrefabGroup, "0.pamt");
            if (!File.Exists(dlcPamt) || !File.Exists(dlcPrefabPamt))
            {
                continue;
            }
            try
            {
                join.MergeDlcFromBytes(
                    _paz.ExtractFile(dlcPamt, _layout.BinDirectory,
                        _layout.Body(GameDataLayout.DlcTableStem(ItemInfoTable, dlc))),
                    _paz.ExtractFile(dlcPamt, _layout.BinDirectory,
                        _layout.Body(GameDataLayout.DlcTableStem(StringInfoTable, dlc))),
                    dlcPrefabPamt);
            }
            catch (CrimsonSaveException ex) { NoteLoadFailure(ex); }
            catch (IOException ex) { NoteLoadFailure(ex); }
        }
    }

    /// <summary>The asset group holding the items' <c>.prefab</c> files.</summary>
    private const string PrefabGroup = "0009";

    /// <summary>
    /// The dye slot numbers the item offers — the <c>_dyeSlotNo</c> values of
    /// its save dye elements — ascending and often sparse (0, 1, 7, …): the
    /// union over every mesh of the item's prefabs and every body type. Each
    /// slot's material channels name a dye slot number and the 12-byte mask
    /// flags the dyeable ones. Null when the item has no
    /// dye rows or the join is unavailable. The first call builds the join.
    /// </summary>
    public IReadOnlyList<int>? LookupDyeSlotNumbers(uint itemKey)
    {
        try
        {
            return ItemDyeJoin()?.LookupDyeSlotNumbers(itemKey);
        }
        catch (CrimsonSaveException)
        {
            return null;
        }
    }

    /// <summary>
    /// How many dye slots the item offers: the number of
    /// <see cref="LookupDyeSlotNumbers"/>. Not a prefab's slot count, which
    /// counts sub-meshes. Null when unresolved.
    /// </summary>
    public int? LookupDyeSlotCount(uint itemKey) => LookupDyeSlotNumbers(itemKey)?.Count;

    /// <summary>
    /// The default material of the item's dye slot <paramref name="dyeSlotNo"/>
    /// ("leather", "metal", …) as a short display hint. Null when unresolved
    /// or unnamed.
    /// </summary>
    public string? DescribeDyeSlot(uint itemKey, int dyeSlotNo)
    {
        if (dyeSlotNo < 0) return null;
        try
        {
            return ItemDyeJoin()?.LookupDyeSlotMaterial(itemKey, dyeSlotNo) is { Length: > 0 } material
                ? material
                : null;
        }
        catch (CrimsonSaveException)
        {
            return null;
        }
    }
}
