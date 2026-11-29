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
            BulkOpStatus = UiText.Format("RemoveFailed", "Remove failed: {0}", error.Message);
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
    /// <para>
    /// Requires the user to be navigated into an <c>object_list</c>
    /// frame whose first element is class <c>ItemSaveData</c> (an
    /// <c>_itemList</c> inside an <c>InventoryElementSaveData</c>).
    /// Empty bags fall back to <c>MakeEmptyElementBytes</c> +
    /// <c>ListInsertElement</c> with the first element's class index
    /// inferred from the schema — but no live save has an empty
    /// inventory bag, so that path is untested in practice.
    /// </para>
    /// <para>
    /// The clone is byte-identical to the source; we patch
    /// <c>_itemKey</c> to the picker-selected value. <c>_stackCount</c>
    /// is left at the source's value (typically 1 for cloned-from-stack-
    /// of-1 sources); the user can adjust via the field-edit panel or
    /// the existing Set-to-max button. <c>_slotNo</c> is also kept
    /// from the clone source — the game may renumber slots on its
    /// next save tick.
    /// </para>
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
        // Resolve field indices on the chosen source element. Schema
        // indices are stable per class so the same indices apply to
        // every element in the list (including the clone).
        if (!TryFindItemSaveDataFieldIndices(
                sourceElement,
                out var idxItemKey,
                out var idxStackCount,
                out var idxSlotNo,
                out var idxItemNo))
        {
            BulkOpStatus = UiText.Find("AddItemStatusMissingFields")
                ?? "Source element missing one of "
                   + "_itemKey / _stackCount / _slotNo / _itemNo — bag layout "
                   + "incompatible with the clone-and-patch strategy.";
            return;
        }
        // _transferredItemKey is an engine-internal handle whose high
        // 16 bits encode the item's identity (verified empirically:
        // beer's transferredItemKey = 0x55F7_xxxx where 0x55F7 = 22007).
        // Cloning Water and patching only _itemKey leaves the
        // transferred value pointing at Water — the game's cross-check
        // on load fails and the save crashes. Find the field so we can
        // apply a delta patch alongside the four standard ones.
        var idxTransferred = -1;
        for (var i = 0; i < sourceElement.Fields.Count; i++)
        {
            var f = sourceElement.Fields[i];
            if (f.Name == SaveSchemaNames.TransferredItemKey && f.Present && SaveFieldValues.TryParseUInt(f.Value, out _))
            {
                idxTransferred = i;
            }
        }
        // _isNewMark: bool flag the engine sets on freshly-spawned
        // items. Some items have it absent (currency, equipment with
        // a "received from quest" provenance). For a brand-new item,
        // present + true is the safe shape — matches what slot101's
        // engine-created beer looks like.
        var idxIsNewMark = -1;
        for (var i = 0; i < sourceElement.Fields.Count; i++)
        {
            if (sourceElement.Fields[i].Name == SaveSchemaNames.IsNewMark)
            {
                idxIsNewMark = i;
                break;
            }
        }

        // Compute fresh values that won't collide with anything else in
        // the list. Cloning blindly inherits the source's _slotNo /
        // _itemNo / _stackCount, which crashes the game on load:
        //   - duplicate _slotNo (two items at the same UI grid cell)
        //   - duplicate _itemNo (game uses this as a persistent ID)
        //   - _stackCount > the new item's max_stack
        var (existingMaxSlot, existingMaxItemNo) =
            ScanItemListMaxes(parent.Elements);
        var newSlotNo = (ushort)Math.Min(existingMaxSlot + 1, ushort.MaxValue);
        // _itemNo is unique across the whole block, not just this list.
        ulong blockMaxItemNo = existingMaxItemNo;
        try
        {
            blockMaxItemNo = Math.Max(blockMaxItemNo, MaxItemNoIn(loader.LoadBlockDetails(_loadedPath, topBlock.Index)));
        }
        catch (CrimsonSaveException)
        {
            // Keep the list's max; the block read failing is reported by the add itself.
        }
        var newItemNo = blockMaxItemNo + 1;
        // _stackCount defaults to 1 — guaranteed-safe across every
        // iteminfo entry. The user can bump it via the edit panel's
        // Set-to-max button or by typing a new value; those paths
        // already validate against iteminfo's max_stack.
        const ulong newStackCount = 1UL;

        BulkOpStatus = string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            UiText.Find("AddItemStatusProgress") ?? "Adding item {0} (template: {1})…",
            itemKey, cloneSourceLabel);
        var blockIdx = topBlock.Index;
        var listPath = parent.PathToList is PathStep[] a ? a : parent.PathToList.ToArray();
        var listFieldIdx = (int)parent.ListFieldIndex;
        // Insert at index 0; the game's UI re-sorts on next save tick
        // by _slotNo anyway, so the array position doesn't matter for
        // correctness.
        const int dstIdx = 0;
        // When the source isn't [0], cloning to dst=0 shifts the source
        // down by one (its old index becomes sourceIndex+1). We still
        // patch at clonePath=ExtendPath(listPath, [listFieldIdx, dstIdx])
        // since that's where the clone now lives.
        var clonePath = ExtendPath(listPath, new PathStep((uint)listFieldIdx, (uint)dstIdx));

        // Pre-compute LE byte buffers for the batched patch: one FFI call
        // for every identity scalar, inside the same deferred batch as the
        // clone (see CloneAndPatchItem), so a failure rolls back both.
        List<ScalarBatchOp> batchOps;
        try
        {
            batchOps =
            [
                new(blockIdx, clonePath, idxItemKey,    SaveFieldValues.EncodeLike(sourceElement, idxItemKey, itemKey)),
                new(blockIdx, clonePath, idxStackCount, SaveFieldValues.EncodeLike(sourceElement, idxStackCount, newStackCount)),
                new(blockIdx, clonePath, idxSlotNo,     SaveFieldValues.EncodeLike(sourceElement, idxSlotNo, newSlotNo)),
                new(blockIdx, clonePath, idxItemNo,     SaveFieldValues.EncodeLike(sourceElement, idxItemNo, newItemNo)),
            ];
            if (idxTransferred >= 0)
            {
                batchOps.Add(new ScalarBatchOp(blockIdx, clonePath, idxTransferred,
                    SaveFieldValues.EncodeLike(sourceElement, idxTransferred, ContributionService.TransferredItemKey(itemKey))));
            }
        }
        catch (InvalidOperationException ex)
        {
            BulkOpStatus = string.Format(System.Globalization.CultureInfo.CurrentCulture,
                UiText.Find("AddItemStatusFailed") ?? "Add failed: {0}", ex.Message);
            return;
        }
        // _transferredItemKey is the engine's cross-check handle,
        // ((itemKey & 0xFFFF) << 16) | 0x0101 for every item observed;
        // left at the template's value the game rejects the save.
        // Mark the new item as "fresh" so the in-game inventory UI shows
        // the (NEW) indicator. When the source had _isNewMark present,
        // we just overwrite the byte; when it was absent, the simpler
        // path is the standalone SetScalarFieldPresent call below.
        var markIsNewMarkPresent = idxIsNewMark >= 0 && !sourceElement.Fields[idxIsNewMark].Present;

        var (error, markWarning) = await Task.Run(() =>
            CloneAndPatchItem(blockIdx, listPath, listFieldIdx, sourceIndex, dstIdx, clonePath, batchOps,
                idxIsNewMark, newMarkWasAbsent: markIsNewMarkPresent));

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

        if (error is null)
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
                itemKey, cloneSourceLabel, newStackCount, newSlotNo, newItemNo) + learnedNote + markWarning;
        }
        else
        {
            BulkOpStatus = string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                UiText.Find("AddItemStatusFailed") ?? "Add failed: {0}",
                error.Message);
        }
    }

    /// <summary>
    /// Grant one item into a specific inventory container addressed by its
    /// <c>_inventoryKey</c> (e.g. 5 = Quest Artifacts), independent of the
    /// current navigation. Clones an existing <c>ItemSaveData</c> template
    /// in that container's <c>_itemList</c> and patches it to a fresh,
    /// collision-free entry — the same recipe as
    /// <see cref="AddItemToCurrentListAsync"/> (incl. the
    /// <c>_transferredItemKey</c> engine cross-check) but container-targeted.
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
            return (false, "No save loaded.");
        }
        var invBlock = FindFirstBlockByClassName(blocks, SaveSchemaNames.InventorySaveData);
        if (invBlock is null)
        {
            return (false, "No InventorySaveData block in this save.");
        }
        BlockDetails invDetails;
        try
        {
            invDetails = loader.LoadBlockDetails(_loadedPath, invBlock.Index);
        }
        catch (CrimsonSaveException ex)
        {
            return (false, $"Could not read inventory: {ex.Message}");
        }

        var invListField = FindFieldByName(invDetails, SaveSchemaNames.InventoryList);
        if (invListField?.Elements is not { Count: > 0 } containers)
        {
            return (false, "Inventory has no _inventorylist containers.");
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
                $"No inventory container with _inventoryKey={inventoryKey} in this save "
                + "(it may be virtual / not yet materialised).");
        }
        var container = containers[containerIdx];
        var itemListField = FindFieldByName(container, SaveSchemaNames.ItemList);
        if (itemListField is null
            || !string.Equals(itemListField.Kind, "object_list", StringComparison.Ordinal)
            || itemListField.Elements is not { Count: > 0 } items)
        {
            return (false,
                $"Container _inventoryKey={inventoryKey} has no item to use as a clone template "
                + "(empty container). Pick up any item into it in-game first, then retry.");
        }

        // Resolve field indices off the template (item[0]) — schema is
        // uniform across the list, so the same indices apply to the clone.
        var template = items[0];
        if (!TryFindItemSaveDataFieldIndices(template, out var idxItemKey, out var idxStackCount,
                out var idxSlotNo, out var idxItemNo))
        {
            return (false, "Container's item template is missing "
                + "_itemKey / _stackCount / _slotNo / _itemNo.");
        }
        var idxTransferred = -1;
        var idxIsNewMark = -1;
        for (var i = 0; i < template.Fields.Count; i++)
        {
            var n = template.Fields[i].Name;
            if (n == SaveSchemaNames.TransferredItemKey) idxTransferred = i;
            else if (n == SaveSchemaNames.IsNewMark) idxIsNewMark = i;
        }
        var sourceIsNewMarkPresent = idxIsNewMark >= 0 && template.Fields[idxIsNewMark].Present;

        var (maxSlot, maxItemNo) = ScanItemListMaxes(items);
        var newSlotNo = (ushort)Math.Min(maxSlot + 1, ushort.MaxValue);
        // _itemNo is unique across the whole inventory block.
        var newItemNo = Math.Max(maxItemNo, MaxItemNoIn(invDetails)) + 1;
        const ulong newStackCount = 1UL;

        var blockIdx = invBlock.Index;
        var itemListFieldIdx = itemListField.FieldIndex;
        // Path to the container element that owns _itemList.
        var listPath = new[]
        {
            new PathStep((uint)invListField.FieldIndex, (uint)containerIdx),
        };
        const int dstIdx = 0;
        // Where the clone lands once inserted at index 0.
        var clonePath = new[]
        {
            new PathStep((uint)invListField.FieldIndex, (uint)containerIdx),
            new PathStep((uint)itemListFieldIdx, (uint)dstIdx),
        };

        List<ScalarBatchOp> batchOps;
        try
        {
            batchOps =
            [
                new(blockIdx, clonePath, idxItemKey,    SaveFieldValues.EncodeLike(template, idxItemKey, itemKey)),
                new(blockIdx, clonePath, idxStackCount, SaveFieldValues.EncodeLike(template, idxStackCount, newStackCount)),
                new(blockIdx, clonePath, idxSlotNo,     SaveFieldValues.EncodeLike(template, idxSlotNo, newSlotNo)),
                new(blockIdx, clonePath, idxItemNo,     SaveFieldValues.EncodeLike(template, idxItemNo, newItemNo)),
            ];
            if (idxTransferred >= 0 && template.Fields[idxTransferred].Present)
            {
                batchOps.Add(new ScalarBatchOp(blockIdx, clonePath, idxTransferred,
                    SaveFieldValues.EncodeLike(template, idxTransferred, ContributionService.TransferredItemKey(itemKey))));
            }
        }
        catch (InvalidOperationException ex)
        {
            return (false, ex.Message);
        }

        var (error, markWarning) = await Task.Run(() =>
            CloneAndPatchItem(blockIdx, listPath, itemListFieldIdx, sourceIndex: 0, dstIdx, clonePath, batchOps,
                idxIsNewMark, newMarkWasAbsent: !sourceIsNewMarkPresent));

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

        if (error is not null)
        {
            return (false, $"Grant failed: {error.Message} (code {error.ErrorCode}).");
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
            UiText.Format("MountGrantDone", "Granted {0} (slot {1}, itemNo {2}).", name, newSlotNo, newItemNo)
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

    /// <summary>
    /// Locate field indices of <c>_itemKey</c>, <c>_stackCount</c>,
    /// <c>_slotNo</c>, and <c>_itemNo</c> on an <c>ItemSaveData</c>
    /// element. All four must be present in the source's field list
    /// (their presence bits don't have to be set — the field indices
    /// are schema-stable). Returns <c>false</c> if any is missing.
    /// </summary>
    private static bool TryFindItemSaveDataFieldIndices(
        BlockDetails source,
        out int itemKey,
        out int stackCount,
        out int slotNo,
        out int itemNo)
    {
        itemKey = -1;
        stackCount = -1;
        slotNo = -1;
        itemNo = -1;
        for (var i = 0; i < source.Fields.Count; i++)
        {
            var f = source.Fields[i];
            switch (f.Name)
            {
                case SaveSchemaNames.ItemKey:    itemKey    = i; break;
                case SaveSchemaNames.StackCount: stackCount = i; break;
                case SaveSchemaNames.SlotNo:     slotNo     = i; break;
                case SaveSchemaNames.ItemNo:     itemNo     = i; break;
            }
        }
        return itemKey >= 0 && stackCount >= 0 && slotNo >= 0 && itemNo >= 0;
    }

    /// <summary>
    /// Clone the template item at <paramref name="sourceIndex"/> to
    /// <paramref name="dstIdx"/> and patch its identity fields, as one
    /// deferred batch: a failure rolls the clone back too, so no duplicate
    /// of the template (same <c>_itemNo</c>, which the game rejects) is
    /// left behind. The "new item" mark is set after the commit, and its
    /// failure is only a warning. Returns the error, if any, and the warning
    /// text to append to the status.
    /// </summary>
    private (CrimsonSaveException? Error, string Warning) CloneAndPatchItem(
        int blockIdx, PathStep[] listPath, int listFieldIdx, int sourceIndex, int dstIdx,
        PathStep[] clonePath, List<ScalarBatchOp> identityOps, int idxIsNewMark, bool newMarkWasAbsent)
    {
        try
        {
            loader.RunDeferred(() =>
            {
                loader.ListCloneElement(blockIdx, listPath, listFieldIdx, sourceIndex, dstIdx);
                loader.SetScalarFieldsBatch(identityOps);
            });
        }
        catch (CrimsonSaveException ex)
        {
            return (ex, string.Empty);
        }
        if (idxIsNewMark < 0)
        {
            return (null, string.Empty);
        }
        try
        {
            byte[] mark = [0x01];
            if (newMarkWasAbsent)
            {
                loader.SetScalarFieldPresent(blockIdx, clonePath, idxIsNewMark, makePresent: true, mark);
            }
            else
            {
                loader.SetScalarField(blockIdx, clonePath, idxIsNewMark, mark);
            }
            return (null, string.Empty);
        }
        catch (CrimsonSaveException ex)
        {
            return (null, " " + UiText.Format("AddItemNewMarkFailed",
                "(The item is added, but its \"new\" mark could not be set: {0}.)", ex.Message));
        }
    }

    /// <summary>The largest <c>_itemNo</c> anywhere in <paramref name="block"/>, or 0.</summary>
    private static ulong MaxItemNoIn(BlockDetails block)
    {
        ulong max = 0;
        var stack = new Stack<BlockDetails>();
        stack.Push(block);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            foreach (var f in node.Fields)
            {
                if (f.Name == SaveSchemaNames.ItemNo && f.Present && SaveFieldValues.TryParseUInt(f.Value, out var n))
                {
                    max = Math.Max(max, n);
                }
                if (f.Elements is { } els)
                {
                    foreach (var e in els)
                    {
                        stack.Push(e);
                    }
                }
            }
        }
        return max;
    }

    /// <summary>
    /// Walk every element in the parent list and return
    /// <c>(maxSlotNo, maxItemNo)</c>, parsing each element's
    /// pre-formatted scalar value strings. Used to pick collision-free
    /// values for a newly-cloned element. Missing / unparseable
    /// fields are treated as 0 — the worst case is a redundant +1 on
    /// the already-existing maximum.
    /// </summary>
    private static (ulong MaxSlotNo, ulong MaxItemNo) ScanItemListMaxes(
        IReadOnlyList<BlockDetails> elements)
    {
        ulong maxSlot = 0;
        ulong maxItemNo = 0;
        foreach (var el in elements)
        {
            foreach (var f in el.Fields)
            {
                if (!f.Present)
                {
                    continue;
                }
                if (f.Name == SaveSchemaNames.SlotNo && SaveFieldValues.TryParseUInt(f.Value, out var slot) && slot > maxSlot)
                {
                    maxSlot = slot;
                }
                else if (f.Name == SaveSchemaNames.ItemNo && SaveFieldValues.TryParseUInt(f.Value, out var itemNo) && itemNo > maxItemNo)
                {
                    maxItemNo = itemNo;
                }
            }
        }
        return (maxSlot, maxItemNo);
    }
}
