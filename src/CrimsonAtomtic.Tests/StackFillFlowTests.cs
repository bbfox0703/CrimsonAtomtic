using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Fill stacks on a copy of a live save: which item's iteminfo flags reach
/// <see cref="MainWindowViewModel.TryComputeTargetStack(ulong, ulong, bool, out ulong)"/>
/// and what lands in the save. <see cref="StackFillCapTests"/> pins the
/// arithmetic.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class StackFillFlowTests(GameDataFixture game)
{
    private sealed class Harness(ScratchSave save, NativeSaveLoader native, FaultInjectingLoader loader,
        MainWindowViewModel vm) : IDisposable
    {
        public ScratchSave Save { get; } = save;

        public FaultInjectingLoader Loader { get; } = loader;

        public MainWindowViewModel Vm { get; } = vm;

        public IReadOnlyList<InventoryItemRecord> Items() => Loader.ListInventoryItems(out _);

        /// <summary>Turn an inventory item into <paramref name="itemKey"/> × <paramref name="count"/>.</summary>
        public void Become(InventoryItemRecord item, uint itemKey, ulong count)
        {
            var (path, block) = Locate(item);
            foreach (var (name, value) in new[] { (SaveSchemaNames.ItemKey, (long)itemKey), (SaveSchemaNames.StackCount, (long)count) })
            {
                var field = LiveEdit.Field(block, name);
                Loader.SetScalarField((int)item.BlockIndex, path, field.FieldIndex, LiveEdit.EncodeLike(field, value));
            }
        }

        public ulong Stack(InventoryItemRecord item) =>
            Items().Single(r => r.BlockIndex == item.BlockIndex && r.InventoryElementIndex == item.InventoryElementIndex
                                && r.ItemElementIndex == item.ItemElementIndex).StackCount;

        private (PathStep[] Path, BlockDetails Block) Locate(InventoryItemRecord item)
        {
            var top = Loader.LoadBlockDetails(Save.Path, (int)item.BlockIndex);
            var bags = LiveEdit.Field(top, SaveSchemaNames.InventoryList);
            var items = LiveEdit.Field(bags.Elements![(int)item.InventoryElementIndex], SaveSchemaNames.ItemList);
            PathStep[] path =
            [
                new((uint)bags.FieldIndex, item.InventoryElementIndex),
                new((uint)items.FieldIndex, item.ItemElementIndex),
            ];
            return (path, items.Elements![(int)item.ItemElementIndex]);
        }

        public void Dispose()
        {
            native.Dispose();
            Save.Dispose();
        }
    }

    private async Task<Harness?> OpenAsync()
    {
        if (game.Localization is not { } localization || LiveSaves.Newest() is not { } live)
        {
            return null;
        }
        var save = new ScratchSave(live);
        var native = new NativeSaveLoader();
        var loader = new FaultInjectingLoader(native);
        var vm = await LiveEdit.OpenMainAsync(loader, localization, save);
        vm.ConfirmRequested = (_, _) => Task.FromResult(true);
        return new Harness(save, native, loader, vm);
    }

    /// <summary>An item stacking to 2–100 that has, or has not, the cap flag.</summary>
    private (uint Key, ulong Max) SmallStackItem(bool capped)
    {
        foreach (var key in LiveEdit.ItemKeys(game.Localization!))
        {
            if (game.Localization!.LookupItemInfoSummary(key) is { } s
                && (s.Flags & ItemInfoFlags.ApplyMaxStackCap) != 0 == capped
                && game.Localization.GetItemMaxStackCount(key) is { } max and >= 2 and <= 100)
            {
                return (key, max);
            }
        }
        Assert.Fail($"no item stacks to 2-100 with ApplyMaxStackCap {capped}");
        return default;
    }

    /// <summary>
    /// The game clamps a stack of an item flagged <c>ApplyMaxStackCap</c> to
    /// its maximum. Fill takes such a stack up to the maximum and leaves one
    /// past it alone; an unflagged item past its maximum is rounded up to the
    /// next full stack.
    /// </summary>
    [Fact]
    public async Task FillAll_RoundsUpPastTheMaximumUnlessTheItemIsCapped()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var (capped, cappedMax) = SmallStackItem(capped: true);
        var (free, freeMax) = SmallStackItem(capped: false);
        var items = h.Items().Where(r => r.StackCount > 0).Take(3).ToList();
        h.Become(items[0], capped, cappedMax + 1);
        h.Become(items[1], capped, 1);
        h.Become(items[2], free, freeMax + 1);

        await h.Vm.FillAllStacksAcrossInventoriesCommand.ExecuteAsync(null);

        Assert.Equal(cappedMax + 1, h.Stack(items[0]));
        Assert.Equal(cappedMax, h.Stack(items[1]));
        Assert.Equal(freeMax * 2, h.Stack(items[2]));
        Assert.True(h.Vm.IsDirty);
        Assert.Equal(1, h.Vm.Journal.Count);

        // Every stack is at its target, so a second run finds nothing to do.
        var version = h.Loader.GetMutationVersion();
        await h.Vm.FillAllStacksAcrossInventoriesCommand.ExecuteAsync(null);
        Assert.Equal(version, h.Loader.GetMutationVersion());
        Assert.Equal(1, h.Vm.Journal.Count);
    }

    /// <summary>The per-row Fill reads the same flag.</summary>
    [Fact]
    public async Task FillRow_LeavesACappedStackPastItsMaximumAlone()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var (capped, max) = SmallStackItem(capped: true);
        var item = h.Items().First(r => r.StackCount > 0);
        h.Become(item, capped, max + 1);
        await h.Vm.NavigateToInventoryItemAsync(item);
        h.Vm.NavigateToDepthCommand.Execute(3);
        var version = h.Loader.GetMutationVersion();

        await h.Vm.BulkFillItemListMaxStackCommand.ExecuteAsync(h.Vm.VisibleElements[(int)item.ItemElementIndex]);

        Assert.Equal(max + 1, h.Stack(item));
        Assert.Equal(version, h.Loader.GetMutationVersion());

        h.Become(item, capped, 1);
        await h.Vm.NavigateToInventoryItemAsync(item);
        h.Vm.NavigateToDepthCommand.Execute(3);
        await h.Vm.BulkFillItemListMaxStackCommand.ExecuteAsync(h.Vm.VisibleElements[(int)item.ItemElementIndex]);
        Assert.Equal(max, h.Stack(item));
    }

    /// <summary>
    /// The targets are found before the confirmation, which another tool
    /// window can edit behind; their positions may be wrong by then.
    /// </summary>
    [Fact]
    public async Task FillAll_IsRefusedWhenTheSaveChangedDuringTheConfirmation()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var (free, _) = SmallStackItem(capped: false);
        var item = h.Items().First(r => r.StackCount > 0);
        h.Become(item, free, 1);
        ulong version = 0;
        h.Vm.ConfirmRequested = (_, _) =>
        {
            LiveEdit.TouchElsewhere(h.Loader, h.Save.Path);
            version = h.Loader.GetMutationVersion();
            return Task.FromResult(true);
        };

        await h.Vm.FillAllStacksAcrossInventoriesCommand.ExecuteAsync(null);

        Assert.NotEqual(0ul, version);
        Assert.Equal(version, h.Loader.GetMutationVersion());
        Assert.Equal(1ul, h.Stack(item));
        Assert.Equal(0, h.Vm.Journal.Count);
    }

    [Fact]
    public async Task FillAll_WritesNothingWhenDeclined()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var (free, _) = SmallStackItem(capped: false);
        var item = h.Items().First(r => r.StackCount > 0);
        h.Become(item, free, 1);
        h.Vm.ConfirmRequested = (_, _) => Task.FromResult(false);
        var version = h.Loader.GetMutationVersion();

        await h.Vm.FillAllStacksAcrossInventoriesCommand.ExecuteAsync(null);

        Assert.Equal(version, h.Loader.GetMutationVersion());
    }
}
