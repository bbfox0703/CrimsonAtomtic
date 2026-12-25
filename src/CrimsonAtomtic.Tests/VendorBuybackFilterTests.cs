using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// The buyback window's search, and removing an entry while it hides others of
/// the same store: the hidden ones still count and still move up with the list.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class VendorBuybackFilterTests(GameDataFixture game)
{
    private sealed class Harness(ScratchSave save, NativeSaveLoader native, VendorBuybackViewModel vm) : IDisposable
    {
        public VendorBuybackViewModel Vm { get; } = vm;

        public DecodedFieldRow SoldList(VendorBuybackRow row) => SoldListOf(native, row);

        public DecodedFieldRow SoldListOnDisk(VendorBuybackRow row)
        {
            var (fresh, _) = LiveEdit.WriteAndReload(native, save);
            using (fresh)
            {
                return SoldListOf(fresh, row);
            }
        }

        private DecodedFieldRow SoldListOf(NativeSaveLoader loader, VendorBuybackRow row) =>
            LiveEdit.Field(LiveEdit.Walk(loader, save.Path, row.BlockIndex,
                [new PathStep(row.StoreListFieldIdx, row.StoreElementIdx)]), SaveSchemaNames.StoreSoldItemDataList);

        public void Dispose()
        {
            native.Dispose();
            save.Dispose();
        }
    }

    private static (int, uint) StoreOf(VendorBuybackRow row) => (row.BlockIndex, row.StoreElementIdx);

    /// <summary>One store's visible rows, in list order.</summary>
    private static List<VendorBuybackRow> Visible(VendorBuybackViewModel vm, VendorBuybackRow any) =>
        vm.Items.Where(r => StoreOf(r) == StoreOf(any)).OrderBy(r => r.BuybackElementIdx).ToList();

    /// <summary>
    /// The window over the newest save in which <paramref name="pick"/> finds a
    /// row; null without saves or game data, a failure when no save has one.
    /// </summary>
    private (Harness H, VendorBuybackRow Row)? Open(
        Func<VendorBuybackViewModel, VendorBuybackRow?> pick, Action<NativeSaveLoader, VendorBuybackRow>? prepare = null)
    {
        if (game.Localization is not { } localization || TestSaves.All().Count == 0)
        {
            return null;
        }
        foreach (var live in TestSaves.All())
        {
            var save = new ScratchSave(live);
            var native = new NativeSaveLoader();
            var blocks = native.Load(save.Path).Blocks;
            var vm = VendorBuybackViewModel.TryCreate(native, localization, new ChangeJournal(), save.Path, blocks);
            if (vm is not null && pick(vm) is { } row)
            {
                if (prepare is not null)
                {
                    prepare(native, row);
                    vm = VendorBuybackViewModel.TryCreate(native, localization, new ChangeJournal(), save.Path, blocks)!;
                    row = vm.Items.First(r => StoreOf(r) == StoreOf(row));
                }
                return (new Harness(save, native, vm), row);
            }
            native.Dispose();
            save.Dispose();
        }
        Assert.Fail("no test save has a buyback list this test can use");
        return null;
    }

    /// <summary>The first entry of a store with at least three, whose key no other entry there has.</summary>
    private static VendorBuybackRow? AloneByKey(VendorBuybackViewModel vm) =>
        vm.Items.FirstOrDefault(r => r.BuybackElementIdx == 0 && Visible(vm, r) is { Count: >= 3 } store
            && store.Count(o => o.ItemKeyText.Contains(r.ItemKeyText, StringComparison.Ordinal)) == 1);

    [Fact]
    public async Task RemovingTheOnlyVisibleEntry_KeepsTheHiddenOnes()
    {
        if (Open(AloneByKey) is not var (h, row)) return;
        using var _ = h;
        var before = h.SoldList(row).Elements!.Select(LiveEdit.Dump).ToList();
        h.Vm.SearchText = row.ItemKeyText;
        Assert.Equal([row], Visible(h.Vm, row));

        await row.RemoveCommand.ExecuteAsync(null);

        Assert.Null(row.LastError);
        var after = h.SoldListOnDisk(row);
        Assert.True(after.Present);
        Assert.Equal(before.Skip(1), after.Elements!.Select(LiveEdit.Dump));
    }

    [Fact]
    public async Task HiddenEntries_StillNameTheirOwnElementAfterARemoval()
    {
        if (Open(AloneByKey) is not var (h, row)) return;
        using var _ = h;
        var hidden = Visible(h.Vm, row).Where(r => r != row).ToList();
        h.Vm.SearchText = row.ItemKeyText;
        await row.RemoveCommand.ExecuteAsync(null);

        h.Vm.SearchText = string.Empty;

        Assert.Equal(hidden, Visible(h.Vm, row));
        var list = h.SoldList(row).Elements!;
        Assert.All(hidden, r => Assert.Equal(r.ItemKey, LiveEdit.Scalar(list[(int)r.BuybackElementIdx], SaveSchemaNames.ItemKey)));

        await hidden[0].RemoveCommand.ExecuteAsync(null);
        Assert.Equal(list.Skip(1).Select(LiveEdit.Dump), (h.SoldListOnDisk(row).Elements ?? []).Select(LiveEdit.Dump));
    }

    /// <summary>A store's name brings up everything it holds, an item's name only that item.</summary>
    [Fact]
    public void Search_ByStoreShowsAllItsEntriesAndByItemOnlyTheMatches()
    {
        if (Open(vm => vm.Items.FirstOrDefault(r =>
                vm.Items.Any(o => StoreOf(o) == StoreOf(r) && !o.MatchesItemFilter(r.ItemNameEnglish))
                && !vm.Items.Any(o => o.StoreName.Contains(r.ItemNameEnglish, StringComparison.OrdinalIgnoreCase))))
            is not var (h, row)) return;
        using var _ = h;
        var store = Visible(h.Vm, row);
        var all = h.Vm.Items.ToList();

        h.Vm.SearchText = row.StoreName;
        Assert.Equal(store, Visible(h.Vm, row));

        h.Vm.SearchText = row.ItemNameEnglish;
        Assert.Contains(row, h.Vm.Items);
        Assert.True(Visible(h.Vm, row).Count < store.Count);
        Assert.All(h.Vm.Items, r => Assert.Contains(row.ItemNameEnglish, $"{r.ItemNameEnglish} {r.ItemNameSecondary}", StringComparison.OrdinalIgnoreCase));

        h.Vm.SearchText = string.Empty;
        Assert.Equal(all, h.Vm.Items);
    }

    /// <summary>
    /// A store is an element of the list, not a store key: emptying one of two
    /// with the same key leaves the other's list as it is.
    /// </summary>
    [Fact]
    public async Task EmptyingOneOfTwoStoresWithTheSameKey_LeavesTheOther()
    {
        if (Open(
                vm => vm.Items.GroupBy(StoreOf).MinBy(g => g.Count())!.First(),
                (loader, r) => loader.ListCloneElement(r.BlockIndex, [], (int)r.StoreListFieldIdx,
                    (int)r.StoreElementIdx, (int)r.StoreElementIdx + 1))
            is not var (h, row)) return;
        using var _ = h;
        var twin = h.Vm.Items.First(r => StoreOf(r) == (row.BlockIndex, row.StoreElementIdx + 1));
        Assert.Equal(row.StoreKey, twin.StoreKey);
        var before = h.SoldList(twin).Elements!.Select(LiveEdit.Dump).ToList();

        foreach (var r in Visible(h.Vm, row))
        {
            await r.RemoveCommand.ExecuteAsync(null);
            Assert.Null(r.LastError);
        }

        Assert.False(h.SoldList(row).Present);
        Assert.Equal(before, h.SoldListOnDisk(twin).Elements!.Select(LiveEdit.Dump));
        Assert.Equal(before.Count, Visible(h.Vm, twin).Count);
    }
}
