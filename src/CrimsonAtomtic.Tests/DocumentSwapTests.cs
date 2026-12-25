using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Opening a save takes seconds and the windows stay usable meanwhile. A
/// command given in that time was meant for the save that was open, so it
/// must not run on the one that replaced it.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class DocumentSwapTests(GameDataFixture game)
{
    /// <summary>Open another save, hold it half open until the command waits, and let both finish.</summary>
    private static async Task DuringALoadAsync(MainWindowSession s, Func<Task> command, bool loadWhenAsked)
    {
        var other = Path.Combine(s.Save.SlotDirectory, "other.save");
        File.Copy(s.Save.Path, other);
        using var opened = new ManualResetEventSlim();
        s.Loader.Fail = call =>
        {
            if (call.Op == nameof(RustInterop.ISaveLoader.Load))
            {
                opened.Wait(TimeSpan.FromSeconds(30));
            }
            return false;
        };
        Task? load = null;
        s.Vm.ConfirmRequested = (_, _) =>
        {
            load ??= s.Vm.LoadSaveCommand.ExecuteAsync(other);
            opened.Set();
            return Task.FromResult(true);
        };
        if (!loadWhenAsked)
        {
            load = s.Vm.LoadSaveCommand.ExecuteAsync(other);
        }

        var running = command();
        if (!loadWhenAsked)
        {
            opened.Set();
        }
        await running;

        Assert.SkipWhen(load is null, "The test save has nothing left for this command to change, so it did not ask.");
        await load!;
        Assert.Equal(other, s.Vm.LoadedPath);
        Assert.Equal(0UL, s.Loader.GetMutationVersion());
        Assert.False(s.Vm.HasUnsavedChanges);
        Assert.Equal(0, s.Vm.Journal.Count);
        // Opening the save closed the window the command was given in.
        Assert.False(string.IsNullOrEmpty(s.Vm.BulkOpStatus));
    }

    [Theory]
    [InlineData(FriendlinessGroup.Animals)]
    [InlineData(FriendlinessGroup.Npcs)]
    public async Task RaiseFriendliness_ConfirmedWhileAnotherSaveOpens_WritesNothing(FriendlinessGroup group)
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;

        await DuringALoadAsync(s, () => s.Vm.RaiseFriendlinessAsync(group), loadWhenAsked: true);
    }

    [Fact]
    public async Task UnlockAllAbyssGates_ConfirmedWhileAnotherSaveOpens_WritesNothing()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;

        await DuringALoadAsync(s, () => s.Vm.UnlockAllAbyssGatesCommand.ExecuteAsync(null), loadWhenAsked: true);
    }

    /// <summary>The save on disk must not be replaced by the content of the one that was opened.</summary>
    [Fact]
    public async Task Save_WhileAnotherSaveOpens_LeavesTheFileAlone()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        await s.RaiseAStackAsync();
        var before = await File.ReadAllBytesAsync(s.Save.Path, TestContext.Current.CancellationToken);
        var written = File.GetLastWriteTimeUtc(s.Save.Path);

        await DuringALoadAsync(s, () => s.Vm.SaveCommand.ExecuteAsync(null), loadWhenAsked: false);

        Assert.Equal(0, s.Loader.Count(nameof(RustInterop.ISaveLoader.WriteToFile)));
        Assert.Equal(before, await File.ReadAllBytesAsync(s.Save.Path, TestContext.Current.CancellationToken));
        Assert.Equal(written, File.GetLastWriteTimeUtc(s.Save.Path));
    }

    [Fact]
    public async Task SaveAs_WhileAnotherSaveOpens_WritesNoFile()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        await s.RaiseAStackAsync();
        var target = Path.Combine(s.Save.SlotDirectory, "copy.save");

        await DuringALoadAsync(s, () => s.Vm.SaveAsCommand.ExecuteAsync(target), loadWhenAsked: false);

        Assert.False(File.Exists(target));
    }

    [Fact]
    public async Task FactionRelations_AppliedWhileAnotherSaveOpens_WriteNothing()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var entry = s.Vm.ScanFactionRelations()[0];
        var other = Enum.GetValues<FactionRelation>().First(r => r != entry.PlayerToFaction);
        FactionRelationApplyResult? result = null;

        await DuringALoadAsync(s,
            async () => result = await s.Vm.ApplyFactionRelationsAsync([new FactionRelationChange(entry.FactionKey, other)], []),
            loadWhenAsked: false);

        Assert.Equal(0, result!.Applied);
        Assert.Equal(s.Vm.BulkOpStatus, result.Error);
    }

    [Fact]
    public async Task LearnKnowledge_WhileAnotherSaveOpens_WritesNothing()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var known = s.Vm.GetLearnedKnowledgeKeys()!;
        var key = game.Localization!.EnumerateKnowledgeByNamePrefix("").Select(e => e.KnowledgeKey).First(k => !known.Contains(k));
        (bool Ok, int Applied, string Message) result = default;

        await DuringALoadAsync(s, async () => result = await s.Vm.LearnKnowledgeAsync([key]), loadWhenAsked: false);

        Assert.False(result.Ok);
        Assert.Equal(s.Vm.BulkOpStatus, result.Message);
    }

    [Fact]
    public async Task UnlockDragon_WhileAnotherSaveOpens_WritesNothing()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var dragon = MountCatalog.All.Single(m => m.Kind == MountUnlockKind.DragonTransplant);
        (bool Ok, string Message) result = default;

        await DuringALoadAsync(s, async () => result = await s.Vm.UnlockMountAsync(dragon), loadWhenAsked: false);

        Assert.False(result.Ok);
        Assert.Equal(s.Vm.BulkOpStatus, result.Message);
    }

    [Fact]
    public async Task GrantItem_WhileAnotherSaveOpens_WritesNothing()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var item = s.SecondItemOfABag();
        (bool Ok, string Message) result = default;

        await DuringALoadAsync(s,
            async () => result = await s.Vm.GrantItemToContainerAsync(item.InventoryKey, item.ItemKey), loadWhenAsked: false);

        Assert.False(result.Ok);
        Assert.Equal(s.Vm.BulkOpStatus, result.Message);
    }
}
