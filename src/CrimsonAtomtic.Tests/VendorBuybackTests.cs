using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Removing entries from a shop's buyback list
/// (<see cref="VendorBuybackViewModel"/>) on a copy of a test save.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class VendorBuybackTests(GameDataFixture game)
{
    private sealed class Harness(ScratchSave save, NativeSaveLoader native, FaultInjectingLoader loader,
        VendorBuybackViewModel vm, ChangeJournal journal) : IDisposable
    {
        public ScratchSave Save { get; } = save;

        public FaultInjectingLoader Loader { get; } = loader;

        public VendorBuybackViewModel Vm { get; } = vm;

        public ChangeJournal Journal { get; } = journal;

        public DecodedFieldRow SoldList(VendorBuybackRow row) => SoldListOf(Loader, row);

        public DecodedFieldRow SoldListOnDisk(VendorBuybackRow row)
        {
            var (fresh, _) = LiveEdit.WriteAndReload(Loader, Save);
            using (fresh)
            {
                return SoldListOf(fresh, row);
            }
        }

        private DecodedFieldRow SoldListOf(ISaveLoader loader, VendorBuybackRow row) =>
            LiveEdit.Field(LiveEdit.Walk(loader, Save.Path, row.BlockIndex,
                [new PathStep(row.StoreListFieldIdx, row.StoreElementIdx)]), SaveSchemaNames.StoreSoldItemDataList);

        /// <summary>One store's rows, in list order.</summary>
        public List<VendorBuybackRow> Store(VendorBuybackRow any) => Vm.Items
            .Where(r => r.BlockIndex == any.BlockIndex && r.StoreElementIdx == any.StoreElementIdx)
            .OrderBy(r => r.BuybackElementIdx)
            .ToList();

        public void Dispose()
        {
            native.Dispose();
            Save.Dispose();
        }
    }

    /// <summary>
    /// The buyback window over the newest save with a store holding at least
    /// <paramref name="entries"/> sold items, and one row of the smallest such
    /// store.
    /// </summary>
    private (Harness H, VendorBuybackRow Row)? Open(int entries)
    {
        if (game.Localization is not { } localization)
        {
            return null;
        }
        foreach (var live in TestSaves.All())
        {
            var save = new ScratchSave(live);
            var native = new NativeSaveLoader();
            var summary = native.Load(save.Path);
            var loader = new FaultInjectingLoader(native);
            var journal = new ChangeJournal();
            if (VendorBuybackViewModel.TryCreate(loader, localization, journal, save.Path, summary.Blocks) is { } vm
                && vm.Items.GroupBy(r => (r.BlockIndex, r.StoreElementIdx)).Where(g => g.Count() >= entries)
                    .MinBy(g => g.Count()) is { } store)
            {
                return (new Harness(save, native, loader, vm, journal), store.First());
            }
            native.Dispose();
            save.Dispose();
        }
        return null;
    }

    private static long KeyOf(BlockDetails sold) => LiveEdit.Scalar(sold, SaveSchemaNames.ItemKey);

    /// <summary>
    /// The rows after a removed one move up with the list, so each still names
    /// the entry it shows.
    /// </summary>
    [Fact]
    public async Task Remove_TakesTheNamedEntryAndTheOtherRowsKeepTheirs()
    {
        if (Open(3) is not var (h, any)) return;
        using var _ = h;
        var before = h.SoldList(any).Elements!.Select(LiveEdit.Dump).ToList();
        var rows = h.Store(any);

        await rows[0].RemoveCommand.ExecuteAsync(null);
        await rows[1].RemoveCommand.ExecuteAsync(null);

        Assert.True(h.Vm.IsDirty);
        Assert.Equal(2, h.Journal.Count);
        Assert.DoesNotContain(rows[0], h.Vm.Items);
        var after = h.SoldListOnDisk(any).Elements!;
        Assert.Equal(before.Skip(2), after.Select(LiveEdit.Dump));
        Assert.All(h.Store(any), r => Assert.Equal(r.ItemKey, KeyOf(after[(int)r.BuybackElementIdx])));
    }

    /// <summary>
    /// A store with nothing sold has the list absent, not present and empty.
    /// </summary>
    [Fact]
    public async Task RemovingTheLastEntry_MakesTheListAbsent()
    {
        if (Open(2) is not var (h, any)) return;
        using var _ = h;
        var others = h.Vm.Items.Count - h.Store(any).Count;
        var rows = h.Store(any);

        foreach (var row in rows)
        {
            Assert.True(h.SoldList(any).Present);
            await row.RemoveCommand.ExecuteAsync(null);
            Assert.Null(row.LastError);
        }

        Assert.False(h.SoldListOnDisk(any).Present);
        Assert.Equal(others, h.Vm.Items.Count);
        Assert.Equal(rows.Count, h.Journal.Count);
    }

    [Fact]
    public async Task Remove_IsRefusedOnceTheSaveChangedElsewhere()
    {
        if (Open(1) is not var (h, any)) return;
        using var _ = h;
        var before = h.SoldList(any).Elements!.Select(LiveEdit.Dump).ToList();
        LiveEdit.TouchElsewhere(h.Loader, h.Save.Path);
        var version = h.Loader.GetMutationVersion();

        await any.RemoveCommand.ExecuteAsync(null);

        Assert.NotNull(any.LastError);
        Assert.Contains(any, h.Vm.Items);
        Assert.Equal(version, h.Loader.GetMutationVersion());
        Assert.Equal(before, h.SoldList(any).Elements!.Select(LiveEdit.Dump));
        Assert.False(h.Vm.IsDirty);
        Assert.Equal(0, h.Journal.Count);
    }

    [Fact]
    public async Task Remove_ThatFails_KeepsTheRowAndCanBeRetried()
    {
        if (Open(2) is not var (h, any)) return;
        using var _ = h;
        var before = h.SoldList(any).Elements!.Count;
        h.Loader.Fail = c => c.Op == nameof(ISaveLoader.ListRemoveElement) && c.Ordinal == 1;

        await any.RemoveCommand.ExecuteAsync(null);

        Assert.NotNull(any.LastError);
        Assert.Contains(any, h.Vm.Items);
        Assert.Equal(before, h.SoldList(any).Elements!.Count);
        Assert.False(h.Vm.IsDirty);

        await any.RemoveCommand.ExecuteAsync(null);
        Assert.DoesNotContain(any, h.Vm.Items);
        Assert.Equal(before - 1, h.SoldList(any).Elements!.Count);
    }
}
