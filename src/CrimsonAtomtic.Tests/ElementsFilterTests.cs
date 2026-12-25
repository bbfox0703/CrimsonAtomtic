using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.Ui.Services;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// The filter over a list of bags finds an item inside a bag, so the user
/// need not open each one.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class ElementsFilterTests(GameDataFixture game)
{
    [Fact]
    public async Task AnItemsName_ShowsExactlyTheBagsHoldingIt_Live()
    {
        if (game.Localization is not { } localization || TestSaves.Newest() is not { } source) return;
        using var save = new ScratchSave(source);
        using var loader = new NativeSaveLoader();
        var vm = await LiveEdit.OpenMainAsync(loader, localization, save);
        var records = loader.ListInventoryItems(out _);
        var held = records.Where(r => r.BlockIndex == records[0].BlockIndex)
            .Select(r => (Bag: (int)r.InventoryElementIndex, Name: localization.ResolveItemName(r.ItemKey).English ?? ""))
            .ToList();
        await vm.NavigateToInventoryItemAsync(records[0]);
        vm.NavigateToDepthCommand.Execute(1);
        var bags = vm.VisibleElements.ToList();

        // A name in some bags and not in others, that no bag's own columns contain.
        var needle = held.Select(h => h.Name).Where(n => n.Length > 0).Distinct().First(n =>
            BagsWith(n).Count < held.Select(h => h.Bag).Distinct().Count()
            && !bags.Any(b => Contains(b.ResolvedName, n) || Contains(b.ClassName, n)));

        vm.ElementsFilter = needle.ToUpperInvariant();
        Assert.Equal(BagsWith(needle), vm.VisibleElements.Select(v => bags.FindIndex(b => ReferenceEquals(b, v))));

        vm.ElementsFilter = null;
        Assert.Equal(bags, vm.VisibleElements);

        List<int> BagsWith(string name) =>
            held.Where(h => Contains(h.Name, name)).Select(h => h.Bag).Distinct().Order().ToList();

        static bool Contains(string text, string part) => text.Contains(part, StringComparison.OrdinalIgnoreCase);
    }
}
