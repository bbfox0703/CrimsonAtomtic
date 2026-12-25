using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Adding a contribution the save has none of. It is cloned from another
/// stack, and the game rejects a currency row that carries a consumable's
/// fields, so what may serve as the template matters as much as the amount.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class ContributionAddTests(GameDataFixture game)
{
    /// <summary><c>_inventoryKey</c> of the "Camp &amp; Contributions" container.</summary>
    private const long CampKey = 1;

    /// <summary>iteminfo <c>item_type</c> of money-like items.</summary>
    private const byte Money = 32;

    private sealed record Bag(int Block, PathStep[] Path, int ItemListField, IReadOnlyList<BlockDetails> Items);

    private static uint Key(BlockDetails item) => (uint)LiveEdit.Scalar(item, SaveSchemaNames.ItemKey);

    private static Bag Camp(WorldEditSession s, ISaveLoader? loader = null)
    {
        var (block, path, itemList, items) = LiveEdit
            .InventoryContainers(loader ?? s.Loader, s.Save.Path, s.Blocks)
            .Single(c => LiveEdit.Scalar(
                LiveEdit.Walk(loader ?? s.Loader, s.Save.Path, c.Block, c.ContainerPath), SaveSchemaNames.InventoryKey) == CampKey);
        return new Bag(block, path, itemList, items);
    }

    private static HashSet<string> PresentFields(BlockDetails item) =>
        item.Fields.Where(f => f.Present).Select(f => f.Name).ToHashSet();

    private static List<ContributionEntry> Absent(WorldEditSession s) =>
        s.Vm.ScanContributions().Where(e => !e.IsInSave).ToList();

    private static ContributionApplyResult Apply(WorldEditSession s, params ContributionChange[] changes) =>
        s.Vm.Contributions.Apply(s.Save.Path, s.Blocks, changes);

    private static IEnumerable<BlockDetails> AllItems(WorldEditSession s, ISaveLoader loader) =>
        LiveEdit.InventoryContainers(loader, s.Save.Path, s.Blocks).SelectMany(c => c.Items);

    /// <summary>A save whose contribution stacks are all gone, as early in a playthrough.</summary>
    private async Task<WorldEditSession?> OpenWithoutContributionsAsync()
    {
        var s = await WorldEditSession.OpenAsync(game);
        if (s is null) return null;
        var held = s.Vm.ScanContributions().Where(e => e.IsInSave)
            .OrderByDescending(e => e.ItemPath![1].ElementIndex).ToList();
        s.Loader.Inner.RunDeferred(() => held.ForEach(e =>
            s.Loader.Inner.ListRemoveElement(e.BlockIndex, [e.ItemPath![0]], (int)e.ItemPath[1].FieldIndex,
                (int)e.ItemPath[1].ElementIndex)));
        Assert.All(s.Vm.ScanContributions(), e => Assert.False(e.IsInSave));
        return s;
    }

    [Fact]
    public async Task WithoutAnyContribution_AMoneyStackIsTheTemplate()
    {
        using var s = await OpenWithoutContributionsAsync();
        if (s is null) return;
        var before = Camp(s);
        var template = before.Items.First(i => game.Localization!.LookupItemInfoSummary(Key(i))?.ItemType == Money);
        var key = Absent(s)[0].ItemKey;

        Assert.Equal(new ContributionApplyResult(0, 1, null), Apply(s, new ContributionChange(Absent(s)[0], 50)));

        var (fresh, _) = LiveEdit.WriteAndReload(s.Loader, s.Save);
        using var __ = fresh;
        var after = Camp(s, fresh);
        Assert.Equal(before.Items.Count + 1, after.Items.Count);
        var added = Assert.Single(after.Items, i => Key(i) == key);
        Assert.Equal(50, LiveEdit.Scalar(added, SaveSchemaNames.StackCount));
        Assert.Equal(ItemClone.TransferredItemKey(key), LiveEdit.Scalar(added, SaveSchemaNames.TransferredItemKey));
        Assert.Equal(PresentFields(template), PresentFields(added));
        var itemNo = LiveEdit.Scalar(added, SaveSchemaNames.ItemNo);
        Assert.Single(AllItems(s, fresh), i => LiveEdit.Scalar(i, SaveSchemaNames.ItemNo) == itemNo);
    }

    /// <summary>
    /// With a consumable as the container's one item there is no template, and
    /// the money in other containers is none either.
    /// </summary>
    [Fact]
    public async Task WithoutAContributionOrMoneyInTheContainer_TheAddIsRefused()
    {
        using var s = await OpenWithoutContributionsAsync();
        if (s is null) return;
        var camp = Camp(s);
        s.Loader.RunDeferred(() =>
        {
            for (var i = camp.Items.Count - 1; i > 0; i--)
            {
                s.Loader.ListRemoveElement(camp.Block, camp.Path, camp.ItemListField, i);
            }
        });
        var consumable = AllItems(s, s.Loader).Select(Key)
            .First(k => game.Localization!.LookupItemInfoSummary(k) is { ItemType: not Money });
        var itemKey = LiveEdit.Field(camp.Items[0], SaveSchemaNames.ItemKey);
        s.Loader.SetScalarField(camp.Block, [.. camp.Path, new PathStep((uint)camp.ItemListField, 0)],
            itemKey.FieldIndex, LiveEdit.EncodeLike(itemKey, consumable));
        Assert.Equal(consumable, Key(Assert.Single(Camp(s).Items)));
        var before = LiveEdit.Dump(s.Block(SaveSchemaNames.InventorySaveData));

        var result = Apply(s, new ContributionChange(Absent(s)[0], 50));

        Assert.Equal(0, result.Added);
        Assert.NotNull(result.Error);
        Assert.Equal(before, LiveEdit.Dump(s.Block(SaveSchemaNames.InventorySaveData)));
    }

    /// <summary>The updates are one batch and each add its own, so a failed add costs nothing but itself.</summary>
    [Theory]
    [InlineData(nameof(ISaveLoader.SetScalarFieldsBatch), 2)] // the clone's identity, after the updates
    [InlineData(FaultInjectingLoader.Commit, 1)]
    public async Task AFailedAdd_KeepsTheUpdateAndLeavesNoCopyOfTheTemplate(string failingOp, int ordinal)
    {
        using var s = await WorldEditSession.OpenAsync(game);
        if (s is null) return;
        var existing = s.Vm.ScanContributions().First(e => e.IsInSave);
        var before = Camp(s).Items;
        s.Loader.Fail = c => c.Op == failingOp && c.Ordinal == ordinal;

        var result = Apply(s, new ContributionChange(existing, existing.Amount + 7), new ContributionChange(Absent(s)[0], 50));

        Assert.Equal(1, s.Loader.Injected);
        Assert.Equal(1, s.Loader.Count(nameof(ISaveLoader.ListCloneElement)));
        Assert.Equal((1, 0), (result.Updated, result.Added));
        Assert.Contains(s.Loader.ErrorCodeName, result.Error, StringComparison.Ordinal);
        var after = Camp(s).Items;
        Assert.Equal(before.Select(Key), after.Select(Key));
        var index = (int)existing.ItemPath![1].ElementIndex;
        Assert.Equal((long)existing.Amount + 7, LiveEdit.Scalar(after[index], SaveSchemaNames.StackCount));
        Assert.Equal([SaveSchemaNames.StackCount], LiveEdit.ChangedFields(before[index], after[index]));
    }

    /// <summary>The second add has to see the first, which shifted the list and took the next numbers.</summary>
    [Fact]
    public async Task TwoAdds_GetTheirOwnNumbers()
    {
        using var s = await OpenWithoutContributionsAsync();
        if (s is null) return;
        var absent = Absent(s);

        Assert.Equal(new ContributionApplyResult(0, 2, null),
            Apply(s, new ContributionChange(absent[0], 5), new ContributionChange(absent[1], 6)));

        var items = Camp(s).Items;
        var first = Assert.Single(items, i => Key(i) == absent[0].ItemKey);
        var second = Assert.Single(items, i => Key(i) == absent[1].ItemKey);
        Assert.Equal(5, LiveEdit.Scalar(first, SaveSchemaNames.StackCount));
        Assert.Equal(6, LiveEdit.Scalar(second, SaveSchemaNames.StackCount));
        Assert.Equal(items.Count, items.Select(i => LiveEdit.Scalar(i, SaveSchemaNames.SlotNo)).Distinct().Count());
        Assert.NotEqual(LiveEdit.Scalar(first, SaveSchemaNames.ItemNo), LiveEdit.Scalar(second, SaveSchemaNames.ItemNo));
    }
}
