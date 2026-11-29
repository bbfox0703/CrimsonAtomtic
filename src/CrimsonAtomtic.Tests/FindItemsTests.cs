using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Find Items' Go-to (<see cref="FindItemsViewModel"/>) after the save changed
/// behind the list: it has to go to the item the row names, not to whatever
/// moved into its old position.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class FindItemsTests(GameDataFixture game)
{
    private sealed class Harness : IDisposable
    {
        private readonly NativeSaveLoader _native = new();

        public Harness(string live, LocalizationProvider localization)
        {
            Save = new ScratchSave(live);
            _native.Load(Save.Path);
            Vm = new FindItemsViewModel(_native, localization);
            Vm.GotoRequested += r => Goto.Add(r);
        }

        public ScratchSave Save { get; }

        public NativeSaveLoader Loader => _native;

        public FindItemsViewModel Vm { get; }

        public List<FindItemsRow> Goto { get; } = [];

        /// <summary>A row with its own item number, in a bag holding at least three items.</summary>
        public FindItemsRow Pick()
        {
            var numbers = Vm.Results.CountBy(r => r.ItemNo).ToDictionary(p => p.Key, p => p.Value);
            var bags = Vm.Results.CountBy(r => r.Record.InventoryElementIndex).ToDictionary(p => p.Key, p => p.Value);
            return Vm.Results.First(r => r.ItemNo != 0 && numbers[r.ItemNo] == 1 && r.Record.ItemElementIndex > 0
                                         && bags[r.Record.InventoryElementIndex] >= 3);
        }

        public (PathStep[] BagPath, int ItemListField) Bag(InventoryItemRecord item)
        {
            var top = Loader.LoadBlockDetails(Save.Path, (int)item.BlockIndex);
            var bags = LiveEdit.Field(top, SaveSchemaNames.InventoryList);
            var items = LiveEdit.Field(bags.Elements![(int)item.InventoryElementIndex], SaveSchemaNames.ItemList);
            return ([new PathStep((uint)bags.FieldIndex, item.InventoryElementIndex)], items.FieldIndex);
        }

        public void Dispose()
        {
            _native.Dispose();
            Save.Dispose();
        }
    }

    private Harness? Open() => game.Localization is { } localization && LiveSaves.Newest() is { } live
        ? new Harness(live, localization)
        : null;

    [Fact]
    public void Goto_OnAFreshList_GoesToTheRowItself()
    {
        using var h = Open();
        if (h is null) return;
        var row = h.Pick();
        Assert.False(h.Vm.IsStale);

        h.Vm.RequestGoto(row);

        Assert.Same(row, Assert.Single(h.Goto));
    }

    [Fact]
    public void Goto_AfterAnItemWasRemovedInFront_FindsTheItemAtItsNewPlace()
    {
        using var h = Open();
        if (h is null) return;
        var row = h.Pick();
        var (bag, field) = h.Bag(row.Record);
        h.Loader.ListRemoveElement((int)row.Record.BlockIndex, bag, field, elementIndex: 0);
        Assert.True(h.Vm.IsStale);

        h.Vm.RequestGoto(row);

        var target = Assert.Single(h.Goto);
        Assert.Equal(row.Record.ItemElementIndex - 1, target.Record.ItemElementIndex);
        Assert.Equal(row.ItemNo, target.ItemNo);
        Assert.Equal(row.ItemKey, target.ItemKey);
        Assert.Same(target, h.Vm.SelectedRow);
        Assert.False(h.Vm.IsStale);
        // And that is where the item is now.
        var item = LiveEdit.Walk(h.Loader, h.Save.Path, (int)row.Record.BlockIndex,
            [.. bag, new PathStep((uint)field, target.Record.ItemElementIndex)]);
        Assert.Equal(row.ItemNo, (ulong)LiveEdit.Scalar(item, SaveSchemaNames.ItemNo));
    }

    [Fact]
    public void Goto_ToAnItemThatIsGone_GoesNowhere()
    {
        using var h = Open();
        if (h is null) return;
        var row = h.Pick();
        var (bag, field) = h.Bag(row.Record);
        h.Loader.ListRemoveElement((int)row.Record.BlockIndex, bag, field, (int)row.Record.ItemElementIndex);

        h.Vm.RequestGoto(row);

        Assert.Empty(h.Goto);
        Assert.DoesNotContain(h.Vm.Results, r => r.ItemNo == row.ItemNo);
    }

    [Fact]
    public void Refresh_ListsTheEditedSaveAndIsNoLongerStale()
    {
        using var h = Open();
        if (h is null) return;
        var total = h.Vm.TotalSlots;
        var row = h.Pick();
        var (bag, field) = h.Bag(row.Record);
        h.Loader.ListRemoveElement((int)row.Record.BlockIndex, bag, field, (int)row.Record.ItemElementIndex);

        h.Vm.RefreshCommand.Execute(null);

        Assert.False(h.Vm.IsStale);
        Assert.Equal(total - 1, h.Vm.TotalSlots);
    }
}
