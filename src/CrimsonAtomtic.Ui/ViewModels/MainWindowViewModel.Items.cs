using CommunityToolkit.Mvvm.Input;
using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;

namespace CrimsonAtomtic.Ui.ViewModels;

/// <summary>
/// Adding, granting and removing items.
/// </summary>
public sealed partial class MainWindowViewModel
{
    /// <summary>
    /// Remove a single element from the currently-displayed
    /// <see cref="ElementsFrame"/>. Wired to the "Remove" per-row
    /// button on the elements DataGrid; confirms via the same modal
    /// dialog hook as "Fill stacks", then drives
    /// <see cref="ISaveLoader.ListRemoveElement"/> on the parent list.
    /// </summary>
    /// <remarks>
    /// Locates the element's index inside the parent's
    /// <see cref="ElementsFrame.Elements"/> the same way
    /// <see cref="BulkFillItemListMaxStackAsync"/> does. The Rust
    /// re-emit shrinks the list; the nav-stack refresh after the FFI
    /// call pulls the new <c>Elements</c> back into the frame so the
    /// grid re-renders without the removed row.
    /// </remarks>
    [RelayCommand]
    private async Task RemoveElementAsync(ElementRowViewModel? row)
    {
        using var writeGate = await WriteGate.EnterAsync().ConfigureAwait(true);
        BulkOpStatus = null;
        if (row is null
            || _loadedPath is null
            || SelectedBlock is not { } topBlock
            || _navStack.Count == 0
            || _navStack.Peek() is not ElementsFrame parent)
        {
            return;
        }

        var elementIdx = -1;
        for (var i = 0; i < parent.Elements.Count; i++)
        {
            if (ReferenceEquals(parent.Elements[i], row.Block))
            {
                elementIdx = i;
                break;
            }
        }
        if (elementIdx < 0)
        {
            return;
        }

        if (ConfirmRequested is not { } ask)
        {
            return;
        }
        var displayName = string.IsNullOrEmpty(row.ResolvedName) ? row.ClassName : row.ResolvedName;
        var msg = UiText.Format("RemoveConfirmBody",
            "Remove this element from the list?\n\n"
            + "Element: [{0}] {1}\n"
            + "List size: {2} → {3}\n\n"
            + "Reversible by reloading the save without writing.",
            elementIdx, displayName, parent.Elements.Count, parent.Elements.Count - 1);
        var ok = await ask(UiText.Get("RemoveConfirmTitle", "Remove element?"), msg);
        if (!ok)
        {
            BulkOpStatus = UiText.Get("RemoveCancelled", "Remove cancelled.");
            return;
        }

        BulkOpStatus = UiText.Get("RemoveProgress", "Removing element…");
        var blockIdx = topBlock.Index;
        var pathArr = parent.PathToList is PathStep[] a ? a : parent.PathToList.ToArray();
        var listFieldIdxRemove = (int)parent.ListFieldIndex;
        CrimsonSaveException? error = null;
        await Task.Run(() =>
        {
            try
            {
                loader.ListRemoveElement(blockIdx, pathArr, listFieldIdxRemove, elementIdx);
            }
            catch (CrimsonSaveException ex)
            {
                error = ex;
            }
        });

        try
        {
            var freshTop = loader.LoadBlockDetails(_loadedPath, blockIdx);
            RefreshNavStack(freshTop);
            RebuildFromTop();
        }
        catch (CrimsonSaveException)
        {
            // Stale view is better than a crash — next nav re-fetches.
        }

        if (error is null)
        {
            IsDirty = true;
            Journal.Log(UiText.Get("JournalCatRemoveElement", "Remove element"),
                UiText.Format("JournalRemove", "Removed {0} from {1} (index [{2}])",
                    displayName, topBlock.ClassName, elementIdx));
            OnPropertyChanged(nameof(WindowTitle));
            BulkOpStatus = UiText.Format("RemoveDone", "Removed element [{0}].", elementIdx);
        }
        else
        {
            BulkOpStatus = UiText.Format("RemoveFailed", "Remove failed: {0}", ErrorText.Of(error));
        }
    }

    /// <summary>
    /// Add a new <c>ItemSaveData</c> element to the currently-displayed
    /// inventory list with <paramref name="itemKey"/> as its
    /// <c>_itemKey</c>. Implemented as clone-and-patch on the existing
    /// list's first element so the new entry inherits a known-valid
    /// presence mask + field shape from the engine.
    /// </summary>
    /// <remarks>
    /// The user must be inside an <c>ItemSaveData</c> list with at least one
    /// item to copy; <see cref="ItemClone"/> gives the copy its identity. The
    /// stack starts at 1, which no item's maximum is below.
    /// </remarks>
    public async Task AddItemToCurrentListAsync(uint itemKey)
    {
        using var writeGate = await WriteGate.EnterAsync().ConfigureAwait(true);
        BulkOpStatus = null;
        if (_loadedPath is null
            || SelectedBlock is not { } topBlock
            || _navStack.Count == 0
            || _navStack.Peek() is not ElementsFrame parent
            || parent.Elements.Count == 0)
        {
            BulkOpStatus = UiText.Find("AddItemStatusOpenBag")
                ?? "Open a bag first (drill into _inventorylist[N]._itemList).";
            return;
        }
        // Only handle ItemSaveData lists — refusing other element classes
        // keeps us from inserting an ItemSaveData-shaped row into a
        // non-item list and corrupting the save.
        var sourceClass = parent.Elements[0].ClassName;
        if (!string.Equals(sourceClass, SaveSchemaNames.ItemSaveData, StringComparison.Ordinal))
        {
            BulkOpStatus = string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                UiText.Find("AddItemStatusWrongList")
                    ?? "This list holds {0}, not ItemSaveData. Add unsupported here.",
                sourceClass);
            return;
        }
        // Note: we deliberately do NOT refuse "+ Bag" into engine-managed
        // containers (Quest Artifacts, Kuku Pot, …). Cloning entries
        // there produces an orphan whose in-game "claim reward" /
        // "consume" path will silently fail, but the user has accepted
        // that consequence. Edit at your own risk — the editor's job
        // is to expose the surface, not policy.
        // Pick the clone template: prefer the row the user has
        // currently SELECTED in the elements DataGrid (so they can
        // point at a same-shape donor, e.g. an existing food row when
        // adding beer). Falling back to element [0] is risky — Gold
        // Bar / currency rows have a different mask from consumables,
        // and the game's load-time validation crashes on mask shapes
        // that don't match the item's iteminfo profile.
        int sourceIndex = 0;
        BlockDetails sourceElement = parent.Elements[0];
        string cloneSourceLabel = UiText.Find("AddItemSourceFirst") ?? "[0]: first element";
        if (SelectedElement is { Block: var selBlock and not null } selRow)
        {
            for (var i = 0; i < parent.Elements.Count; i++)
            {
                if (ReferenceEquals(parent.Elements[i], selBlock))
                {
                    sourceIndex = i;
                    sourceElement = selBlock;
                    var name = string.IsNullOrEmpty(selRow.ResolvedName) ? selRow.KeyText : selRow.ResolvedName;
                    cloneSourceLabel = string.Format(
                        System.Globalization.CultureInfo.CurrentCulture,
                        UiText.Find("AddItemSourceSelected") ?? "selected [{0}]: {1}",
                        i, name);
                    break;
                }
            }
        }
        const ulong newStackCount = 1UL;
        BulkOpStatus = string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            UiText.Find("AddItemStatusProgress") ?? "Adding item {0} (template: {1})…",
            itemKey, cloneSourceLabel);
        var blockIdx = topBlock.Index;
        var listPath = parent.PathToList.ToArray();
        var listFieldIdx = (int)parent.ListFieldIndex;
        var (clone, error, markWarning) = await WriteItemCloneAsync(() => new ItemClone(
            loader.LoadBlockDetails(_loadedPath, blockIdx), blockIdx, listPath, listFieldIdx,
            parent.Elements, sourceIndex, itemKey, newStackCount));

        try
        {
            var freshTop = loader.LoadBlockDetails(_loadedPath, blockIdx);
            RefreshNavStack(freshTop);
            RebuildFromTop();
        }
        catch (CrimsonSaveException)
        {
            // Stale view is better than a crash.
        }

        if (clone is not null)
        {
            IsDirty = true;
            var addedName = localization.LookupItemName(itemKey, LocalizationProvider.DefaultLanguage)
                            ?? localization.ItemInfoStringKey(itemKey)
                            ?? itemKey.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Journal.Log(UiText.Get("JournalCatAddItem", "Add item"),
                UiText.Format("JournalAddItem", "Added {0} (ItemKey {1}, qty {2}) to inventory",
                    addedName, itemKey, newStackCount));
            OnPropertyChanged(nameof(WindowTitle));
            var learnedNote = await LearnItemKnowledgeAsync(itemKey);
            BulkOpStatus = string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                UiText.Find("AddItemStatusSuccess")
                    ?? "Added item {0} from {1} (qty {2}, slot {3}, itemNo {4}).",
                itemKey, cloneSourceLabel, newStackCount, clone.SlotNo, clone.ItemNo) + learnedNote + markWarning;
        }
        else
        {
            BulkOpStatus = string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                UiText.Find("AddItemStatusFailed") ?? "Add failed: {0}",
                error);
        }
    }

    /// <summary>
    /// Plan and write a clone off the UI thread. The clone, with a note when
    /// only its "new" mark failed, or null and what went wrong.
    /// </summary>
    private async Task<(ItemClone? Clone, string? Error, string MarkWarning)> WriteItemCloneAsync(Func<ItemClone> plan) =>
        await Task.Run<(ItemClone?, string?, string)>(() =>
        {
            try
            {
                var clone = plan();
                clone.Write(loader);
                return (clone, null, clone.MarkNew(loader));
            }
            catch (InvalidOperationException ex)
            {
                return (null, ErrorText.Of(ex), string.Empty);
            }
            catch (CrimsonSaveException ex)
            {
                return (null, ErrorText.Of(ex), string.Empty);
            }
        });

    /// <summary>
    /// Grant one item into a specific inventory container addressed by its
    /// <c>_inventoryKey</c> (e.g. 5 = Quest Artifacts), independent of the
    /// current navigation. Clones an existing <c>ItemSaveData</c> template
    /// in that container's <c>_itemList</c> (see <see cref="ItemClone"/>).
    /// Used by the Mount-Unlock dialog to drop a Sigil of Solidarity into
    /// Quest Artifacts. Returns <c>(ok, message)</c>; sets
    /// <see cref="IsDirty"/> + logs on success.
    /// </summary>
    internal async Task<(bool Ok, string Message)> GrantItemToContainerAsync(
        uint inventoryKey, uint itemKey)
    {
        using var writeGate = await WriteGate.EnterAsync().ConfigureAwait(true);
        if (_loadedPath is null || Summary is not { Blocks: { } blocks })
        {
            return (false, UiText.Get("DialogNoSaveLoaded", "No save loaded."));
        }
        var invBlock = FindFirstBlockByClassName(blocks, SaveSchemaNames.InventorySaveData);
        if (invBlock is null)
        {
            return (false, UiText.Get("GrantNoInventory", "This save has no inventory block."));
        }
        BlockDetails invDetails;
        try
        {
            invDetails = loader.LoadBlockDetails(_loadedPath, invBlock.Index);
        }
        catch (CrimsonSaveException ex)
        {
            return (false, UiText.Format("GrantReadFailed", "Could not read the inventory: {0}", ErrorText.Of(ex)));
        }

        var invListField = FindFieldByName(invDetails, SaveSchemaNames.InventoryList);
        if (invListField?.Elements is not { Count: > 0 } containers)
        {
            return (false, UiText.Get("GrantNoContainers", "The inventory has no containers."));
        }
        // Find the container element whose _inventoryKey matches.
        var containerIdx = -1;
        for (var i = 0; i < containers.Count && containerIdx < 0; i++)
        {
            foreach (var f in containers[i].Fields)
            {
                if (string.Equals(f.Name, SaveSchemaNames.InventoryKey, StringComparison.Ordinal)
                    && SaveFieldValues.TryParseUInt(f.Value, out var ik) && ik == inventoryKey)
                {
                    containerIdx = i;
                    break;
                }
            }
        }
        if (containerIdx < 0)
        {
            return (false,
                UiText.Format("GrantNoContainer", "This save has no container with key {0} yet.", inventoryKey));
        }
        var container = containers[containerIdx];
        var itemListField = FindFieldByName(container, SaveSchemaNames.ItemList);
        if (itemListField is null
            || !string.Equals(itemListField.Kind, "object_list", StringComparison.Ordinal)
            || itemListField.Elements is not { Count: > 0 } items)
        {
            return (false,
                UiText.Format("GrantEmptyContainer", "Container {0} is empty, so there is no item to copy. Put any item into it in-game first, then retry.", inventoryKey));
        }

        var blockIdx = invBlock.Index;
        var listPath = new[] { new PathStep((uint)invListField.FieldIndex, (uint)containerIdx) };
        var (clone, error, markWarning) = await WriteItemCloneAsync(() => new ItemClone(
            invDetails, blockIdx, listPath, itemListField.FieldIndex, items, source: 0, itemKey, count: 1));

        // Refresh the navigation view if it's currently showing this block.
        try
        {
            var freshTop = loader.LoadBlockDetails(_loadedPath, blockIdx);
            RefreshNavStack(freshTop);
            RebuildFromTop();
        }
        catch (CrimsonSaveException)
        {
            // Stale view is better than a crash.
        }

        if (clone is null)
        {
            return (false, UiText.Format("GrantFailed", "Grant failed: {0}", error ?? string.Empty));
        }
        IsDirty = true;
        var name = localization.LookupItemName(itemKey, LocalizationProvider.DefaultLanguage)
                   ?? localization.ItemInfoStringKey(itemKey)
                   ?? itemKey.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Journal.Log(UiText.Get("JournalCatMountUnlock", "Mount unlock"),
            UiText.Format("JournalMountGrant", "Granted {0} (ItemKey {1}) into container _inventoryKey={2}",
                name, itemKey, inventoryKey));
        OnPropertyChanged(nameof(WindowTitle));
        var learnedNote = await LearnItemKnowledgeAsync(itemKey);
        return (true,
            UiText.Format("MountGrantDone", "Granted {0} (slot {1}, itemNo {2}).", name, clone.SlotNo, clone.ItemNo)
            + learnedNote + markWarning);
    }

    /// <summary>
    /// Learn the knowledge an added item names (iteminfo <c>KnowledgeInfo</c>)
    /// when the save lacks it. The game teaches it when an item is obtained
    /// through its own paths; an item only placed in the bag shows as
    /// "Unknown item" without it (dye items, verified in-game 2026-11-27).
    /// Returns a note for the status line, empty when nothing was learned.
    /// </summary>
    private async Task<string> LearnItemKnowledgeAsync(uint itemKey)
    {
        if (localization.LookupItemInfoSummary(itemKey) is not { KnowledgeInfo: not 0 } summary)
        {
            return string.Empty;
        }
        if (GetLearnedKnowledgeKeys() is not { } learned)
        {
            // Without a knowledge list the item shows as "Unknown item" in-game.
            return " " + UiText.Get("AddItemNoKnowledgeList",
                "The save has no knowledge list, so the item's knowledge could not be learned.");
        }
        if (learned.Contains(summary.KnowledgeInfo))
        {
            return string.Empty;
        }
        var (ok, applied, message) = await LearnKnowledgeAsync([summary.KnowledgeInfo]);
        if (applied == 0)
        {
            return ok ? string.Empty : " " + message;
        }
        var knowledge = localization.ResolveByFieldTypeName("KnowledgeKey", summary.KnowledgeInfo)
                        ?? summary.KnowledgeInfo.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return " " + UiText.Format("AddItemLearnedKnowledge", "Also learned its knowledge: {0}.", knowledge);
    }
}
