using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;

namespace CrimsonAtomtic.Ui.ViewModels;

/// <summary>
/// Jumping to an item, a buyback entry or a block from another window.
/// </summary>
public sealed partial class MainWindowViewModel
{
    /// <summary>
    /// Drives the Find Items dialog's per-row "Go" button: navigates
    /// the main window into the exact item slot identified by
    /// <paramref name="rec"/>, rebuilding the nav stack down through
    /// <c>InventorySaveData → _inventorylist[N] → _itemList[M] → item</c>
    /// so the user lands on the item-detail view with a clean Back
    /// trail (item → _itemList picker → container → _inventorylist
    /// picker → InventorySaveData → no-back).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Race control: the default <see cref="OnSelectedBlockChanged"/>
    /// fire-and-forget worker would push its own root frame and could
    /// land after our deeper push, wiping the target. The
    /// <see cref="_suppressBlockSelectionLoad"/> flag tells that
    /// handler to skip the work this one time; we then load the top
    /// block ourselves (awaited) and build the full stack
    /// synchronously.
    /// </para>
    /// <para>
    /// Best-effort silent on failure (block not found, schema drift
    /// breaks the field-name match, FFI throws): the navigator
    /// reports through <see cref="DetailsError"/> and bails — the
    /// dialog stays open so the user can pick another row.
    /// </para>
    /// </remarks>
    public async Task NavigateToInventoryItemAsync(InventoryItemRecord rec)
    {
        if (_loadedPath is null)
        {
            return;
        }
        // Locate the BlockSummary so we can highlight the row in the
        // BlocksDataGrid. Skip if the index drifted out from under us
        // (mutation between snapshot and click).
        BlockSummary? blockSummary = null;
        foreach (var b in _allBlocks)
        {
            if (b.Index == (int)rec.BlockIndex)
            {
                blockSummary = b;
                break;
            }
        }
        if (blockSummary is null)
        {
            DetailsError = UiText.Format("DetailsErrorBlockNotFound",
                "Block #{0} not found in current save.", rec.BlockIndex);
            return;
        }

        BlockDetails topDetails;
        ulong builtFrom;
        try
        {
            (topDetails, builtFrom) = await Task.Run(() =>
                ReadTopBlock(_loadedPath, (int)rec.BlockIndex)).ConfigureAwait(true);
        }
        catch (CrimsonSaveException ex)
        {
            DetailsError = ErrorText.Of(ex);
            return;
        }
        if (IsFromAnotherDocument(builtFrom))
        {
            return;
        }

        // Highlight the row without re-firing the default loader (we
        // already have the details and are about to push a deeper
        // stack than the default handler would).
        _suppressBlockSelectionLoad = true;
        try { SelectedBlock = blockSummary; }
        finally { _suppressBlockSelectionLoad = false; }

        // Build the stack from scratch: BlockFrame(top) → ElementsFrame(_inventorylist)
        // → BlockFrame(container) → ElementsFrame(_itemList) → BlockFrame(item).
        ClearNavigation();
        PushRootFrame(topDetails, builtFrom);

        var invListField = FindFieldByName(topDetails, SaveSchemaNames.InventoryList);
        if (invListField?.Elements is not { Count: > 0 } containers
            || rec.InventoryElementIndex >= (uint)containers.Count)
        {
            return; // Top frame only — user can drill manually from here.
        }
        PushFrame(new ElementsFrame(
            $"{invListField.Name}[{containers.Count}]",
            containers,
            Array.Empty<PathStep>(),
            (uint)invListField.FieldIndex));

        var container = containers[(int)rec.InventoryElementIndex];
        var path1 = new[] { new PathStep((uint)invListField.FieldIndex, rec.InventoryElementIndex) };
        PushFrame(new BlockFrame(
            $"{container.ClassName}[{rec.InventoryElementIndex}]", container, path1));

        var itemListField = FindFieldByName(container, SaveSchemaNames.ItemList);
        if (itemListField?.Elements is not { Count: > 0 } items
            || rec.ItemElementIndex >= (uint)items.Count)
        {
            return; // Container frame is the deepest — leave the user there.
        }
        PushFrame(new ElementsFrame(
            $"{itemListField.Name}[{items.Count}]",
            items,
            path1,
            (uint)itemListField.FieldIndex));

        var item = items[(int)rec.ItemElementIndex];
        var path2 = new[]
        {
            new PathStep((uint)invListField.FieldIndex, rec.InventoryElementIndex),
            new PathStep((uint)itemListField.FieldIndex, rec.ItemElementIndex),
        };
        PushFrame(new BlockFrame(
            $"{item.ClassName}[{rec.ItemElementIndex}]", item, path2));
    }

    /// <summary>
    /// Drives the Browse Items dialog's "Go to item in save" button:
    /// scans the loaded save's inventory for the FIRST slot whose
    /// <c>_itemKey</c> matches <paramref name="itemKey"/> and navigates
    /// to it via <see cref="NavigateToInventoryItemAsync"/>. Browse Items
    /// lists the whole iteminfo catalog (not just owned items), so an
    /// item the player doesn't hold has no slot to jump to — that case
    /// reports through <see cref="BulkOpStatus"/> and leaves the current
    /// view untouched. Best-effort silent if no save is loaded or the
    /// inventory listing FFI throws.
    /// </summary>
    public async Task NavigateToItemByKeyAsync(uint itemKey)
    {
        if (_loadedPath is null)
        {
            return;
        }
        InventoryItemRecord? match = null;
        try
        {
            foreach (var rec in loader.ListInventoryItems(out _))
            {
                if (rec.ItemKey == itemKey)
                {
                    match = rec;
                    break;
                }
            }
        }
        catch (InvalidOperationException)
        {
            // Save unloaded under us — nothing to navigate to.
            return;
        }
        if (match is not { } found)
        {
            BulkOpStatus = string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                UiText.Find("ItemPickerGotoNotFound")
                    ?? "Item {0} isn't in the loaded save.",
                itemKey);
            return;
        }
        await NavigateToInventoryItemAsync(found);
    }

    /// <summary>
    /// Drives the Vendor Buyback dialog's per-row "Jump" button:
    /// builds the nav stack down through
    /// <c>StoreSaveData → _storeDataList[storeIdx] → _storeSoldItemDataList[itemIdx]</c>
    /// so the user lands on the buyback item's <c>ItemSaveData</c>
    /// detail view. The generic block editor there handles stack /
    /// endurance / sockets / dye edits — same schema as inventory
    /// items, so no dialog-local editor is needed.
    /// </summary>
    /// <remarks>
    /// Mirrors <see cref="NavigateToInventoryItemAsync"/>'s race
    /// control (<see cref="_suppressBlockSelectionLoad"/>). On any
    /// drift between the Buyback dialog's cached indices and the
    /// current save state (e.g. an in-flight remove shifted the
    /// element list), the navigator silently stops at the deepest
    /// frame it can build — caller can drill manually from there.
    /// </remarks>
    public async Task NavigateToVendorBuybackItemAsync(
        int blockIndex, uint storeElementIdx, uint buybackElementIdx)
    {
        if (_loadedPath is null)
        {
            return;
        }
        BlockSummary? blockSummary = null;
        foreach (var b in _allBlocks)
        {
            if (b.Index == blockIndex)
            {
                blockSummary = b;
                break;
            }
        }
        if (blockSummary is null)
        {
            DetailsError = UiText.Format("DetailsErrorBlockNotFound",
                "Block #{0} not found in current save.", blockIndex);
            return;
        }

        BlockDetails topDetails;
        ulong builtFrom;
        try
        {
            (topDetails, builtFrom) = await Task.Run(() =>
                ReadTopBlock(_loadedPath, blockIndex)).ConfigureAwait(true);
        }
        catch (CrimsonSaveException ex)
        {
            DetailsError = ErrorText.Of(ex);
            return;
        }
        if (IsFromAnotherDocument(builtFrom))
        {
            return;
        }

        _suppressBlockSelectionLoad = true;
        try { SelectedBlock = blockSummary; }
        finally { _suppressBlockSelectionLoad = false; }

        ClearNavigation();
        PushRootFrame(topDetails, builtFrom);

        // _storeDataList: object_list of StoreDataSaveData under StoreSaveData.
        var storeListField = FindFieldByName(topDetails, SaveSchemaNames.StoreDataList);
        if (storeListField?.Elements is not { Count: > 0 } stores
            || storeElementIdx >= (uint)stores.Count)
        {
            return;
        }
        PushFrame(new ElementsFrame(
            $"{storeListField.Name}[{stores.Count}]",
            stores,
            Array.Empty<PathStep>(),
            (uint)storeListField.FieldIndex));

        var storeBlock = stores[(int)storeElementIdx];
        var path1 = new[] { new PathStep((uint)storeListField.FieldIndex, storeElementIdx) };
        PushFrame(new BlockFrame(
            $"{storeBlock.ClassName}[{storeElementIdx}]", storeBlock, path1));

        // _storeSoldItemDataList: object_list of ItemSaveData under StoreDataSaveData.
        var buybackListField = FindFieldByName(storeBlock, SaveSchemaNames.StoreSoldItemDataList);
        if (buybackListField?.Elements is not { Count: > 0 } items
            || buybackElementIdx >= (uint)items.Count)
        {
            return;
        }
        PushFrame(new ElementsFrame(
            $"{buybackListField.Name}[{items.Count}]",
            items,
            path1,
            (uint)buybackListField.FieldIndex));

        var item = items[(int)buybackElementIdx];
        var path2 = new[]
        {
            new PathStep((uint)storeListField.FieldIndex, storeElementIdx),
            new PathStep((uint)buybackListField.FieldIndex, buybackElementIdx),
        };
        PushFrame(new BlockFrame(
            $"{item.ClassName}[{buybackElementIdx}]", item, path2));
    }

    /// <summary>
    /// Navigate the main window's block tree to a single top-level
    /// block — no descent into specific elements or fields. Used by
    /// the Character Refs Browser's per-row Jump button: the user
    /// drills manually from the landed-on top frame to the specific
    /// CharacterKey field, since the flat-list ABI doesn't carry
    /// field-level descent paths.
    /// </summary>
    /// <remarks>
    /// Mirrors the BEGINNING of <see cref="NavigateToInventoryItemAsync"/>
    /// (race control + nav-stack clear + one BlockFrame push). Best-
    /// effort silent on failure — block index not found / FFI throws
    /// surfaces through <see cref="DetailsError"/> and bails.
    /// </remarks>
    public async Task NavigateToTopLevelBlockAsync(int blockIndex)
    {
        if (_loadedPath is null)
        {
            return;
        }
        BlockSummary? blockSummary = null;
        foreach (var b in _allBlocks)
        {
            if (b.Index == blockIndex)
            {
                blockSummary = b;
                break;
            }
        }
        if (blockSummary is null)
        {
            DetailsError = UiText.Format("DetailsErrorBlockNotFound",
                "Block #{0} not found in current save.", blockIndex);
            return;
        }

        BlockDetails topDetails;
        ulong builtFrom;
        try
        {
            (topDetails, builtFrom) = await Task.Run(() =>
                ReadTopBlock(_loadedPath, blockIndex)).ConfigureAwait(true);
        }
        catch (CrimsonSaveException ex)
        {
            DetailsError = ErrorText.Of(ex);
            return;
        }
        if (IsFromAnotherDocument(builtFrom))
        {
            return;
        }

        _suppressBlockSelectionLoad = true;
        try { SelectedBlock = blockSummary; }
        finally { _suppressBlockSelectionLoad = false; }

        ClearNavigation();
        PushRootFrame(topDetails, builtFrom);
    }

    /// <summary>Whether another save was opened since a block was read at <paramref name="builtFrom"/>.</summary>
    private bool IsFromAnotherDocument(ulong builtFrom) => builtFrom >> 48 != _documentNumber;

    private static DecodedFieldRow? FindFieldByName(BlockDetails block, string name)
    {
        foreach (var f in block.Fields)
        {
            if (string.Equals(f.Name, name, StringComparison.Ordinal))
            {
                return f;
            }
        }
        return null;
    }
}
