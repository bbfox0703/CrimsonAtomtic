using System.Globalization;
using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// <see cref="MainWindowViewModel.RefreshViewIfChangedElsewhere"/>: the main
/// view follows a tool window's write, and is left alone when there was none,
/// because a rebuild drops the selection and what the user is typing.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class ViewRefreshTests(GameDataFixture game)
{
    [Fact]
    public async Task ARemoveElsewhere_ShowsTheListAsItNowIs()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var item = s.SecondItemOfABag();
        await s.ShowBagAsync(item);
        var count = s.Vm.VisibleElements.Count;
        s.RemoveFirstItemElsewhere(item);

        s.Vm.RefreshViewIfChangedElsewhere();

        var now = Contents(s.BagOf(item));
        Assert.Equal(count - 1, now.Count);
        Assert.Equal(now, s.Vm.VisibleElements.Select(e => LiveEdit.Dump(e.Block)));

        // A row of the refreshed list addresses the element it shows.
        s.Answer(true);
        await s.Vm.RemoveElementCommand.ExecuteAsync(s.Vm.VisibleElements[0]);
        Assert.Equal(now.Skip(1), Contents(s.BagOf(item)));
    }

    /// <summary>The page of an item that moved must not turn into its neighbour's.</summary>
    [Fact]
    public async Task ARemoveElsewhere_ThatMovesTheItemOnScreen_GoesBackToTheList()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var item = s.SecondItemOfABag();
        await s.Vm.NavigateToInventoryItemAsync(item);
        s.RemoveFirstItemElsewhere(item);

        s.Vm.RefreshViewIfChangedElsewhere();

        Assert.True(s.Vm.IsShowingElements);
        Assert.Equal(Contents(s.BagOf(item)), s.Vm.VisibleElements.Select(e => LiveEdit.Dump(e.Block)));
    }

    /// <summary>With the same item twice in a row, the key does not tell that the page moved.</summary>
    [Fact]
    public async Task ARemoveElsewhere_ThatPutsTheSameItemsNextStackInPlace_GoesBackToTheList()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var records = s.Loader.ListInventoryItems(out _);
        var pair = records.Zip(records.Skip(1)).Where(p =>
            p.First.ItemElementIndex >= 1 && p.First.InventoryElementIndex == p.Second.InventoryElementIndex
            && p.First.ItemKey == p.Second.ItemKey && p.First.ItemNo != p.Second.ItemNo).ToList();
        if (pair.Count == 0) return;
        await s.Vm.NavigateToInventoryItemAsync(pair[0].First);
        s.RemoveFirstItemElsewhere(pair[0].First);

        s.Vm.RefreshViewIfChangedElsewhere();

        Assert.True(s.Vm.IsShowingElements);
    }

    [Fact]
    public async Task EmptyingTheListElsewhere_LeavesNoRows()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var smallest = s.Loader.ListInventoryItems(out _).GroupBy(r => (r.BlockIndex, r.InventoryElementIndex))
            .MinBy(g => g.Count())!.ToList();
        await s.ShowBagAsync(smallest[0]);
        foreach (var _ in smallest)
        {
            s.RemoveFirstItemElsewhere(smallest[0]);
        }

        s.Vm.RefreshViewIfChangedElsewhere();

        Assert.True(s.Vm.IsShowingElements);
        Assert.Empty(s.Vm.VisibleElements);
    }

    /// <summary>Two reads of one block can both arrive, and Back must not lead to the older one.</summary>
    [Fact]
    public async Task ABlockSelectedTwiceWhileItLoads_IsShownOnce()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var block = s.Vm.VisibleBlocks.First(b => b.ClassName == SaveSchemaNames.InventorySaveData);
        using var first = new ManualResetEventSlim();
        var reads = 0;
        s.Loader.Fail = call =>
        {
            if (call.Op == nameof(ISaveLoader.LoadBlockDetails) && Interlocked.Increment(ref reads) == 1)
            {
                first.Wait(TimeSpan.FromSeconds(30));
            }
            return false;
        };
        s.Vm.SelectedBlock = block;
        SpinWait.SpinUntil(() => Volatile.Read(ref reads) == 1, TimeSpan.FromSeconds(10));
        s.Vm.SelectedBlock = null;
        await LiveEdit.SelectBlockAsync(s.Vm, block);
        var second = s.Vm.CurrentBlock;
        first.Set();
        // The late read replaces the page or is dropped; give it time to arrive.
        SpinWait.SpinUntil(() => !ReferenceEquals(s.Vm.CurrentBlock, second), TimeSpan.FromSeconds(3));
        await Task.Delay(200, TestContext.Current.CancellationToken);

        Assert.Single(s.Vm.Breadcrumb);
        Assert.False(s.Vm.CanGoBack);
    }

    [Fact]
    public async Task AChangeElsewhere_ThatLeavesTheItemInPlace_KeepsItsPage()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var item = s.SecondItemOfABag();
        await s.Vm.NavigateToInventoryItemAsync(item);
        var (path, field) = ListOf(s, item);

        // Another item, behind this one.
        s.Loader.ListRemoveElement((int)item.BlockIndex, path, field, 2);
        s.Vm.RefreshViewIfChangedElsewhere();
        Assert.Equal(LiveEdit.Dump(s.ItemOf(item)), LiveEdit.Dump(s.Vm.CurrentBlock!));

        // A value of this one.
        var stack = LiveEdit.Field(s.ItemOf(item), SaveSchemaNames.StackCount);
        s.Loader.SetScalarField((int)item.BlockIndex, [.. path, new PathStep((uint)field, item.ItemElementIndex)],
            stack.FieldIndex, LiveEdit.EncodeLike(stack, 77));
        s.Vm.RefreshViewIfChangedElsewhere();
        Assert.StartsWith("77 ", s.Row(SaveSchemaNames.StackCount).DisplayValue, StringComparison.Ordinal);
    }

    /// <summary>
    /// A shop's key names its row but can be edited, so another value in the
    /// same place is an edit of the page on screen, not another page.
    /// </summary>
    [Fact]
    public async Task ATableKeyChangedElsewhere_KeepsThePageOfItsRow()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var (block, list) = s.Vm.Summary!.Blocks
            .Select(b => (Block: b, List: LiveEdit.FieldOrNull(s.Loader.LoadBlockDetails(s.Save.Path, b.Index), "_storeDataList")))
            .First(x => x.List?.Elements is { Count: > 0 });
        await LiveEdit.SelectBlockAsync(s.Vm, block);
        s.Vm.DrillIntoFieldCommand.Execute(s.Vm.CurrentBlock!.Fields[list!.FieldIndex]);
        s.Vm.DrillIntoElementCommand.Execute(s.Vm.VisibleElements[0].Block);
        var key = LiveEdit.Field(s.Vm.CurrentBlock!, "_storeKey");

        s.Loader.SetScalarField(block.Index, [new PathStep((uint)list.FieldIndex, 0)], key.FieldIndex,
            LiveEdit.EncodeLike(key, LiveEdit.Scalar(key) + 1));
        s.Vm.RefreshViewIfChangedElsewhere();

        Assert.False(s.Vm.IsShowingElements);
        Assert.StartsWith($"{LiveEdit.Scalar(key) + 1} ", s.Row("_storeKey").DisplayValue, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithNothingChanged_KeepsTheRowsAndTheTextBeingTyped()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        await s.Vm.NavigateToInventoryItemAsync(s.SecondItemOfABag());

        AssertTypingSurvivesARefresh(s);
    }

    [Fact]
    public async Task AfterTheWindowsOwnEdits_KeepsTheRowsAndTheTextBeingTyped()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        await s.RaiseAStackAsync();
        AssertTypingSurvivesARefresh(s);

        // The other direction of a field write stamps the view as well.
        s.Answer(true);
        await s.Vm.MakeFieldAbsentCommand.ExecuteAsync(s.Row(SaveSchemaNames.StackCount));
        Assert.False(s.Row(SaveSchemaNames.StackCount).Present);
        AssertTypingSurvivesARefresh(s);
    }

    [Fact]
    public async Task InsideAnOpenBatch_WaitsForItsCommit()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var item = s.SecondItemOfABag();
        await s.ShowBagAsync(item);
        var rows = s.Vm.VisibleElements.ToList();
        var list = ListOf(s, item);

        s.Loader.BeginDeferredRedecode();
        s.Loader.ListRemoveElement((int)item.BlockIndex, list.Path, list.Field, 0);
        s.Vm.RefreshViewIfChangedElsewhere();
        Assert.Equal(rows, s.Vm.VisibleElements);

        s.Loader.EndDeferredRedecode();
        s.Vm.RefreshViewIfChangedElsewhere();
        Assert.Equal(Contents(s.BagOf(item)), s.Vm.VisibleElements.Select(e => LiveEdit.Dump(e.Block)));
        Assert.Equal(rows.Count - 1, s.Vm.VisibleElements.Count);
    }

    /// <summary>The poll that calls it runs from the moment the window opens.</summary>
    [Fact]
    public void WithNoSaveOpen_DoesNothing()
    {
        if (!File.Exists("crimson_rs.dll")) return;
        var appData = Directory.CreateTempSubdirectory("crimson-view-refresh-").FullName;
        try
        {
            using var loader = new NativeSaveLoader();
            using var localization = new LocalizationProvider(new NativePazExtractor());
            var vm = LiveEdit.NewMain(loader, localization, appData);

            vm.RefreshViewIfChangedElsewhere();

            Assert.False(vm.HasSave);
            Assert.Empty(vm.VisibleFields);
        }
        finally
        {
            Directory.Delete(appData, recursive: true);
        }
    }

    private static void AssertTypingSurvivesARefresh(MainWindowSession s)
    {
        var rows = s.Vm.VisibleFields.ToList();
        var typing = s.Row(SaveSchemaNames.StackCount);
        s.Vm.SelectedField = typing;
        var text = 123456789.ToString(CultureInfo.InvariantCulture);
        typing.RawText = text;

        s.Vm.RefreshViewIfChangedElsewhere();

        Assert.Equal(rows, s.Vm.VisibleFields);
        Assert.Same(typing, s.Vm.SelectedField);
        Assert.Equal(text, typing.RawText);
    }

    private static List<string> Contents(DecodedFieldRow list) => list.Elements!.Select(LiveEdit.Dump).ToList();

    // Read before a batch opens: the tree is not re-decoded inside one.
    private static (PathStep[] Path, int Field) ListOf(MainWindowSession s, InventoryItemRecord item)
    {
        var inventory = LiveEdit.Field(s.Loader.LoadBlockDetails(s.Save.Path, (int)item.BlockIndex), SaveSchemaNames.InventoryList);
        return ([new PathStep((uint)inventory.FieldIndex, item.InventoryElementIndex)], s.BagOf(item).FieldIndex);
    }
}
