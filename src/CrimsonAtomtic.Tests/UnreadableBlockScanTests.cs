using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// A tool that scans the save and cannot read one of its blocks shows what it
/// did read and says that something is missing. Without that, an incomplete
/// list reads as "there is no more".
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class UnreadableBlockScanTests(GameDataFixture game)
{
    private const string Skipped = "1 block(s) could not be read";

    private const string NothingRead = "Nothing found, but 1 block(s) could not be read";

    private sealed class Harness(ScratchSave save, NativeSaveLoader native) : IDisposable
    {
        public ScratchSave Save { get; } = save;

        public FaultInjectingLoader Loader { get; } = new(native);

        /// <summary>The next block read fails, later ones work.</summary>
        public void FailNextRead() =>
            Loader.Fail = c => c.Op == nameof(ISaveLoader.LoadBlockDetails) && Loader.Injected == 0;

        public void FailEveryRead() => Loader.Fail = c => c.Op == nameof(ISaveLoader.LoadBlockDetails);

        public void Dispose()
        {
            native.Dispose();
            Save.Dispose();
        }
    }

    private Harness? NewHarness() =>
        game.Localization is null || TestSaves.Newest() is not { } live
            ? null
            : new Harness(new ScratchSave(live), new NativeSaveLoader());

    private SocketEditorViewModel? Sockets(Harness h) =>
        SocketEditorViewModel.TryCreate(h.Loader, game.Localization!, new ChangeJournal(), h.Save.Path);

    [Fact]
    public void Sockets_NameTheUnreadBlockAndListTheOthers()
    {
        using var h = NewHarness();
        if (h is null) return;
        h.Loader.Load(h.Save.Path);
        var whole = Sockets(h)!;
        whole.EquippableOnly = false;
        var byBlock = whole.Sockets.GroupBy(r => r.BlockIndex).ToDictionary(g => g.Key, g => g.Count());
        Assert.True(byBlock.Count > 1, "the save keeps its sockets in one block");
        Assert.DoesNotContain("could not be read", whole.StatusMessage, StringComparison.Ordinal);
        h.FailNextRead();

        var partial = Sockets(h)!;
        partial.EquippableOnly = false;

        Assert.Equal(1, h.Loader.Injected);
        Assert.Contains(Skipped, partial.StatusMessage, StringComparison.Ordinal);
        var listed = partial.Sockets.GroupBy(r => r.BlockIndex).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(byBlock.Count - 1, listed.Count);
        Assert.All(listed, b => Assert.Equal(byBlock[b.Key], b.Value));
    }

    /// <summary>A save has one store block; naming it twice gives the scan one it can read and one it cannot.</summary>
    [Fact]
    public void Buyback_NamesTheUnreadBlockAndListsTheOther()
    {
        using var h = NewHarness();
        if (h is null) return;
        var store = Assert.Single(h.Loader.Load(h.Save.Path).Blocks, b => b.ClassName == SaveSchemaNames.StoreSaveData);
        var whole = Buyback(h, store);
        Assert.NotNull(whole);
        h.FailNextRead();

        var partial = Buyback(h, store, store);

        Assert.Equal(1, h.Loader.Injected);
        Assert.Equal(whole.Items.Count, partial!.Items.Count);
        Assert.Contains(Skipped, partial.StatusMessage, StringComparison.Ordinal);
    }

    /// <summary>
    /// Null means "no store has sold items", which the caller tells the user. A
    /// store block that cannot be read is not that.
    /// </summary>
    [Fact]
    public void Buyback_DoesNotReportAnUnreadableStoreBlockAsNothingSold()
    {
        using var h = NewHarness();
        if (h is null) return;
        var store = Assert.Single(h.Loader.Load(h.Save.Path).Blocks, b => b.ClassName == SaveSchemaNames.StoreSaveData);
        Assert.NotNull(Buyback(h, store));
        h.FailEveryRead();

        var vm = Buyback(h, store);

        Assert.NotNull(vm);
        Assert.Empty(vm.Items);
        Assert.Contains(NothingRead, vm.StatusMessage, StringComparison.Ordinal);
    }

    /// <summary>Null means "no filled sockets", which the caller tells the user.</summary>
    [Fact]
    public void Sockets_DoNotReportUnreadableBlocksAsNothingFilled()
    {
        using var h = NewHarness();
        if (h is null) return;
        h.Loader.Load(h.Save.Path);
        Assert.NotNull(Sockets(h));
        h.FailEveryRead();

        var vm = Sockets(h);

        Assert.NotNull(vm);
        Assert.Empty(vm.Sockets);
        Assert.Contains("Nothing found, but", vm.StatusMessage, StringComparison.Ordinal);
    }

    private VendorBuybackViewModel? Buyback(Harness h, params BlockSummary[] blocks) =>
        VendorBuybackViewModel.TryCreate(h.Loader, game.Localization!, new ChangeJournal(), h.Save.Path, blocks);

    [Fact]
    public async Task FillAll_DoesNotCallEveryStackFullWhenItCouldNotReadThem()
    {
        using var h = NewHarness();
        if (h is null) return;
        var vm = await LiveEdit.OpenMainAsync(h.Loader, game.Localization!, h.Save);
        vm.ConfirmRequested = (_, _) => Task.FromResult(false);
        h.FailEveryRead();

        await vm.FillAllStacksAcrossInventoriesCommand.ExecuteAsync(null);

        Assert.True(h.Loader.Injected > 0);
        Assert.Contains("could not be read", vm.BulkOpStatus, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DyeList_DoesNotSayThereIsNothingToDyeWhenItCouldNotReadTheItems()
    {
        using var h = NewHarness();
        if (h is null) return;
        h.Loader.Load(h.Save.Path);
        var vm = new DyeEditorViewModel(h.Loader, game.Localization!, new ChangeJournal(), h.Save.Path);
        await vm.RefreshAsync();
        Assert.True(vm.TotalRows > 0, "the save has no dyeable item");
        h.FailEveryRead();

        await vm.RefreshAsync();

        Assert.True(h.Loader.Injected > 0);
        Assert.Contains("Nothing found, but", vm.ResultsCountText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DyeList_NamesTheUnreadBlockNextToTheItemsItListed()
    {
        using var h = NewHarness();
        if (h is null) return;
        h.Loader.Load(h.Save.Path);
        var vm = new DyeEditorViewModel(h.Loader, game.Localization!, new ChangeJournal(), h.Save.Path);
        await vm.RefreshAsync();
        var blocks = vm.Items.Select(r => r.BlockIndex).Distinct().Count();
        Assert.True(blocks > 1, "the save keeps its dyeable items in one block");
        Assert.DoesNotContain("could not be read", vm.ResultsCountText, StringComparison.Ordinal);
        h.FailNextRead();

        await vm.RefreshAsync();

        Assert.Equal(blocks - 1, vm.Items.Select(r => r.BlockIndex).Distinct().Count());
        Assert.Contains(Skipped, vm.ResultsCountText, StringComparison.Ordinal);
        vm.SearchText = "no item has this name";
        Assert.Contains(Skipped, vm.ResultsCountText, StringComparison.Ordinal);
    }

    /// <summary>The user agrees to filling every inventory, so what is missing is told before the answer.</summary>
    [Fact]
    public async Task FillAll_NamesTheUnreadBlockBeforeAsking()
    {
        using var h = NewHarness();
        if (h is null) return;
        var vm = await LiveEdit.OpenMainAsync(h.Loader, game.Localization!, h.Save);
        var inventory = Assert.Single(vm.Summary!.Blocks!, b => b.ClassName == SaveSchemaNames.InventorySaveData);
        vm.Summary = vm.Summary with { Blocks = [inventory, inventory] };
        string? asked = null;
        vm.ConfirmRequested = (_, body) =>
        {
            asked = body;
            return Task.FromResult(false);
        };
        h.FailNextRead();

        await vm.FillAllStacksAcrossInventoriesCommand.ExecuteAsync(null);

        Assert.Equal(1, h.Loader.Injected);
        Assert.Contains(Skipped, asked, StringComparison.Ordinal);
    }
}
