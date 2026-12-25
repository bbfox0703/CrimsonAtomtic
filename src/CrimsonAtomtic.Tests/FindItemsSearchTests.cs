using System.Globalization;
using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Find Items' search box, and Go on items that share an item number
/// (<see cref="FindItemsViewModel"/>). <see cref="FindItemsTests"/> covers Go
/// for an item with a number of its own.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class FindItemsSearchTests(GameDataFixture game)
{
    private FindItemsViewModel? Open(NativeSaveLoader loader)
    {
        if (game.Localization is not { } localization || TestSaves.Newest() is not { } live)
        {
            return null;
        }
        loader.Load(live);
        var vm = new FindItemsViewModel(loader, localization);
        // The unfiltered list has to be the whole one to compare against.
        Assert.NotEmpty(vm.Results);
        Assert.Equal(vm.TotalSlots, vm.Results.Count);
        return vm;
    }

    [Fact]
    public void Search_ByItemKey_ShowsEverySlotHoldingTheItem()
    {
        using var loader = new NativeSaveLoader();
        if (Open(loader) is not { } vm) return;
        var all = vm.Results.ToList();
        // The longest key: a one-digit one is part of nearly every other number.
        var slots = all.GroupBy(r => r.ItemKey).Where(g => g.Count() > 1).MaxBy(g => g.Key)!.ToList();
        var needle = slots[0].ItemKey.ToString(CultureInfo.InvariantCulture);

        vm.SearchText = needle;

        Assert.Subset(vm.Results.ToHashSet(), slots.ToHashSet());
        Assert.All(vm.Results, r => Assert.True(
            r.ItemKeyText.Contains(needle, StringComparison.Ordinal)
            || r.ItemNoText.Contains(needle, StringComparison.Ordinal), $"{r.ItemKeyText} does not match {needle}"));
        vm.SearchText = "";
        Assert.Equal(all, vm.Results);
    }

    [Fact]
    public void Search_ByBagName_IgnoresCaseAndShowsTheWholeBag()
    {
        using var loader = new NativeSaveLoader();
        if (Open(loader) is not { } vm) return;
        var bag = vm.Results.GroupBy(r => r.InventoryLabel)
            .First(g => g.Key.Any(char.IsAsciiLetterLower) && g.Count() < vm.TotalSlots).ToList();
        var needle = bag[0].InventoryLabel.ToUpperInvariant();
        Assert.NotEqual(bag[0].InventoryLabel, needle);

        vm.SearchText = needle;

        Assert.Subset(vm.Results.ToHashSet(), bag.ToHashSet());
        Assert.True(vm.Results.Count < vm.TotalSlots);
    }

    /// <summary>
    /// Some saves hold two pieces of the same equipment with one item number, so
    /// the number alone does not say which of them the user clicked.
    /// </summary>
    [Fact]
    public void Goto_AfterAnEditElsewhere_TellsItemsWithOneItemNumberApart()
    {
        if (game.Localization is not { } localization || TestSaves.Newest() is not { } live) return;
        using var save = new ScratchSave(live);
        using var loader = new NativeSaveLoader();
        loader.Load(save.Path);
        var vm = new FindItemsViewModel(loader, localization);
        var sharing = vm.Results.GroupBy(r => (r.InventoryKey, r.ItemNo)).First(g => g.Count() > 1).ToList();
        FindItemsRow? target = null;
        vm.GotoRequested += r => target = r;

        foreach (var row in sharing)
        {
            LiveEdit.TouchElsewhere(loader, save.Path);
            Assert.True(vm.IsStale);

            vm.RequestGoto(row);

            Assert.Equal(row.Record.ItemElementIndex, target?.Record.ItemElementIndex);
        }
    }
}
