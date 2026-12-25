using System.Globalization;
using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// The field editor's Apply and Make absent. The game stores a default by
/// leaving the field absent, so writing a present zero and dropping a field
/// both ask first; an edit that is refused or fails leaves the save and the
/// typed text alone.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class FieldPresenceEditTests(GameDataFixture game)
{
    private static InventoryItemRecord ItemWithoutSockets(MainWindowSession s) => s.Loader.ListInventoryItems(out _)
        .First(r => !LiveEdit.Field(s.ItemOf(r), SaveSchemaNames.ValidSocketCount).Present);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ZeroInAnAbsentField_AsksFirst(bool write)
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var item = ItemWithoutSockets(s);
        await s.Vm.NavigateToInventoryItemAsync(item);
        var row = s.Row(SaveSchemaNames.ValidSocketCount);
        s.Answer(write);

        row.RawText = "0";
        await s.Vm.CommitFieldEditCommand.ExecuteAsync(row);

        Assert.Single(s.Asked);
        Assert.Null(row.EditError);
        Assert.Equal(write, row.Present);
        if (!write)
        {
            Assert.False(LiveEdit.Field(s.ItemOf(item), SaveSchemaNames.ValidSocketCount).Present);
            s.AssertNothingEdited();
            return;
        }
        Assert.True(s.Vm.HasUnsavedChanges);
        Assert.Equal(0, WrittenField(s, item, SaveSchemaNames.ValidSocketCount, LiveEdit.Scalar));
    }

    [Fact]
    public async Task AnyOtherValueInAnAbsentField_IsWrittenWithoutAsking()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var item = ItemWithoutSockets(s);
        await s.Vm.NavigateToInventoryItemAsync(item);
        var row = s.Row(SaveSchemaNames.ValidSocketCount);
        s.Answer(false);

        row.RawText = "1";
        await s.Vm.CommitFieldEditCommand.ExecuteAsync(row);

        Assert.Empty(s.Asked);
        Assert.Null(row.EditError);
        Assert.True(row.Present);
        Assert.Equal(1, WrittenField(s, item, SaveSchemaNames.ValidSocketCount, LiveEdit.Scalar));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MakeAbsent_AsksFirst(bool agree)
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var item = s.SecondItemOfABag();
        await s.Vm.NavigateToInventoryItemAsync(item);
        var row = s.Row(SaveSchemaNames.StackCount);
        Assert.True(row.Present);
        var before = s.DumpInventory(item);
        s.Answer(agree);

        await s.Vm.MakeFieldAbsentCommand.ExecuteAsync(row);

        Assert.Single(s.Asked);
        Assert.Null(row.EditError);
        Assert.Equal(!agree, row.Present);
        if (!agree)
        {
            Assert.Equal(before, s.DumpInventory(item));
            s.AssertNothingEdited();
            return;
        }
        Assert.Equal(string.Empty, row.RawText);
        Assert.True(s.Vm.HasUnsavedChanges);
        Assert.Equal(1, s.Vm.Journal.Count);
        Assert.False(WrittenField(s, item, SaveSchemaNames.StackCount, f => f.Present));
    }

    [Theory]
    [InlineData("99999999999999999999")]
    [InlineData("abc")]
    [InlineData("")]
    public async Task TextTheTypeCannotHold_IsRefusedAndKeptAsTyped(string typed)
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        await s.Vm.NavigateToInventoryItemAsync(s.SecondItemOfABag());
        var row = s.Row(SaveSchemaNames.StackCount);

        row.RawText = typed;
        await s.Vm.CommitFieldEditCommand.ExecuteAsync(row);

        Assert.NotNull(row.EditError);
        Assert.Equal(typed, row.RawText);
        Assert.Equal(0, s.Loader.Count(nameof(ISaveLoader.SetScalarField)));
        s.AssertNothingEdited();
    }

    /// <summary>The native core's refusal is named to the user, on both write surfaces.</summary>
    [Fact]
    public async Task AWriteTheNativeCoreRefuses_IsReportedAndEditsNothing()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        await s.Vm.NavigateToInventoryItemAsync(ItemWithoutSockets(s));
        s.Answer(true);
        s.Loader.Fail = c => c.Op is nameof(ISaveLoader.SetScalarField) or nameof(ISaveLoader.SetScalarFieldPresent);

        var stack = s.Row(SaveSchemaNames.StackCount);
        var typed = (long.Parse(stack.RawText, CultureInfo.InvariantCulture) + 1).ToString(CultureInfo.InvariantCulture);
        stack.RawText = typed;
        await s.Vm.CommitFieldEditCommand.ExecuteAsync(stack);
        Assert.Equal(1, s.Loader.Injected);
        Assert.Contains(s.Loader.ErrorCodeName, stack.EditError);
        Assert.Equal(typed, stack.RawText);

        await s.Vm.MakeFieldAbsentCommand.ExecuteAsync(stack);
        Assert.Equal(2, s.Loader.Injected);
        Assert.Contains(s.Loader.ErrorCodeName, stack.EditError);
        Assert.True(stack.Present);

        var sockets = s.Row(SaveSchemaNames.ValidSocketCount);
        sockets.RawText = "1";
        await s.Vm.CommitFieldEditCommand.ExecuteAsync(sockets);
        Assert.Equal(3, s.Loader.Injected);
        Assert.Contains(s.Loader.ErrorCodeName, sockets.EditError);
        Assert.False(sockets.Present);

        s.AssertNothingEdited();
    }

    private static T WrittenField<T>(MainWindowSession s, InventoryItemRecord item, string field, Func<DecodedFieldRow, T> read)
    {
        var (fresh, _) = LiveEdit.WriteAndReload(s.Loader, s.Save);
        using (fresh)
        {
            return read(LiveEdit.Field(MainWindowSession.ItemOf(fresh, s.Save.Path, item), field));
        }
    }
}
