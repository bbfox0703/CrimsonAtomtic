using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Tools → Edit Contributions as the user drives it: the amounts typed into
/// the rows, the question before writing, and a list that another edit made
/// stale.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class ContributionEditorTests(GameDataFixture game)
{
    private async Task<(WorldEditSession Session, ContributionEditorViewModel Window)?> OpenAsync(bool answer = true)
    {
        if (await WorldEditSession.OpenAsync(game) is not { } s) return null;
        var window = await ContributionEditorViewModel.CreateAsync(s.Vm);
        window.ConfirmRequested = (_, _) => Task.FromResult(answer);
        Assert.True(window.Rows.Count(r => r.Entry.IsInSave) >= 2);
        Assert.Contains(window.Rows, r => !r.Entry.IsInSave);
        return (s, window);
    }

    private static Dictionary<uint, ulong> Amounts(WorldEditSession s) =>
        s.Vm.ScanContributions().ToDictionary(e => e.ItemKey, e => e.Amount);

    private static async Task AssertApplyWritesNothing(WorldEditSession s, ContributionEditorViewModel window)
    {
        var version = s.Loader.GetEditVersion();

        await window.ApplyCommand.ExecuteAsync(null);

        Assert.Equal(version, s.Loader.GetEditVersion());
        Assert.False(s.Vm.IsDirty);
        Assert.Equal(0, s.Vm.Journal.Count);
    }

    /// <summary>The amount is typed the way the grid shows the current one, with digit grouping.</summary>
    [Fact]
    public async Task Apply_WritesTheTypedAmount_AndShowsIt()
    {
        if (await OpenAsync() is not var (s, window)) return;
        using var _ = s;
        var expected = Amounts(s);
        var key = window.Rows[0].ItemKey;
        Assert.NotEqual(1234UL, expected[key]);
        expected[key] = 1234;
        window.Rows[0].NewAmountText = "1,234";

        await window.ApplyCommand.ExecuteAsync(null);

        Assert.Equal(expected, Amounts(s));
        Assert.True(s.Vm.IsDirty);
        Assert.Equal(1, s.Vm.Journal.Count);
        var row = window.Rows.Single(r => r.ItemKey == key);
        Assert.Equal(1234.ToString("N0", System.Globalization.CultureInfo.CurrentCulture), row.CurrentText);
    }

    [Theory]
    [InlineData("12", 12)]
    [InlineData(" 1234 ", 1234)]
    [InlineData("1,234", 1234)]
    [InlineData("12,345,678", 12345678)]
    public async Task SetAll_ReadsWholeNumbersWithOrWithoutGrouping(string text, int expected)
    {
        if (await OpenAsync() is not var (s, window)) return;
        using var _ = s;
        window.SetAllText = text;

        window.SetAllCommand.Execute(null);

        Assert.All(window.Rows, r => Assert.Equal(
            expected.ToString(System.Globalization.CultureInfo.InvariantCulture), r.NewAmountText));
    }

    /// <summary>
    /// A row addresses its stack by position. With an item before it gone, the
    /// same position holds its neighbour, which must keep its count.
    /// </summary>
    [Fact]
    public async Task Apply_AfterAnItemLeftTheContainer_RebuildsTheListInstead()
    {
        if (await OpenAsync() is not var (s, window)) return;
        using var _ = s;
        var row = window.Rows.First(r => r.Entry is { IsInSave: true } && r.Entry.ItemPath![1].ElementIndex > 0);
        var path = row.Entry.ItemPath!;
        row.NewAmountText = "777";
        s.Loader.ListRemoveElement(row.Entry.BlockIndex, [path[0]], (int)path[1].FieldIndex, 0);
        var inventory = LiveEdit.Dump(s.Block(SaveSchemaNames.InventorySaveData));

        await AssertApplyWritesNothing(s, window);

        Assert.Equal(inventory, LiveEdit.Dump(s.Block(SaveSchemaNames.InventorySaveData)));
        var rebuilt = window.Rows.Single(r => r.ItemKey == row.ItemKey);
        Assert.Equal(path[1].ElementIndex - 1, rebuilt.Entry.ItemPath![1].ElementIndex);
        Assert.Equal(row.Entry.Amount.ToString(System.Globalization.CultureInfo.InvariantCulture), rebuilt.NewAmountText);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData("1,5")] // a decimal comma, not 15
    [InlineData("1,23")]
    [InlineData("1234,567")]
    [InlineData(",123")]
    [InlineData("1,,234")]
    [InlineData("1,234,")]
    public async Task Apply_WithARowThatIsNoWholeNumber_WritesNothingAndNamesIt(string text)
    {
        if (await OpenAsync() is not var (s, window)) return;
        using var _ = s;
        window.Rows[0].NewAmountText = "777";
        window.Rows[1].NewAmountText = text;

        await AssertApplyWritesNothing(s, window);

        Assert.Contains(window.Rows[1].Name, window.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Apply_WithARowAboveTheStackLimit_WritesNothing()
    {
        if (await OpenAsync() is not var (s, window)) return;
        using var _ = s;
        window.Rows[0].NewAmountText = "777";
        window.Rows[1].NewAmountText =
            (window.Rows[1].MaxStack!.Value + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);

        await AssertApplyWritesNothing(s, window);
    }

    [Fact]
    public async Task Apply_AnsweredWithNo_WritesNothing()
    {
        if (await OpenAsync(answer: false) is not var (s, window)) return;
        using var _ = s;
        window.Rows[0].NewAmountText = "777";

        await AssertApplyWritesNothing(s, window);
    }

    /// <summary>A stack in the save cannot be 0, and an absent one at 0 stays absent.</summary>
    [Fact]
    public async Task SetAllToZero_KeepsOneOfEachStack_AndAddsNone()
    {
        if (await OpenAsync() is not var (s, window)) return;
        using var _ = s;
        var expected = window.Rows.ToDictionary(r => r.ItemKey, r => r.Entry.IsInSave ? 1UL : 0UL);
        window.SetAllText = "0";

        window.SetAllCommand.Execute(null);
        await window.ApplyCommand.ExecuteAsync(null);

        Assert.Equal(expected, Amounts(s));
        Assert.All(s.Vm.ScanContributions(), e => Assert.Equal(e.Amount > 0, e.IsInSave));
    }
}
