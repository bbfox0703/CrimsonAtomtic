using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// The main window's rows address their element by index. An insert or remove
/// made elsewhere moves the elements, so an edit from a row built before it
/// must be refused or still reach the element the row shows, never the
/// neighbour that took its index.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class StaleRowEditTests(GameDataFixture game)
{
    [Fact]
    public async Task Apply_OnARowWhoseElementMoved_WritesNothing()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var item = s.SecondItemOfABag();
        await s.Vm.NavigateToInventoryItemAsync(item);
        var row = s.Row(SaveSchemaNames.StackCount);
        s.RemoveFirstItemElsewhere(item);
        var before = s.DumpInventory(item);

        row.RawText = "7654";
        await s.Vm.CommitFieldEditCommand.ExecuteAsync(row);

        Assert.Equal(before, s.DumpInventory(item));
        AssertRefused(s, row);
        s.Vm.RefreshViewIfChangedElsewhere();
        Assert.False(string.IsNullOrEmpty(s.Vm.BulkOpStatus));

        // Opened again, the item takes the edit, and the refusal is off the screen.
        await s.Vm.NavigateToInventoryItemAsync(s.Loader.ListInventoryItems(out _).First(r => r.ItemNo == item.ItemNo));
        s.Vm.BulkOpStatus = "an earlier refusal";
        var again = s.Row(SaveSchemaNames.StackCount);
        again.RawText = "7654";
        await s.Vm.CommitFieldEditCommand.ExecuteAsync(again);
        Assert.Null(again.EditError);
        Assert.Null(s.Vm.BulkOpStatus);
    }

    [Fact]
    public async Task MakeAbsent_OnARowWhoseElementMoved_WritesNothing()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var item = s.SecondItemOfABag();
        await s.Vm.NavigateToInventoryItemAsync(item);
        var row = s.Row(SaveSchemaNames.StackCount);
        Assert.True(row.Present);
        s.RemoveFirstItemElsewhere(item);
        var before = s.DumpInventory(item);
        s.Answer(true);

        await s.Vm.MakeFieldAbsentCommand.ExecuteAsync(row);

        Assert.Equal(before, s.DumpInventory(item));
        AssertRefused(s, row);

        await s.Vm.NavigateToInventoryItemAsync(s.Loader.ListInventoryItems(out _).First(r => r.ItemNo == item.ItemNo));
        s.Vm.BulkOpStatus = "an earlier refusal";
        await s.Vm.MakeFieldAbsentCommand.ExecuteAsync(s.Row(SaveSchemaNames.StackCount));
        Assert.Equal(1, s.Vm.Journal.Count);
        Assert.Null(s.Vm.BulkOpStatus);
    }

    /// <summary>Refusing is fine, and so is removing the element the prompt named; its neighbour must stay.</summary>
    [Fact]
    public async Task Remove_OfAnElementThatMoved_NeverTakesItsNeighbour()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var item = s.SecondItemOfABag();
        await s.ShowBagAsync(item);
        var shown = s.Vm.VisibleElements[1];
        s.RemoveFirstItemElsewhere(item);
        var others = s.BagOf(item).Elements!.Select(LiveEdit.Dump).ToList();
        Assert.True(others.Remove(LiveEdit.Dump(shown.Block)));
        s.Answer(true);

        await s.Vm.RemoveElementCommand.ExecuteAsync(shown);

        var left = s.BagOf(item).Elements!.Select(LiveEdit.Dump).ToList();
        left.Remove(LiveEdit.Dump(shown.Block));
        Assert.Equal(others, left);
    }

    /// <summary>Refusing is fine, and so is filling the item whose button was pressed; its neighbour must stay.</summary>
    [Fact]
    public async Task FillStack_OfAnItemThatMoved_NeverFillsItsNeighbour()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var item = s.SecondItemOfABag();
        await s.ShowBagAsync(item);
        var shown = s.Vm.VisibleElements[1];
        Assert.True(shown.IsSingleFillCandidate);
        s.RemoveFirstItemElsewhere(item);
        var others = s.BagOf(item).Elements!.Select(LiveEdit.Dump).ToList();
        Assert.True(others.Remove(LiveEdit.Dump(shown.Block)));

        await s.Vm.BulkFillItemListMaxStackCommand.ExecuteAsync(shown);

        var after = s.BagOf(item).Elements!.Select(LiveEdit.Dump).ToList();
        Assert.All(others, other => Assert.Contains(other, after));
    }

    [Fact]
    public async Task MakeAbsent_WhenTheSaveChangesWhileItAsks_WritesNothing()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var item = s.SecondItemOfABag();
        await s.Vm.NavigateToInventoryItemAsync(item);
        var row = s.Row(SaveSchemaNames.StackCount);
        var before = s.DumpInventory(item);
        EditElsewhereWhileAsking(s);

        await s.Vm.MakeFieldAbsentCommand.ExecuteAsync(row);

        Assert.Single(s.Asked);
        AssertRefused(s, row);
        Assert.True(row.Present);
        Assert.Equal(before, s.DumpInventory(item));
    }

    [Fact]
    public async Task Apply_WhenTheSaveChangesWhileItAsks_WritesNothing()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var item = s.Loader.ListInventoryItems(out _)
            .First(r => !LiveEdit.Field(s.ItemOf(r), SaveSchemaNames.ValidSocketCount).Present);
        await s.Vm.NavigateToInventoryItemAsync(item);
        var row = s.Row(SaveSchemaNames.ValidSocketCount);
        var before = s.DumpInventory(item);
        EditElsewhereWhileAsking(s);

        row.RawText = "0";
        await s.Vm.CommitFieldEditCommand.ExecuteAsync(row);

        Assert.Single(s.Asked);
        AssertRefused(s, row);
        Assert.Equal("0", row.RawText);
        Assert.Equal(before, s.DumpInventory(item));
    }

    /// <summary>The template is addressed by index too: a stale one would clone another item.</summary>
    [Fact]
    public async Task AddItem_WithATemplateThatMoved_AddsNothingAndShowsTheListAsItIs()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var item = s.SecondItemOfABag();
        await s.ShowBagAsync(item);
        s.Vm.SelectedElement = s.Vm.VisibleElements[1];
        s.RemoveFirstItemElsewhere(item);
        var before = s.DumpInventory(item);

        await s.Vm.AddItemToCurrentListAsync(item.ItemKey);

        Assert.Equal(before, s.DumpInventory(item));
        AssertRefusedAndRefreshed(s, item);

        // The refreshed list can be added to.
        await s.Vm.AddItemToCurrentListAsync(item.ItemKey);
        Assert.Equal(s.Vm.VisibleElements.Count, s.BagOf(item).Elements!.Count);
        Assert.NotEqual(before, s.DumpInventory(item));
        Assert.Equal(1, s.Vm.Journal.Count);
    }

    [Fact]
    public async Task Remove_FromAStaleList_IsRefusedBeforeItAsks()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var item = s.SecondItemOfABag();
        await s.ShowBagAsync(item);
        var shown = s.Vm.VisibleElements[1];
        s.RemoveFirstItemElsewhere(item);
        var before = s.DumpInventory(item);
        s.Answer(true);

        await s.Vm.RemoveElementCommand.ExecuteAsync(shown);

        Assert.Empty(s.Asked);
        Assert.Equal(before, s.DumpInventory(item));
        AssertRefusedAndRefreshed(s, item);
    }

    [Fact]
    public async Task Remove_WhenTheListChangesWhileItAsks_RemovesNothing()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var item = s.SecondItemOfABag();
        await s.ShowBagAsync(item);
        var before = string.Empty;
        s.Vm.ConfirmRequested = (_, _) =>
        {
            s.RemoveFirstItemElsewhere(item);
            before = s.DumpInventory(item);
            // The poll goes on while the question is open, and makes the view current again.
            s.Vm.RefreshViewIfChangedElsewhere();
            return Task.FromResult(true);
        };

        await s.Vm.RemoveElementCommand.ExecuteAsync(s.Vm.VisibleElements[1]);

        Assert.Equal(before, s.DumpInventory(item));
        AssertRefusedAndRefreshed(s, item);
    }

    /// <summary>Saving does not rebuild the rows, so it must not make stale ones pass for current.</summary>
    [Fact]
    public async Task Apply_OnAStaleRowAfterASave_WritesNothing()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var item = s.SecondItemOfABag();
        await s.Vm.NavigateToInventoryItemAsync(item);
        var row = s.Row(SaveSchemaNames.StackCount);
        s.RemoveFirstItemElsewhere(item);
        Assert.True(s.Vm.HasUnsavedChanges);
        s.Answer(true);
        await s.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(s.Vm.HasUnsavedChanges);
        var before = s.DumpInventory(item);

        row.RawText = "7654";
        await s.Vm.CommitFieldEditCommand.ExecuteAsync(row);

        Assert.Equal(before, s.DumpInventory(item));
        AssertRefused(s, row);
    }

    /// <summary>A refresh that could not read the block leaves the old rows, which must stay refused.</summary>
    [Fact]
    public async Task Apply_AfterARefreshThatFailed_WritesNothing()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var item = s.SecondItemOfABag();
        await s.Vm.NavigateToInventoryItemAsync(item);
        var row = s.Row(SaveSchemaNames.StackCount);
        s.RemoveFirstItemElsewhere(item);
        var before = s.DumpInventory(item);
        s.Loader.Fail = call => call.Op == nameof(ISaveLoader.LoadBlockDetails);
        s.Vm.RefreshViewIfChangedElsewhere();
        s.Vm.RefreshViewIfChangedElsewhere();
        Assert.Equal(1, s.Loader.Injected);
        s.Loader.Fail = null;

        row.RawText = "7654";
        await s.Vm.CommitFieldEditCommand.ExecuteAsync(row);

        Assert.Equal(before, s.DumpInventory(item));
        AssertRefused(s, row);
    }

    /// <summary>A write right behind the read makes the rows old before they are shown.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Apply_WhenTheListChangedRightBehindTheRead_WritesNothing(bool readByARefresh)
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var item = s.SecondItemOfABag();
        if (readByARefresh)
        {
            await s.Vm.NavigateToInventoryItemAsync(item);
            LiveEdit.TouchElsewhere(s.Loader, s.Save.Path);
            s.Loader.AfterNextBlockRead = () => s.RemoveFirstItemElsewhere(item);
            s.Vm.RefreshViewIfChangedElsewhere();
        }
        else
        {
            s.Loader.AfterNextBlockRead = () => s.RemoveFirstItemElsewhere(item);
            await s.Vm.NavigateToInventoryItemAsync(item);
        }
        Assert.Null(s.Loader.AfterNextBlockRead);
        var row = s.Row(SaveSchemaNames.StackCount);
        var before = s.DumpInventory(item);

        row.RawText = "7654";
        await s.Vm.CommitFieldEditCommand.ExecuteAsync(row);

        Assert.Equal(before, s.DumpInventory(item));
        AssertRefused(s, row);
    }

    /// <summary>
    /// Opening a save takes seconds and the window stays usable: an edit
    /// pressed meanwhile belongs to the save it was typed into, not to the
    /// one that is there when its turn comes.
    /// </summary>
    [Fact]
    public async Task Apply_WhileAnotherSaveIsOpening_WritesNothingIntoThatSave()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var other = Path.Combine(s.Save.SlotDirectory, "other.save");
        File.Copy(s.Save.Path, other);
        var item = s.SecondItemOfABag();
        await s.Vm.NavigateToInventoryItemAsync(item);
        var row = s.Row(SaveSchemaNames.StackCount);
        var before = s.DumpInventory(item);
        using var opened = new ManualResetEventSlim();
        Hold(s, nameof(ISaveLoader.Load), opened);

        var load = s.Vm.LoadSaveCommand.ExecuteAsync(other);
        row.RawText = "7654";
        var apply = s.Vm.CommitFieldEditCommand.ExecuteAsync(row);
        opened.Set();
        await Task.WhenAll(load, apply);

        Assert.Equal(other, s.Vm.LoadedPath);
        Assert.Equal(before, s.DumpInventory(item));
        Assert.NotNull(row.EditError);
        Assert.False(s.Vm.HasUnsavedChanges);
    }

    /// <summary>Back works while an edit is written, and the list it shows must be the edited one.</summary>
    [Theory]
    [InlineData(3)]
    [InlineData(2)]
    public async Task Back_WhileAnEditIsWritten_ShowsRowsThatCanBeOpenedAndEdited(int toDepth)
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var item = s.SecondItemOfABag();
        await s.Vm.NavigateToInventoryItemAsync(item);
        using var written = new ManualResetEventSlim();
        Hold(s, nameof(ISaveLoader.SetScalarField), written);
        var row = s.Row(SaveSchemaNames.StackCount);
        row.RawText = "7654";
        var apply = s.Vm.CommitFieldEditCommand.ExecuteAsync(row);
        s.Vm.NavigateToDepthCommand.Execute(toDepth);
        written.Set();
        await apply;
        if (toDepth == 2)
        {
            s.Vm.DrillIntoFieldCommand.Execute(s.Row(SaveSchemaNames.ItemList).Row);
        }

        Assert.Equal(s.BagOf(item).Elements!.Select(LiveEdit.Dump),
            s.Vm.VisibleElements.Select(e => LiveEdit.Dump(e.Block)));
        s.Vm.DrillIntoElementCommand.Execute(s.Vm.VisibleElements[1].Block);
        var again = s.Row(SaveSchemaNames.StackCount);
        again.RawText = "7655";
        await s.Vm.CommitFieldEditCommand.ExecuteAsync(again);
        Assert.Equal(7655, LiveEdit.Scalar(s.ItemOf(item), SaveSchemaNames.StackCount));
    }

    /// <summary>The page is empty while its block loads again, and the finished write must cope with that.</summary>
    [Fact]
    public async Task Apply_WhoseBlockIsSelectedAgainMeanwhile_IsWrittenAndShown()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var item = s.SecondItemOfABag();
        await s.Vm.NavigateToInventoryItemAsync(item);
        var row = s.Row(SaveSchemaNames.StackCount);
        var block = s.Vm.SelectedBlock!;
        using var written = new ManualResetEventSlim();
        using var read = new ManualResetEventSlim();
        using var reading = new ManualResetEventSlim();
        s.Loader.Fail = call =>
        {
            if (call.Op == nameof(ISaveLoader.SetScalarField))
            {
                written.Wait(TimeSpan.FromSeconds(30));
            }
            // The read of the selection alone: the one after the edit goes through.
            else if (call.Op == nameof(ISaveLoader.LoadBlockDetails) && !reading.IsSet)
            {
                reading.Set();
                read.Wait(TimeSpan.FromSeconds(30));
            }
            return false;
        };
        row.RawText = "7654";
        var apply = s.Vm.CommitFieldEditCommand.ExecuteAsync(row);
        s.Vm.SelectedBlock = null;
        var shown = LiveEdit.SelectBlockAsync(s.Vm, block);
        Assert.True(reading.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));

        written.Set();
        await apply;
        read.Set();
        await shown;

        Assert.Null(row.EditError);
        Assert.Equal(7654, LiveEdit.Scalar(s.ItemOf(item), SaveSchemaNames.StackCount));
        Assert.Equal(s.DumpInventory(item), LiveEdit.Dump(s.Vm.CurrentBlock!));
    }

    /// <summary>Go reads its block while another save opens; the old save's page must not appear in the new one.</summary>
    [Fact]
    public async Task Goto_ReadBeforeAnotherSaveOpened_ShowsNothingOfIt()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var other = Path.Combine(s.Save.SlotDirectory, "other.save");
        File.Copy(s.Save.Path, other);
        s.Loader.AfterNextBlockRead = () => s.Vm.LoadSaveCommand.ExecuteAsync(other).GetAwaiter().GetResult();

        await s.Vm.NavigateToInventoryItemAsync(s.SecondItemOfABag());

        Assert.Equal(other, s.Vm.LoadedPath);
        Assert.Null(s.Vm.CurrentBlock);
        Assert.Null(s.Vm.SelectedBlock);
    }

    /// <summary>An element that is not of the list on screen has no index there.</summary>
    [Fact]
    public async Task DrillInto_AnElementOfAnOlderRead_OpensNothing()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var item = s.SecondItemOfABag();
        await s.ShowBagAsync(item);
        var old = s.Vm.VisibleElements[1].Block;
        LiveEdit.TouchElsewhere(s.Loader, s.Save.Path);
        s.Vm.RefreshViewIfChangedElsewhere();
        Assert.NotSame(old, s.Vm.VisibleElements[1].Block);

        s.Vm.DrillIntoElementCommand.Execute(old);

        Assert.True(s.Vm.IsShowingElements);
    }

    /// <summary>The user's own change of an item's key does not make it another item.</summary>
    [Fact]
    public async Task Apply_OfANewItemKey_StaysOnTheItem()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var item = s.SecondItemOfABag();
        await s.Vm.NavigateToInventoryItemAsync(item);
        var row = s.Row(SaveSchemaNames.ItemKey);
        row.RawText = (item.ItemKey + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);

        await s.Vm.CommitFieldEditCommand.ExecuteAsync(row);

        Assert.Null(row.EditError);
        Assert.Same(row, s.Row(SaveSchemaNames.ItemKey));
        Assert.Equal(item.ItemKey + 1, (uint)LiveEdit.Scalar(s.Vm.CurrentBlock!, SaveSchemaNames.ItemKey));
    }

    /// <summary>Each of the window's own edits leaves its view current for the next one.</summary>
    [Fact]
    public async Task OwnEditsInARow_AreAllAccepted()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var item = s.SecondItemOfABag();
        // Opened after an edit made elsewhere: the rows are as new as the save.
        LiveEdit.TouchElsewhere(s.Loader, s.Save.Path);
        await s.Vm.NavigateToInventoryItemAsync(item);
        s.Answer(true);
        foreach (var count in new[] { "3", "4" })
        {
            var row = s.Row(SaveSchemaNames.StackCount);
            row.RawText = count;
            await s.Vm.CommitFieldEditCommand.ExecuteAsync(row);
            Assert.Null(row.EditError);
        }
        await s.Vm.SaveCommand.ExecuteAsync(null);
        await s.Vm.MakeFieldAbsentCommand.ExecuteAsync(s.Row(SaveSchemaNames.StackCount));
        Assert.False(LiveEdit.Field(s.ItemOf(item), SaveSchemaNames.StackCount).Present);

        s.Vm.NavigateToDepthCommand.Execute(3);
        var count0 = s.Vm.VisibleElements.Count;
        await s.Vm.AddItemToCurrentListAsync(item.ItemKey);
        Assert.Equal(count0 + 1, s.BagOf(item).Elements!.Count);
        await s.Vm.RemoveElementCommand.ExecuteAsync(s.Vm.VisibleElements[^1]);
        await s.Vm.RemoveElementCommand.ExecuteAsync(s.Vm.VisibleElements[^1]);
        Assert.Equal(count0 - 1, s.BagOf(item).Elements!.Count);
    }

    /// <summary>
    /// A grant writes to the inventory whatever is on screen; another block's
    /// view must not be rebuilt from the inventory's content.
    /// </summary>
    [Fact]
    public async Task Grant_WhileAnotherBlockIsShown_LeavesThatBlockOnScreen()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var item = s.SecondItemOfABag();
        var other = s.Vm.VisibleBlocks.First(b => b.ClassName == SaveSchemaNames.KnowledgeSaveData);
        await LiveEdit.SelectBlockAsync(s.Vm, other);

        var (ok, message) = await s.Vm.GrantItemToContainerAsync(item.InventoryKey, item.ItemKey);

        Assert.True(ok, message);
        Assert.Equal(other.ClassName, s.Vm.CurrentBlock!.ClassName);
    }

    /// <summary>Make every call of an op wait for its event, as a long one would take its time.</summary>
    private static void Hold(MainWindowSession s, string op, ManualResetEventSlim until) => s.Loader.Fail = call =>
    {
        if (call.Op == op)
        {
            until.Wait(TimeSpan.FromSeconds(30));
        }
        return false;
    };

    private static void AssertRefusedAndRefreshed(MainWindowSession s, InventoryItemRecord item)
    {
        Assert.False(string.IsNullOrEmpty(s.Vm.BulkOpStatus));
        Assert.Equal(0, s.Vm.Journal.Count);
        Assert.Equal(s.BagOf(item).Elements!.Select(LiveEdit.Dump),
            s.Vm.VisibleElements.Select(e => LiveEdit.Dump(e.Block)));
    }

    private static void EditElsewhereWhileAsking(MainWindowSession s) => s.Vm.ConfirmRequested = (title, _) =>
    {
        s.Asked.Add(title);
        LiveEdit.TouchElsewhere(s.Loader, s.Save.Path);
        return Task.FromResult(true);
    };

    private static void AssertRefused(MainWindowSession s, FieldRowViewModel row)
    {
        Assert.NotNull(row.EditError);
        Assert.Equal(0, s.Vm.Journal.Count);
        // A refresh takes the row's error away, so the status line has to say it too.
        Assert.Equal(row.EditError, s.Vm.BulkOpStatus);
    }
}
