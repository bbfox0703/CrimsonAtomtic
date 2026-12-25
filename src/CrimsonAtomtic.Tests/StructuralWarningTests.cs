using CrimsonAtomtic.Ui.Services;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// The warning that the game may fail to load a length-changing edit belongs
/// to one document: agreeing to it for one says nothing about the next.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class StructuralWarningTests(GameDataFixture game)
{
    [Fact]
    public async Task AnotherSave_WarnsAgain()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var other = Path.Combine(s.Save.SlotDirectory, "other.save");
        File.Copy(s.Save.Path, other);
        await s.RemoveAnItemAsync();
        s.Answer(true);
        await s.Vm.SaveCommand.ExecuteAsync(null);
        Assert.Single(s.Asked);

        await s.Vm.LoadSaveCommand.ExecuteAsync(other);
        Assert.False(s.Loader.HasStructuralEdit);
        await s.RemoveAnItemAsync();
        s.Answer(true);
        await s.Vm.SaveCommand.ExecuteAsync(null);

        Assert.Single(s.Asked);
        Assert.False(s.Vm.HasUnsavedChanges);
    }

    [Fact]
    public async Task TheDocumentSaveAsMovedTo_WarnsAgain()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        await s.RemoveAnItemAsync();
        s.Answer(true);
        await s.Vm.SaveAsCommand.ExecuteAsync(Path.Combine(s.Save.SlotDirectory, "copy.save"));
        Assert.Single(s.Asked);
        Assert.False(s.Loader.HasStructuralEdit);

        await s.RemoveAnItemAsync();
        s.Answer(true);
        await s.Vm.SaveCommand.ExecuteAsync(null);

        Assert.Single(s.Asked);
        Assert.False(s.Vm.HasUnsavedChanges);
    }

    [Fact]
    public async Task SaveAs_Declined_WritesNothingAndKeepsTheDocument()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        await s.RemoveAnItemAsync();
        var target = Path.Combine(s.Save.SlotDirectory, "copy.save");
        var replaced = 0;
        s.Vm.DocumentReplaced += () => replaced++;
        s.Answer(false);

        await s.Vm.SaveAsCommand.ExecuteAsync(target);

        Assert.Single(s.Asked);
        Assert.False(File.Exists(target));
        Assert.Equal(0, replaced);
        Assert.Equal(s.Save.Path, s.Vm.LoadedPath);
        Assert.True(s.Vm.HasUnsavedChanges);
        Assert.Equal(1, s.Vm.Journal.Count);
    }
}
