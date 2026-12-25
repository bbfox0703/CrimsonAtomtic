using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// "Fill stacks" on a container row, and where the bulk cap applies: a bulk
/// fill stops a currency-like item at 9,999,999, the one-item fill does not.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class ContainerStackFillTests(GameDataFixture game)
{
    /// <summary>The cap the confirmation names.</summary>
    private const ulong BulkCap = 9_999_999;

    private sealed class Harness(ScratchSave save, NativeSaveLoader native, FaultInjectingLoader loader,
        MainWindowViewModel vm) : IDisposable
    {
        public ScratchSave Save { get; } = save;

        public FaultInjectingLoader Loader { get; } = loader;

        public MainWindowViewModel Vm { get; } = vm;

        /// <summary>
        /// Two items of the bag the tests fill. Neither the bag nor the items are
        /// the first of their list, so a wrong index in the path shows.
        /// </summary>
        public InventoryItemRecord First { get; private set; }

        public InventoryItemRecord Second { get; private set; }

        /// <summary>An item of another bag.</summary>
        public InventoryItemRecord Elsewhere { get; private set; }

        public void PickItems()
        {
            var bags = Loader.ListInventoryItems(out _).Where(r => r.StackCount > 0)
                .GroupBy(r => (r.BlockIndex, r.InventoryElementIndex)).ToList();
            var bag = bags.First(g => g.Key.InventoryElementIndex > 0 && g.Count() >= 3);
            First = bag.ElementAt(1);
            Second = bag.ElementAt(2);
            Elsewhere = bags.First(g => g.Key != bag.Key).First();
        }

        public void Become(InventoryItemRecord item, uint itemKey, ulong count)
        {
            var top = Loader.LoadBlockDetails(Save.Path, (int)item.BlockIndex);
            var bags = LiveEdit.Field(top, SaveSchemaNames.InventoryList);
            var items = LiveEdit.Field(bags.Elements![(int)item.InventoryElementIndex], SaveSchemaNames.ItemList);
            PathStep[] path =
            [
                new((uint)bags.FieldIndex, item.InventoryElementIndex),
                new((uint)items.FieldIndex, item.ItemElementIndex),
            ];
            var block = items.Elements![(int)item.ItemElementIndex];
            foreach (var (name, value) in new[] { (SaveSchemaNames.ItemKey, (long)itemKey), (SaveSchemaNames.StackCount, (long)count) })
            {
                var field = LiveEdit.Field(block, name);
                Loader.SetScalarField((int)item.BlockIndex, path, field.FieldIndex, LiveEdit.EncodeLike(field, value));
            }
        }

        public ulong Stack(InventoryItemRecord item) =>
            Loader.ListInventoryItems(out _).Single(r => r.BlockIndex == item.BlockIndex
                && r.InventoryElementIndex == item.InventoryElementIndex
                && r.ItemElementIndex == item.ItemElementIndex).StackCount;

        /// <summary>Each bag's contents, in list order.</summary>
        public List<string> Bags() =>
            LiveEdit.Field(Loader.LoadBlockDetails(Save.Path, (int)First.BlockIndex), SaveSchemaNames.InventoryList)
                .Elements!.Select(LiveEdit.Dump).ToList();

        /// <summary>Open the list of containers and press the button of the one holding <see cref="First"/>.</summary>
        public async Task FillContainerAsync()
        {
            await Vm.NavigateToInventoryItemAsync(First);
            Vm.NavigateToDepthCommand.Execute(1);
            var row = Vm.VisibleElements[(int)First.InventoryElementIndex];
            Assert.True(row.IsContainerFillCandidate, "the bag's row offers no container fill");
            await Vm.BulkFillItemListMaxStackCommand.ExecuteAsync(row);
        }

        public async Task FillRowAsync(InventoryItemRecord item)
        {
            await Vm.NavigateToInventoryItemAsync(item);
            Vm.NavigateToDepthCommand.Execute(3);
            var row = Vm.VisibleElements[(int)item.ItemElementIndex];
            Assert.True(row.IsSingleFillCandidate, "the item's row offers no fill");
            await Vm.BulkFillItemListMaxStackCommand.ExecuteAsync(row);
        }

        public void Dispose()
        {
            native.Dispose();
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
        var native = new NativeSaveLoader();
        var loader = new FaultInjectingLoader(native);
        var vm = await LiveEdit.OpenMainAsync(loader, localization, save);
        vm.ConfirmRequested = (_, _) => Task.FromResult(true);
        var h = new Harness(save, native, loader, vm);
        h.PickItems();
        return h;
    }

    /// <summary>An item whose own maximum lies above the bulk cap.</summary>
    private (uint Key, ulong Max) HugeStackItem()
    {
        foreach (var key in LiveEdit.ItemKeys(game.Localization!))
        {
            if (game.Localization!.GetItemMaxStackCount(key) is { } max && max > BulkCap + 1 && max <= long.MaxValue)
            {
                return (key, max);
            }
        }
        Assert.Fail("no item stacks past the bulk cap");
        return default;
    }

    [Fact]
    public async Task FillContainer_StopsAtTheBulkCapAndLeavesALargerStackAlone()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var (huge, _) = HugeStackItem();
        h.Become(h.First, huge, 1);
        h.Become(h.Second, huge, BulkCap + 1);

        await h.FillContainerAsync();

        Assert.Equal(BulkCap, h.Stack(h.First));
        Assert.Equal(BulkCap + 1, h.Stack(h.Second));
        Assert.True(h.Vm.IsDirty);
        Assert.Equal(1, h.Vm.Journal.Count);
    }

    [Fact]
    public async Task FillAll_StopsAtTheBulkCapAndLeavesALargerStackAlone()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var (huge, _) = HugeStackItem();
        h.Become(h.First, huge, 1);
        h.Become(h.Second, huge, BulkCap + 1);

        await h.Vm.FillAllStacksAcrossInventoriesCommand.ExecuteAsync(null);

        Assert.Equal(BulkCap, h.Stack(h.First));
        Assert.Equal(BulkCap + 1, h.Stack(h.Second));
    }

    /// <summary>One item's own button is a deliberate click: no question, and up to the item's real maximum.</summary>
    [Fact]
    public async Task FillRow_GoesToTheRealMaximumWithoutAsking()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var (huge, max) = HugeStackItem();
        h.Become(h.First, huge, BulkCap + 1);
        var asked = 0;
        h.Vm.ConfirmRequested = (_, _) =>
        {
            asked++;
            return Task.FromResult(false);
        };

        await h.FillRowAsync(h.First);

        Assert.Equal(max, h.Stack(h.First));
        Assert.Equal(0, asked);
    }

    [Fact]
    public async Task FillContainer_LeavesTheOtherContainersAlone()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var (huge, _) = HugeStackItem();
        h.Become(h.First, huge, 1);
        h.Become(h.Elsewhere, huge, 1);
        var before = h.Bags();

        await h.FillContainerAsync();

        Assert.Equal(BulkCap, h.Stack(h.First));
        Assert.Equal(1ul, h.Stack(h.Elsewhere));
        var after = h.Bags();
        Assert.Equal([(int)h.First.InventoryElementIndex],
            Enumerable.Range(0, before.Count).Where(i => before[i] != after[i]));
    }

    [Fact]
    public async Task FillContainer_WritesNothingWhenDeclined()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        h.Become(h.First, HugeStackItem().Key, 1);
        var version = h.Loader.GetMutationVersion();
        var asked = 0;
        h.Vm.ConfirmRequested = (_, _) =>
        {
            asked++;
            return Task.FromResult(false);
        };

        await h.FillContainerAsync();

        Assert.Equal(1, asked);
        Assert.Equal(version, h.Loader.GetMutationVersion());
        Assert.Equal("Fill cancelled.", h.Vm.BulkOpStatus);
        Assert.Equal(0, h.Vm.Journal.Count);
    }

    /// <summary>
    /// The stacks are located before the question, and another window can move
    /// them while it is open.
    /// </summary>
    [Fact]
    public async Task FillContainer_IsRefusedWhenTheSaveChangedDuringTheConfirmation()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        h.Become(h.First, HugeStackItem().Key, 1);
        ulong version = 0;
        h.Vm.ConfirmRequested = (_, _) =>
        {
            LiveEdit.TouchElsewhere(h.Loader, h.Save.Path);
            version = h.Loader.GetMutationVersion();
            return Task.FromResult(true);
        };

        await h.FillContainerAsync();

        Assert.NotEqual(0ul, version);
        Assert.Equal(version, h.Loader.GetMutationVersion());
        Assert.Equal(1ul, h.Stack(h.First));
        Assert.Contains("nothing was filled", h.Vm.BulkOpStatus, StringComparison.Ordinal);
        Assert.Equal(0, h.Vm.Journal.Count);
    }

    [Fact]
    public async Task FillContainer_ThatFails_ChangesNothingAndReportsNoneFilled()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        h.Become(h.First, HugeStackItem().Key, 1);
        var before = h.Bags();
        h.Loader.Fail = c => c.Op == nameof(ISaveLoader.SetScalarFieldsBatch);

        await h.FillContainerAsync();

        Assert.Equal(1, h.Loader.Injected);
        Assert.Equal(before, h.Bags());
        Assert.False(h.Vm.IsDirty);
        Assert.Equal(0, h.Vm.Journal.Count);
        Assert.StartsWith("Failed after 0/", h.Vm.BulkOpStatus, StringComparison.Ordinal);
    }
}
