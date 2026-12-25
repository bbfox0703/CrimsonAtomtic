using System.Globalization;
using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// The main window's jumps to a buyback entry and to an item by its key. The
/// generic editor writes through the path a jump builds, so a wrong step
/// edits another entry.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class GoToNavigationTests(GameDataFixture game)
{
    private sealed class Harness(ScratchSave save, NativeSaveLoader loader, MainWindowViewModel vm) : IDisposable
    {
        public ScratchSave Save { get; } = save;

        public NativeSaveLoader Loader { get; } = loader;

        public MainWindowViewModel Vm { get; } = vm;

        /// <summary>Every shop of a block with its contents, in order.</summary>
        public IReadOnlyList<BlockDetails> Stores(NativeSaveLoader from, int block) =>
            LiveEdit.Field(from.LoadBlockDetails(Save.Path, block), SaveSchemaNames.StoreDataList).Elements!;

        public BlockDetails Item(InventoryItemRecord r)
        {
            var bags = LiveEdit.Field(Loader.LoadBlockDetails(Save.Path, (int)r.BlockIndex), SaveSchemaNames.InventoryList);
            return LiveEdit.Field(bags.Elements![(int)r.InventoryElementIndex], SaveSchemaNames.ItemList)
                .Elements![(int)r.ItemElementIndex];
        }

        public void Dispose()
        {
            Loader.Dispose();
            Save.Dispose();
        }
    }

    private async Task<Harness?> OpenAsync()
    {
        if (game.Localization is not { } localization || TestSaves.Newest() is not { } live)
        {
            return null;
        }
        var save = new ScratchSave(live);
        var loader = new NativeSaveLoader();
        return new Harness(save, loader, await LiveEdit.OpenMainAsync(loader, localization, save));
    }

    /// <summary>
    /// A buyback entry with others on both sides, in a store that is not the
    /// first: each index of its path has to be right to reach it.
    /// </summary>
    private VendorBuybackRow MiddleEntry(Harness h)
    {
        var buyback = VendorBuybackViewModel.TryCreate(
            h.Loader, game.Localization!, new ChangeJournal(), h.Save.Path, h.Vm.Summary!.Blocks);
        Assert.NotNull(buyback);
        var row = buyback.Items.GroupBy(r => (r.BlockIndex, r.StoreElementIdx))
            .Where(g => g.Count() >= 3 && g.Key.StoreElementIdx > 0)
            .SelectMany(g => g)
            .FirstOrDefault(r => r.BuybackElementIdx == 1);
        Assert.NotNull(row);
        return row;
    }

    private static IReadOnlyList<BlockDetails> Sold(BlockDetails store) =>
        LiveEdit.Field(store, SaveSchemaNames.StoreSoldItemDataList).Elements!;

    [Fact]
    public async Task BuybackJump_ShowsTheEntryAndEditsThatEntryAlone()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var row = MiddleEntry(h);
        var before = h.Stores(h.Loader, row.BlockIndex);
        var entry = Sold(before[(int)row.StoreElementIdx])[(int)row.BuybackElementIdx];

        await h.Vm.NavigateToVendorBuybackItemAsync(row.BlockIndex, row.StoreElementIdx, row.BuybackElementIdx);

        Assert.Equal(SaveSchemaNames.ItemSaveData, h.Vm.CurrentBlock?.ClassName);
        Assert.Equal(row.ItemKey, LiveEdit.Scalar(h.Vm.CurrentBlock!, SaveSchemaNames.ItemKey));
        Assert.Equal(row.BlockIndex, h.Vm.SelectedBlock?.Index);

        var count = LiveEdit.Scalar(entry, SaveSchemaNames.StackCount) + 1;
        var field = h.Vm.VisibleFields.Single(f => f.Name == SaveSchemaNames.StackCount);
        field.RawText = count.ToString(CultureInfo.InvariantCulture);
        await h.Vm.CommitFieldEditCommand.ExecuteAsync(field);
        Assert.Null(field.EditError);

        var (fresh, _) = LiveEdit.WriteAndReload(h.Loader, h.Save);
        using (fresh)
        {
            var after = h.Stores(fresh, row.BlockIndex);
            Assert.Equal(before.Count, after.Count);
            for (var s = 0; s < before.Count; s++)
            {
                if (s != row.StoreElementIdx)
                {
                    Assert.Equal(LiveEdit.Dump(before[s]), LiveEdit.Dump(after[s]));
                }
            }
            var (soldBefore, soldAfter) = (Sold(before[(int)row.StoreElementIdx]), Sold(after[(int)row.StoreElementIdx]));
            Assert.Equal(soldBefore.Count, soldAfter.Count);
            for (var i = 0; i < soldBefore.Count; i++)
            {
                if (i != row.BuybackElementIdx)
                {
                    Assert.Equal(LiveEdit.Dump(soldBefore[i]), LiveEdit.Dump(soldAfter[i]));
                }
            }
            var edited = soldAfter[(int)row.BuybackElementIdx];
            Assert.Equal([SaveSchemaNames.StackCount], LiveEdit.ChangedFields(entry, edited));
            Assert.Equal(count, LiveEdit.Scalar(edited, SaveSchemaNames.StackCount));
        }
    }

    /// <summary>The dialog's index can be out of date; the view stops at the shop the entry was in.</summary>
    [Fact]
    public async Task BuybackJump_ToAnEntryPastTheEnd_StopsAtTheStore()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var row = MiddleEntry(h);
        var store = h.Stores(h.Loader, row.BlockIndex)[(int)row.StoreElementIdx];

        await h.Vm.NavigateToVendorBuybackItemAsync(row.BlockIndex, row.StoreElementIdx, (uint)Sold(store).Count);

        Assert.NotNull(h.Vm.CurrentBlock);
        Assert.Equal(LiveEdit.Dump(store), LiveEdit.Dump(h.Vm.CurrentBlock));
    }

    [Fact]
    public async Task ItemByKey_GoesToTheFirstSlotHoldingIt()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        // Two slots that differ, or landing on either would look the same.
        var pair = h.Loader.ListInventoryItems(out _).GroupBy(r => r.ItemKey)
            .Select(g => g.Take(2).ToList())
            .FirstOrDefault(g => g.Count == 2 && LiveEdit.Dump(h.Item(g[0])) != LiveEdit.Dump(h.Item(g[1])));
        Assert.NotNull(pair);

        await h.Vm.NavigateToItemByKeyAsync(pair[0].ItemKey);

        Assert.NotNull(h.Vm.CurrentBlock);
        Assert.Equal(LiveEdit.Dump(h.Item(pair[0])), LiveEdit.Dump(h.Vm.CurrentBlock));
    }

    [Fact]
    public async Task ItemByKey_NotInTheSave_SaysSoAndKeepsTheView()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var items = h.Loader.ListInventoryItems(out _);
        await h.Vm.NavigateToInventoryItemAsync(items[0]);
        var shown = h.Vm.CurrentBlock;
        Assert.NotNull(shown);
        var held = items.Select(r => r.ItemKey).ToHashSet();
        var missing = LiveEdit.ItemKeys(game.Localization!).First(k => !held.Contains(k));

        await h.Vm.NavigateToItemByKeyAsync(missing);

        Assert.Contains(missing.ToString(CultureInfo.InvariantCulture), h.Vm.BulkOpStatus, StringComparison.Ordinal);
        Assert.Same(shown, h.Vm.CurrentBlock);
    }
}
