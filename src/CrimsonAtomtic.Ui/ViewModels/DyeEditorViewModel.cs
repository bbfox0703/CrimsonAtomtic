using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;

namespace CrimsonAtomtic.Ui.ViewModels;

/// <summary>
/// VM for the master "Edit Item Dyes" dialog. Lists both already-dyed
/// items (Edit action) and un-dyed equipped items whose schema supports
/// dye (+ Add action). Slot counts come from the
/// <c>partprefabdyeslotinfo</c> gamedata table via
/// <see cref="LocalizationProvider.LookupDyeSlotCount"/>, so the Add
/// flow presents a real slot picker: putting every new element on slot 0
/// writes dye the item does not have.
/// </summary>
public sealed partial class DyeEditorViewModel : ObservableObject
{
    /// <summary>Hard cap on rows surfaced in <see cref="Items"/>.</summary>
    public const int MaxResults = 500;

    /// <summary>
    /// Schema field name of the dye list on each <c>ItemSaveData</c>
    /// element. Per the upstream survey (<c>dye-editor-scope.md</c>),
    /// this is field index 14 in 1.07 — but we look up by name so a
    /// patch that reorders fields doesn't break us.
    /// </summary>
    public const string DyeListFieldName = SaveSchemaNames.ItemDyeDataList;

    private const string ItemKeyFieldName = SaveSchemaNames.ItemKey;

    private readonly ISaveLoader _loader;
    private readonly LocalizationProvider _localization;
    private readonly ChangeJournal _journal;
    private readonly string _savePath;
    private List<DyeEditorItemRow> _allRows = new();
    private readonly SnapshotGuard _guard;

    public DyeEditorViewModel(
        ISaveLoader loader,
        LocalizationProvider localization,
        ChangeJournal journal,
        string savePath)
    {
        ArgumentNullException.ThrowIfNull(loader);
        ArgumentNullException.ThrowIfNull(localization);
        ArgumentNullException.ThrowIfNull(journal);
        ArgumentException.ThrowIfNullOrEmpty(savePath);
        _loader = loader;
        _localization = localization;
        _journal = journal;
        _savePath = savePath;
        _guard = new SnapshotGuard(loader);
        SecondaryLanguage = localization.SecondaryLanguage;
        IsLoading = true;
    }

    public string? SecondaryLanguage { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResultsCountText))]
    private string? _searchText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResultsCountText))]
    private bool _isLoading;

    public ObservableCollection<DyeEditorItemRow> Items { get; } = [];

    public int TotalRows => _allRows.Count;

    // Blocks the last scan could not read; their items are not listed.
    private int _unreadableBlocks;

    public string ResultsCountText
    {
        get
        {
            if (IsLoading) return UiText.Get("DyeLoading", "Loading dyeable items…");
            if (!_localization.HasDyeGamedata)
            {
                return UiText.Get("DyeNoGameData", "Dye game data not loaded: set the game install folder first.");
            }
            if (TotalRows == 0)
            {
                return _unreadableBlocks > 0
                    ? UnreadableBlocks.NothingFound(_unreadableBlocks)
                    : UiText.Get("DyeNone", "No dyeable items found in this save.");
            }
            var count = string.IsNullOrEmpty(SearchText)
                ? UiText.Format("DyeCount", "{0:N0} item(s).", Items.Count)
                : UiText.Format("ListMatches", "{0:N0} matches of {1:N0}.", Items.Count, TotalRows);
            return count + UnreadableBlocks.Note(_unreadableBlocks);
        }
    }

    public bool IsDirty { get; private set; }

    /// <summary>
    /// Raised when the user clicks a row's Edit button. The hosting
    /// MainWindow subscribes and opens the per-item slot editor.
    /// </summary>
    public event Action<DyeEditorItemRow>? EditRequested;

    /// <summary>
    /// Raised when the user clicks a row's "+ Add" button (un-dyed
    /// equipped item, slot count resolvable). The hosting MainWindow asks
    /// for the slot and calls <see cref="AddDyeAsync"/>.
    /// </summary>
    public event Action<DyeEditorItemRow>? AddDyeRequested;

    public void RequestEdit(DyeEditorItemRow row) => EditRequested?.Invoke(row);
    public void RequestAddDye(DyeEditorItemRow row) => AddDyeRequested?.Invoke(row);

    public void NotifyChildApplied() => IsDirty = true;

    /// <summary>
    /// True when the save changed since the rows were scanned, so a row's
    /// item path may name a different item; refresh before acting on a row.
    /// </summary>
    public bool IsStale => _guard.IsStale;

    /// <summary>
    /// Give an un-dyed item its first dye element, on dye slot
    /// <paramref name="slotNo"/>. Returns null on success, else the title and
    /// text of what went wrong. One batch: any failure throws out of it,
    /// which rolls everything back, so an item never keeps a dye element on
    /// the wrong slot.
    /// </summary>
    public async Task<(string Title, string Body)?> AddDyeAsync(DyeEditorItemRow row, int slotNo)
    {
        ArgumentNullException.ThrowIfNull(row);
        var failed = UiText.Get("DyeEditorAddFailedTitle", "Could not add dye");
        if (WriteGate.IsBusy)
        {
            return (failed, UiText.Get("WriteGateBusy", "Another edit is still running; try again when it finishes."));
        }
        var materialising = false;
        try
        {
            await WriteGate.RunAsync(() => _loader.RunDeferred(() =>
            {
                materialising = true;
                _loader.SetObjectListPresent(
                    row.BlockIndex, row.BuildPathToItem(), (int)row.DyeListFieldIndex, makePresent: true);
                materialising = false;

                PathStep[] element = [.. row.BuildPathToItem(), new PathStep(row.DyeListFieldIndex, 0u)];
                if (FindDyeSlotNoField(row, element) is not int slotNoField)
                {
                    throw new InvalidOperationException(UiText.Get("DyeSlotFieldMissing",
                        "The new dye element has no _dyeSlotNo field, so its slot cannot be set."));
                }
                // The game stores dye slot 0 as an absent _dyeSlotNo, which
                // is what the new element already has. The field is an i8, but
                // slot numbers are 0..11, so the u8 encoding is identical.
                if (slotNo != 0)
                {
                    _loader.SetScalarFieldPresent(
                        row.BlockIndex, element, slotNoField, makePresent: true, initialBytes: [(byte)slotNo]);
                }
            }));
        }
        catch (InvalidOperationException ex)
        {
            return (failed, ErrorText.Of(ex));
        }
        catch (CrimsonSaveException ex) when (materialising && ex.ErrorCode == CrimsonErrorCode.NotFound)
        {
            // No block in the save has a dye element to take the shape from.
            return (UiText.Get("DyeEditorAddNoTemplateTitle", "No dye template in this save"),
                    UiText.Get("DyeEditorAddNoTemplateBody", "Dye one item in-game first to establish a template."));
        }
        catch (CrimsonSaveException ex)
        {
            return (failed, ErrorText.Of(ex));
        }
        _journal.Log(UiText.Get("JournalCatDye", "Dye"),
            UiText.Format("JournalDyeSlotAdded", "Added dye {0} to {1}",
                UiText.Format("DyeSlotPickerSlotLabel", "Slot {0}", slotNo), row.ItemName));
        IsDirty = true;
        return null;
    }

    /// <summary>The field index of the dye slot field in the element at <paramref name="path"/>, or null.</summary>
    private int? FindDyeSlotNoField(DyeEditorItemRow row, PathStep[] path)
    {
        BlockDetails? at = _loader.LoadBlockDetails(_savePath, row.BlockIndex);
        foreach (var step in path)
        {
            var field = at?.Fields.FirstOrDefault(f => f.FieldIndex == step.FieldIndex);
            at = field?.Elements is { Count: > 0 } list
                ? (step.ElementIndex < list.Count ? list[(int)step.ElementIndex] : null)
                : field?.Child;
        }
        return at?.Fields.FirstOrDefault(f => SaveSchemaNames.IsDyeSlotNo(f.Name))?.FieldIndex;
    }

    partial void OnSearchTextChanged(string? value) => ApplyFilter();

    public async Task RefreshAsync()
    {
        IsLoading = true;
        try
        {
            ulong version = 0;
            var unreadable = 0;
            var rows = await Task.Run(() =>
                Scan(_loader, _localization, _savePath, out version, out unreadable));
            _guard.Capture(version);
            _unreadableBlocks = unreadable;
            _allRows = rows;
            ApplyFilter();
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>
    /// Scan the save for dye-relevant items via the single-FFI
    /// <see cref="ISaveLoader.ListAllItems"/> enumerator. Surfaces:
    /// <list type="bullet">
    ///   <item><b>Dyed items</b> (<see cref="ItemRecordFlags.HasDyeData"/>
    ///     set, any container kind) — Edit action.</item>
    ///   <item><b>Un-dyed equipped items</b>
    ///     (<see cref="ContainerKind.ActiveEquip"/> /
    ///     <see cref="ContainerKind.ActiveUseReserve"/> /
    ///     <see cref="ContainerKind.MercenaryEquip"/>) whose schema has
    ///     <c>_itemDyeDataList</c> AND whose <c>_itemKey</c> resolves to
    ///     a non-zero slot count via
    ///     <see cref="LocalizationProvider.LookupDyeSlotCount"/> —
    ///     + Add action.</item>
    /// </list>
    /// Inventory bags' un-dyed items are intentionally skipped — players
    /// dye worn gear, not stockpiled materials. Un-resolvable items
    /// (no partprefab → <see cref="DyeSlotCountSource.NotResolvedNoPartPrefab"/>)
    /// are skipped from the + Add list to avoid offering writes whose
    /// valid slot range is unknown.
    /// </summary>
    private static List<DyeEditorItemRow> Scan(
        ISaveLoader loader,
        LocalizationProvider localization,
        string savePath,
        out ulong version,
        out int unreadableBlocks)
    {
        var results = new List<DyeEditorItemRow>();
        var detailsCache = new Dictionary<uint, BlockDetails>();
        var unreadable = new HashSet<uint>();
        foreach (var rec in loader.ListAllItems(out version))
        {
            if (unreadable.Contains(rec.BlockIndex)) continue;
            if (!localization.IsPlayerEditableItem(rec)) continue;
            var includeUndyed = !rec.HasDyeData && IsEquippedKind(rec.Container);
            if (!rec.HasDyeData && !includeUndyed) continue;
            if (!detailsCache.TryGetValue(rec.BlockIndex, out var top))
            {
                try
                {
                    top = loader.LoadBlockDetails(savePath, (int)rec.BlockIndex);
                }
                catch (CrimsonSaveException)
                {
                    unreadable.Add(rec.BlockIndex);
                    continue;
                }
                detailsCache[rec.BlockIndex] = top;
            }
            var item = SaveFieldValues.DescendToItem(top, rec);
            if (item is null) continue;
            TryAddRow(
                results, localization, (int)rec.BlockIndex,
                firstStepFieldIdx: rec.PathStep0Field,
                firstStepElementIdx: rec.PathStep0Element,
                secondStepFieldIdx: rec.PathStep1Field,
                secondStepElementIdx: rec.PathStep1Element,
                bagLabel: localization.FormatItemSourceLabel(rec),
                item: item);
        }
        unreadableBlocks = unreadable.Count;
        // Sort: dyed rows first (most actionable), then "+ Add" rows;
        // within each group by source label then item name.
        results.Sort((a, b) =>
        {
            var byKind = a.CanAddDye.CompareTo(b.CanAddDye); // false (dyed) before true (add)
            if (byKind != 0) return byKind;
            var byBag = string.CompareOrdinal(a.BagLabel, b.BagLabel);
            return byBag != 0 ? byBag : string.CompareOrdinal(a.ItemNameEnglish, b.ItemNameEnglish);
        });
        // Cap after sorting, so the dyed rows (first in the order) are kept.
        if (results.Count > MaxResults)
        {
            results.RemoveRange(MaxResults, results.Count - MaxResults);
        }
        return results;
    }

    private static bool IsEquippedKind(ContainerKind kind) => kind switch
    {
        ContainerKind.ActiveEquip => true,
        ContainerKind.ActiveUseReserve => true,
        ContainerKind.MercenaryEquip => true,
        _ => false,
    };

    private static void TryAddRow(
        List<DyeEditorItemRow> sink,
        LocalizationProvider localization,
        int blockIndex,
        uint firstStepFieldIdx,
        uint firstStepElementIdx,
        uint secondStepFieldIdx,
        uint secondStepElementIdx,
        string bagLabel,
        BlockDetails item)
    {
        uint itemKey = 0;
        DecodedFieldRow? dyeListField = null;
        foreach (var f in item.Fields)
        {
            if (string.Equals(f.Name, ItemKeyFieldName, StringComparison.Ordinal)
                && f.Present
                && SaveFieldValues.TryParseUInt(f.Value, out var k)
                && k <= uint.MaxValue)
            {
                itemKey = (uint)k;
            }
            else if (string.Equals(f.Name, DyeListFieldName, StringComparison.Ordinal))
            {
                dyeListField = f;
            }
        }
        if (dyeListField is null)
        {
            return;
        }
        var isDyed = dyeListField.Present
            && dyeListField.Elements is { Count: > 0 };
        var dyeSlots = isDyed ? dyeListField.Elements! : null;

        var gamedataSlotCount = localization.LookupDyeSlotCount(itemKey);

        // For + Add rows we *require* a resolvable slot count — without
        // it we don't know what slot numbers are safe to write. Dyed
        // rows always surface; their slot count is informational only.
        if (!isDyed && gamedataSlotCount is null or 0)
        {
            return;
        }

        var names = localization.ItemNames(itemKey);

        sink.Add(new DyeEditorItemRow(
            blockIndex: blockIndex,
            firstStepFieldIndex: firstStepFieldIdx,
            firstStepElementIndex: firstStepElementIdx,
            secondStepFieldIndex: secondStepFieldIdx,
            secondStepElementIndex: secondStepElementIdx,
            dyeListFieldIndex: (uint)dyeListField.FieldIndex,
            dyeSlotCount: dyeSlots?.Count ?? 0,
            gamedataSlotCount: gamedataSlotCount,
            bagLabel: bagLabel,
            itemKey: itemKey,
            itemNameEnglish: names.English,
            itemNameSecondary: names.Secondary,
            itemNameDisplay: LocalizationProvider.FormatPair(names),
            canAddDye: !isDyed));
    }

    private void ApplyFilter()
    {
        Items.Clear();
        var needle = SearchText;
        var unfiltered = string.IsNullOrWhiteSpace(needle);
        foreach (var row in _allRows)
        {
            if (unfiltered
                || row.BagLabel.Contains(needle!, StringComparison.OrdinalIgnoreCase)
                || row.ItemNameEnglish.Contains(needle!, StringComparison.OrdinalIgnoreCase)
                || (row.ItemNameSecondary is not null
                    && row.ItemNameSecondary.Contains(needle!, StringComparison.OrdinalIgnoreCase))
                || row.ItemKeyText.Contains(needle!, StringComparison.Ordinal))
            {
                Items.Add(row);
            }
        }
        OnPropertyChanged(nameof(ResultsCountText));
    }
}

/// <summary>
/// One row in the master Dye editor. Carries the descent path (block +
/// first/second-step indices + dye-list field) that the per-item child
/// editor needs to address individual scalars inside this item's dye
/// list, plus the slot-count info that drives both the per-row display
/// + the + Add slot picker.
/// </summary>
public sealed partial class DyeEditorItemRow : ObservableObject
{
    public DyeEditorItemRow(
        int blockIndex,
        uint firstStepFieldIndex,
        uint firstStepElementIndex,
        uint secondStepFieldIndex,
        uint secondStepElementIndex,
        uint dyeListFieldIndex,
        int dyeSlotCount,
        int? gamedataSlotCount,
        string bagLabel,
        uint itemKey,
        string itemNameEnglish,
        string? itemNameSecondary,
        string itemNameDisplay,
        bool canAddDye)
    {
        BlockIndex = blockIndex;
        FirstStepFieldIndex = firstStepFieldIndex;
        FirstStepElementIndex = firstStepElementIndex;
        SecondStepFieldIndex = secondStepFieldIndex;
        SecondStepElementIndex = secondStepElementIndex;
        DyeListFieldIndex = dyeListFieldIndex;
        DyeSlotCount = dyeSlotCount;
        GamedataSlotCount = gamedataSlotCount;
        BagLabel = bagLabel;
        ItemKey = itemKey;
        ItemNameEnglish = itemNameEnglish;
        ItemNameSecondary = itemNameSecondary;
        ItemName = itemNameDisplay;
        ItemKeyText = itemKey.ToString(CultureInfo.InvariantCulture);
        CanAddDye = canAddDye;
        CanEditDye = !canAddDye;
    }

    public int BlockIndex { get; }
    public uint FirstStepFieldIndex { get; }
    public uint FirstStepElementIndex { get; }
    public uint SecondStepFieldIndex { get; }
    public uint SecondStepElementIndex { get; }
    public uint DyeListFieldIndex { get; }
    public int DyeSlotCount { get; }
    /// <summary>
    /// Slot count from <c>partprefabdyeslotinfo</c>, or <c>null</c>
    /// when the item's prefab join didn't resolve. For dyed rows the
    /// existing per-item slot count is authoritative; this only drives
    /// the per-row display "X / Y" and the + Add slot-picker upper bound.
    /// </summary>
    public int? GamedataSlotCount { get; }
    public string BagLabel { get; }
    public uint ItemKey { get; }
    public string ItemNameEnglish { get; }
    public string? ItemNameSecondary { get; }
    public string ItemName { get; }
    public string ItemKeyText { get; }
    public bool CanAddDye { get; }
    public bool CanEditDye { get; }

    /// <summary>
    /// Display text for the Slots column. "X / Y" when both counts are
    /// known; "X" alone when the gamedata count is unresolvable;
    /// "— / Y" when the row is un-dyed (X = 0).
    /// </summary>
    public string SlotCountText
    {
        get
        {
            var current = DyeSlotCount;
            var total = GamedataSlotCount;
            if (total is null)
            {
                return current.ToString(CultureInfo.InvariantCulture);
            }
            if (current == 0)
            {
                return string.Format(CultureInfo.InvariantCulture, "— / {0}", total);
            }
            return string.Format(CultureInfo.InvariantCulture, "{0} / {1}", current, total);
        }
    }

    /// <summary>
    /// Build the descent path that addresses this item's
    /// <c>ItemSaveData</c> inside <see cref="BlockIndex"/>. The
    /// per-slot scalar writes then append one more
    /// <c>(DyeListFieldIndex, slotIdx)</c> step.
    /// </summary>
    public PathStep[] BuildPathToItem() =>
    [
        new PathStep(FirstStepFieldIndex, FirstStepElementIndex),
        new PathStep(SecondStepFieldIndex, SecondStepElementIndex),
    ];
}
