using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// The custom gem sets dialog (<see cref="CustomGemSetsEditorViewModel"/>):
/// the n-th cell is socket n, and what Save stores is what Apply Set later
/// writes into sockets, so a bad cell must stop the whole save.
/// </summary>
public sealed class CustomGemSetsEditorTests : IDisposable
{
    private const uint GemA = 1002972;
    private const uint GemB = 1002970;

    private readonly string _dir = Directory.CreateTempSubdirectory("crimson-gem-sets-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private CustomGemSetsEditorViewModel Editor(IReadOnlyList<CustomGemSet>? existing = null, Func<uint, bool?>? isGem = null) =>
        new(new ScratchPlatformPaths(_dir), existing, isGem);

    /// <summary>The sets in the file, not the ones held in memory.</summary>
    private CustomGemSet[]? Stored() => AppSettingsStore.Load(_dir).CustomGemSets;

    private static void Type(CustomGemSetEditorRow row, params string[] cells)
    {
        for (var i = 0; i < cells.Length; i++)
        {
            row.Cells[i].KeyText = cells[i];
        }
    }

    [Fact]
    public async Task Save_KeepsEachGemInItsSocketsPosition()
    {
        var vm = Editor();
        Type(vm.Rows[0], "", $"{GemA}", "", $" {GemB} ", "");

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.True(vm.Saved);
        Assert.Equal([0, GemA, 0, GemB], Stored()![0].GemKeys);
    }

    /// <summary>A set without keys is what the Apply Set list treats as undefined.</summary>
    [Fact]
    public async Task Save_StoresABlankRowAsAnUndefinedSet()
    {
        var vm = Editor();
        Type(vm.Rows[1], $"{GemA}");

        await vm.SaveCommand.ExecuteAsync(null);

        var stored = Stored()!;
        Assert.Equal(CustomGemSetsEditorViewModel.SlotCount, stored.Length);
        Assert.Empty(stored[0].GemKeys);
        Assert.Equal([GemA], stored[1].GemKeys);
        Assert.Empty(stored[2].GemKeys);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("-1")]
    [InlineData("4294967296")]
    public async Task Save_WithACellThatIsNoItemKey_StoresNothing(string text)
    {
        CustomGemSet[] earlier = [new() { Label = "Earlier", GemKeys = [GemB] }];
        Assert.True(await AppSettingsStore.UpdateAsync(_dir, s => s with { CustomGemSets = earlier }));
        var vm = Editor(earlier);
        Type(vm.Rows[0], $"{GemA}");
        Type(vm.Rows[1], $"{GemA}", text);

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.False(vm.Saved);
        Assert.Contains("Set 2", vm.StatusMessage, StringComparison.Ordinal);
        Assert.Contains($"\"{text}\"", vm.StatusMessage, StringComparison.Ordinal);
        Assert.Equal([GemB], Assert.Single(Stored()!).GemKeys);
    }

    [Fact]
    public async Task Save_WithAnItemThatIsNoGem_StoresNothing()
    {
        var vm = Editor(isGem: key => key != GemB);
        Type(vm.Rows[0], $"{GemA}");
        Type(vm.Rows[2], $"{GemA}", $"{GemB}");

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.False(vm.Saved);
        Assert.Contains($"Set 3: {GemB} is not a gem", vm.StatusMessage, StringComparison.Ordinal);
        Assert.Null(Stored());
    }

    /// <summary>Without game data nothing tells a gem from another item, so the keys are taken as typed.</summary>
    [Fact]
    public async Task Save_WithoutGameData_TakesTheKeysAsTyped()
    {
        var vm = Editor(isGem: _ => null);
        Type(vm.Rows[0], $"{GemA}");

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.True(vm.Saved);
        Assert.Equal([GemA], Stored()![0].GemKeys);
    }

    [Fact]
    public async Task AStoredSet_IsShownByPositionAndSavedBackUnchanged()
    {
        var vm = Editor([new CustomGemSet { Label = "Mine", GemKeys = [0, GemA, 0, GemB] }]);

        Assert.Equal(CustomGemSetsEditorViewModel.SlotCount, vm.Rows.Count);
        Assert.All(vm.Rows, r => Assert.Equal(CustomGemSetsEditorViewModel.MaxGemsPerSet, r.Cells.Count));
        Assert.Equal(["", $"{GemA}", "", $"{GemB}", ""], vm.Rows[0].Cells.Select(c => c.KeyText));

        await vm.SaveCommand.ExecuteAsync(null);

        var stored = Stored()![0];
        Assert.Equal("Mine", stored.Label);
        Assert.Equal([0, GemA, 0, GemB], stored.GemKeys);
    }

    [Fact]
    public async Task Save_NamesAnUnlabelledSetAndKeepsTheOtherSettings()
    {
        Assert.True(await AppSettingsStore.UpdateAsync(_dir, s => s with { UiLanguage = "ja" }));
        var vm = Editor();
        vm.Rows[1].Label = "  ";
        Type(vm.Rows[1], $"{GemA}");

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal("Custom Set 2", Stored()![1].Label);
        Assert.Equal("ja", AppSettingsStore.Load(_dir).UiLanguage);
    }

    [Fact]
    public async Task Save_ThatCannotWriteTheSettings_SaysSo()
    {
        // A file where the settings folder should be makes the write fail.
        var blocked = Path.Combine(_dir, "blocked");
        await File.WriteAllTextAsync(blocked, "");
        var vm = new CustomGemSetsEditorViewModel(new ScratchPlatformPaths(blocked), null);
        Type(vm.Rows[0], $"{GemA}");

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.False(vm.Saved);
        Assert.StartsWith("Save failed", vm.StatusMessage, StringComparison.Ordinal);
    }
}
