using System.Globalization;
using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Add Item (into the bag on screen) and Grant (into a container by key) on a
/// copy of a test save. Both clone an existing item and patch its identity in
/// one batch: the result has to be a new item of its own, and a failure must
/// not leave the clone, whose <c>_itemNo</c> and <c>_slotNo</c> are the
/// template's and crash the game on load.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class AddItemTests(GameDataFixture game)
{
    private sealed class Harness(ScratchSave save, NativeSaveLoader native, FaultInjectingLoader loader,
        MainWindowViewModel vm, InventoryItemRecord template) : IDisposable
    {
        public ScratchSave Save { get; } = save;

        public FaultInjectingLoader Loader { get; } = loader;

        public MainWindowViewModel Vm { get; } = vm;

        /// <summary>The first item of the bag on screen.</summary>
        public InventoryItemRecord Template { get; } = template;

        public int Block => (int)Template.BlockIndex;

        public IReadOnlyList<BlockDetails> Bag() => Bag(Loader);

        public IReadOnlyList<BlockDetails> Bag(ISaveLoader loader)
        {
            var top = loader.LoadBlockDetails(Save.Path, Block);
            var bag = LiveEdit.Field(top, SaveSchemaNames.InventoryList).Elements![(int)Template.InventoryElementIndex];
            return LiveEdit.Field(bag, SaveSchemaNames.ItemList).Elements!;
        }

        public string DumpInventory() => LiveEdit.Dump(Loader.LoadBlockDetails(Save.Path, Block));

        public void Dispose()
        {
            native.Dispose();
            Save.Dispose();
        }
    }

    /// <summary>
    /// The newest save opened in a main view-model, with the item picker's
    /// usual target on screen: a bag of at least three items whose first one
    /// carries every field an add patches, and whose highest <c>_itemNo</c> is
    /// below another bag's. Null skips.
    /// </summary>
    private async Task<Harness?> OpenBagAsync()
    {
        if (game.Localization is not { } localization || TestSaves.Newest() is not { } live)
        {
            return null;
        }
        var save = new ScratchSave(live);
        var native = new NativeSaveLoader();
        var loader = new FaultInjectingLoader(native);
        var vm = await LiveEdit.OpenMainAsync(loader, localization, save);
        var items = loader.ListInventoryItems(out _);
        var highest = items.Max(r => r.ItemNo);
        var template = items
            .GroupBy(r => (r.BlockIndex, r.InventoryElementIndex))
            .Where(g => g.Count() >= 3 && g.Max(r => r.ItemNo) < highest)
            .Select(g => g.First(r => r.ItemElementIndex == 0))
            .First(r => r is { StackCount: > 0, TransferredItemKey: not 0 });
        await vm.NavigateToInventoryItemAsync(template);
        // The frame above the item: the bag's item list.
        vm.NavigateToDepthCommand.Execute(3);
        Assert.True(vm.IsShowingElements);
        return new Harness(save, native, loader, vm, template);
    }

    /// <summary>An item key the bag does not hold; its knowledge is irrelevant here.</summary>
    private uint NewItemKey(Harness h, Func<ItemInfoSummary, bool> wanted)
    {
        var held = h.Bag().Select(i => (uint)LiveEdit.Scalar(i, SaveSchemaNames.ItemKey)).ToHashSet();
        return LiveEdit.ItemKeys(game.Localization!)
            .First(k => !held.Contains(k) && game.Localization!.LookupItemInfoSummary(k) is { } s && wanted(s));
    }

    private uint NewItemKey(Harness h) => NewItemKey(h, s => s.KnowledgeInfo == 0);

    private static List<long> ItemNos(BlockDetails inventory) =>
        LiveEdit.Field(inventory, SaveSchemaNames.InventoryList).Elements!
            .SelectMany(b => LiveEdit.Field(b, SaveSchemaNames.ItemList).Elements ?? [])
            .Select(i => LiveEdit.Field(i, SaveSchemaNames.ItemNo))
            .Where(f => f.Present)
            .Select(LiveEdit.Scalar)
            .ToList();

    private static void AssertFreshItem(BlockDetails item, uint itemKey, IReadOnlyList<BlockDetails> bagBefore)
    {
        Assert.Equal(itemKey, LiveEdit.Scalar(item, SaveSchemaNames.ItemKey));
        Assert.Equal(1, LiveEdit.Scalar(item, SaveSchemaNames.StackCount));
        Assert.Equal(1, LiveEdit.Scalar(item, SaveSchemaNames.IsNewMark));
        Assert.DoesNotContain(LiveEdit.Scalar(item, SaveSchemaNames.SlotNo),
            bagBefore.Select(i => LiveEdit.FieldOrNull(i, SaveSchemaNames.SlotNo))
                .Where(f => f is { Present: true }).Select(f => LiveEdit.Scalar(f!)));
        if (LiveEdit.FieldOrNull(item, SaveSchemaNames.TransferredItemKey) is { Present: true } transferred)
        {
            Assert.Equal(ItemClone.TransferredItemKey(itemKey), (ulong)LiveEdit.Scalar(transferred));
        }
    }

    [Fact]
    public async Task AddItem_MakesANewItemOfItsOwnAndTouchesNoOther()
    {
        using var h = await OpenBagAsync();
        if (h is null) return;
        var before = h.Bag();
        var key = NewItemKey(h);

        await h.Vm.AddItemToCurrentListAsync(key);

        Assert.True(h.Vm.IsDirty, h.Vm.BulkOpStatus);
        Assert.Equal(1, h.Vm.Journal.Count);
        Assert.Equal(before.Count + 1, h.Vm.VisibleElements.Count);
        var (fresh, _) = LiveEdit.WriteAndReload(h.Loader, h.Save);
        using (fresh)
        {
            var after = h.Bag(fresh);
            Assert.Equal(before.Select(LiveEdit.Dump), after.Skip(1).Select(LiveEdit.Dump));
            AssertFreshItem(after[0], key, before);
            var nos = ItemNos(fresh.LoadBlockDetails(h.Save.Path, h.Block));
            var added = LiveEdit.Scalar(after[0], SaveSchemaNames.ItemNo);
            Assert.Single(nos, added);
            Assert.Equal(nos.Max(), added);
        }
    }

    /// <summary>
    /// The selected row is the template, so its shape (which optional fields
    /// are present) is what the new item has.
    /// </summary>
    [Fact]
    public async Task AddItem_ClonesTheSelectedRow()
    {
        using var h = await OpenBagAsync();
        if (h is null) return;
        var before = h.Bag();
        static string Shape(BlockDetails i) => string.Join(',', i.Fields.Where(f => f.Present).Select(f => f.Name));
        var index = Enumerable.Range(1, before.Count - 1)
            .First(i => Shape(before[i]) != Shape(before[0]) || i == before.Count - 1);
        h.Vm.SelectedElement = h.Vm.VisibleElements[index];

        await h.Vm.AddItemToCurrentListAsync(NewItemKey(h));

        var after = h.Bag();
        Assert.Equal(before.Count + 1, after.Count);
        var expected = Shape(before[index]).Split(',').ToHashSet();
        expected.Add(SaveSchemaNames.IsNewMark);
        Assert.Equal(expected.Order(), Shape(after[0]).Split(',').Order());
    }

    [Fact]
    public async Task AddItem_Twice_GivesTwoDifferentItems()
    {
        using var h = await OpenBagAsync();
        if (h is null) return;
        var before = h.Bag().Count;
        var key = NewItemKey(h);

        await h.Vm.AddItemToCurrentListAsync(key);
        await h.Vm.AddItemToCurrentListAsync(key);

        var bag = h.Bag();
        Assert.Equal(before + 2, bag.Count);
        Assert.NotEqual(LiveEdit.Scalar(bag[0], SaveSchemaNames.ItemNo), LiveEdit.Scalar(bag[1], SaveSchemaNames.ItemNo));
        Assert.NotEqual(LiveEdit.Scalar(bag[0], SaveSchemaNames.SlotNo), LiveEdit.Scalar(bag[1], SaveSchemaNames.SlotNo));
    }

    [Theory]
    [InlineData(nameof(ISaveLoader.ListCloneElement))]
    [InlineData(nameof(ISaveLoader.SetScalarFieldsBatch))]
    [InlineData(FaultInjectingLoader.Commit)]
    public async Task AddItem_ThatFails_LeavesNoDuplicateAndNoTrace(string failingOp)
    {
        using var h = await OpenBagAsync();
        if (h is null) return;
        var before = h.DumpInventory();
        var count = h.Bag().Count;
        var key = NewItemKey(h);
        h.Loader.Fail = c => c.Op == failingOp && c.Ordinal == 1;

        await h.Vm.AddItemToCurrentListAsync(key);

        Assert.Equal(1, h.Loader.Injected);
        Assert.Equal(before, h.DumpInventory());
        Assert.False(h.Vm.IsDirty);
        Assert.Equal(0, h.Vm.Journal.Count);
        Assert.Contains(h.Loader.ErrorCodeName, h.Vm.BulkOpStatus, StringComparison.Ordinal);

        // Trying again adds one item, not two.
        await h.Vm.AddItemToCurrentListAsync(key);
        Assert.Equal(count + 1, h.Bag().Count);
        Assert.Single(h.Bag(), i => LiveEdit.Scalar(i, SaveSchemaNames.ItemKey) == key);
    }

    /// <summary>
    /// The "new" mark is set after the item is in. Its failure is a warning on
    /// a successful add, so the user does not add the item a second time.
    /// </summary>
    [Fact]
    public async Task AddItem_WhoseNewMarkFails_StillSucceeds()
    {
        using var h = await OpenBagAsync();
        if (h is null) return;
        var before = h.Bag().Count;
        h.Loader.Fail = c => c.Op is nameof(ISaveLoader.SetScalarField) or nameof(ISaveLoader.SetScalarFieldPresent);

        await h.Vm.AddItemToCurrentListAsync(NewItemKey(h));

        Assert.Equal(1, h.Loader.Injected);
        Assert.Equal(before + 1, h.Bag().Count);
        Assert.True(h.Vm.IsDirty);
        Assert.Equal(1, h.Vm.Journal.Count);
        Assert.Contains(h.Loader.ErrorCodeName, h.Vm.BulkOpStatus, StringComparison.Ordinal);
    }

    /// <summary>
    /// An item that names a knowledge entry the save lacks teaches it, once:
    /// without it the game shows "Unknown item".
    /// </summary>
    [Fact]
    public async Task AddItem_LearnsTheItemsMissingKnowledge()
    {
        using var h = await OpenBagAsync();
        if (h is null) return;
        var learned = h.Vm.GetLearnedKnowledgeKeys();
        Assert.NotNull(learned);
        var key = NewItemKey(h, s => s.KnowledgeInfo != 0 && !learned.Contains(s.KnowledgeInfo));
        var knowledge = game.Localization!.LookupItemInfoSummary(key)!.Value.KnowledgeInfo;

        await h.Vm.AddItemToCurrentListAsync(key);
        Assert.Equal(learned.Count + 1, h.Vm.GetLearnedKnowledgeKeys()!.Count);
        await h.Vm.AddItemToCurrentListAsync(key);

        var (fresh, summary) = LiveEdit.WriteAndReload(h.Loader, h.Save);
        using (fresh)
        {
            var block = summary.Blocks.First(b => b.ClassName == SaveSchemaNames.KnowledgeSaveData);
            var list = LiveEdit.Field(fresh.LoadBlockDetails(h.Save.Path, block.Index), SaveSchemaNames.List).Elements!;
            Assert.Single(list, e => LiveEdit.Scalar(e, SaveSchemaNames.Key) == knowledge);
        }
    }

    [Fact]
    public async Task AddItem_OutsideABag_WritesNothing()
    {
        using var h = await OpenBagAsync();
        if (h is null) return;
        var version = h.Loader.GetMutationVersion();
        // The list of bags: its elements are not items.
        h.Vm.NavigateToDepthCommand.Execute(1);
        Assert.True(h.Vm.IsShowingElements);

        await h.Vm.AddItemToCurrentListAsync(NewItemKey(h));

        Assert.Equal(version, h.Loader.GetMutationVersion());
        Assert.False(h.Vm.IsDirty);
        Assert.NotNull(h.Vm.BulkOpStatus);
    }

    // ── Grant ───────────────────────────────────────────────────────

    [Fact]
    public async Task Grant_MakesANewItemInTheNamedContainer()
    {
        using var h = await OpenBagAsync();
        if (h is null) return;
        var before = h.Bag();
        var key = NewItemKey(h);

        var (ok, message) = await h.Vm.GrantItemToContainerAsync(h.Template.InventoryKey, key);

        Assert.True(ok, message);
        Assert.True(h.Vm.IsDirty);
        Assert.Equal(1, h.Vm.Journal.Count);
        var (fresh, _) = LiveEdit.WriteAndReload(h.Loader, h.Save);
        using (fresh)
        {
            var after = h.Bag(fresh);
            Assert.Equal(before.Select(LiveEdit.Dump), after.Skip(1).Select(LiveEdit.Dump));
            AssertFreshItem(after[0], key, before);
            Assert.Single(ItemNos(fresh.LoadBlockDetails(h.Save.Path, h.Block)),
                LiveEdit.Scalar(after[0], SaveSchemaNames.ItemNo));
        }
    }

    [Theory]
    [InlineData(nameof(ISaveLoader.ListCloneElement))]
    [InlineData(nameof(ISaveLoader.SetScalarFieldsBatch))]
    [InlineData(FaultInjectingLoader.Commit)]
    public async Task Grant_ThatFails_LeavesNoDuplicateAndNoTrace(string failingOp)
    {
        using var h = await OpenBagAsync();
        if (h is null) return;
        var before = h.DumpInventory();
        h.Loader.Fail = c => c.Op == failingOp;

        var (ok, message) = await h.Vm.GrantItemToContainerAsync(h.Template.InventoryKey, NewItemKey(h));

        Assert.False(ok);
        Assert.Contains(h.Loader.ErrorCodeName, message, StringComparison.Ordinal);
        Assert.Equal(before, h.DumpInventory());
        Assert.False(h.Vm.IsDirty);
        Assert.Equal(0, h.Vm.Journal.Count);
    }

    [Fact]
    public async Task Grant_IntoAContainerTheSaveDoesNotHave_WritesNothing()
    {
        using var h = await OpenBagAsync();
        if (h is null) return;
        var version = h.Loader.GetMutationVersion();

        var (ok, message) = await h.Vm.GrantItemToContainerAsync(999_999, NewItemKey(h));

        Assert.False(ok);
        Assert.Contains(999_999.ToString(CultureInfo.InvariantCulture), message, StringComparison.Ordinal);
        Assert.Equal(version, h.Loader.GetMutationVersion());
    }
}
