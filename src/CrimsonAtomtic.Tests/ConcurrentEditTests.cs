using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Two edits that overlap: one tool asks its question, or waits for its turn,
/// while another writes. The second one must act on what the save holds by
/// then, or refuse.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class ConcurrentEditTests(GameDataFixture game)
{
    private sealed record Session(ScratchSave Save, NativeSaveLoader Native, FaultInjectingLoader Loader, MainWindowViewModel Vm)
        : IDisposable
    {
        public void Dispose()
        {
            Native.Dispose();
            Save.Dispose();
        }

        public int KnowledgeCount(uint key)
        {
            var block = Vm.Summary!.Blocks.First(b => b.ClassName == SaveSchemaNames.KnowledgeSaveData);
            return LiveEdit.Field(Loader.LoadBlockDetails(Save.Path, block.Index), SaveSchemaNames.List)
                .Elements!.Count(e => LiveEdit.Scalar(e, SaveSchemaNames.Key) == key);
        }
    }

    private async Task<Session?> OpenAsync()
    {
        if (game.Localization is not { } localization || TestSaves.Newest() is not { } live) return null;
        var save = new ScratchSave(live);
        var native = new NativeSaveLoader();
        var loader = new FaultInjectingLoader(native);
        return new Session(save, native, loader, await LiveEdit.OpenMainAsync(loader, localization, save));
    }

    [Fact]
    public async Task AWriteThatRolledBack_LeavesNothingToSave()
    {
        using var s = await OpenAsync();
        if (s is null) return;
        s.Loader.Fail = c => c.Op == nameof(ISaveLoader.SetScalarFieldsBatch);
        var item = s.Loader.ListInventoryItems(out _)[0];

        var (ok, _) = await s.Vm.GrantItemToContainerAsync(item.InventoryKey, item.ItemKey);

        Assert.False(ok);
        Assert.Equal(1, s.Loader.Injected);
        Assert.False(s.Vm.HasUnsavedChanges);

        s.Loader.Fail = null;
        (ok, _) = await s.Vm.GrantItemToContainerAsync(item.InventoryKey, item.ItemKey);
        Assert.True(ok);
        Assert.True(s.Vm.HasUnsavedChanges);
    }

    [Fact]
    public async Task LearningTheSameKeyTwiceAtOnce_AddsItOnce()
    {
        using var s = await OpenAsync();
        if (s is null) return;
        var learned = s.Vm.GetLearnedKnowledgeKeys()!;
        var key = game.Localization!.EnumerateKnowledgeByNamePrefix("Knowledge_")
            .Select(e => e.KnowledgeKey).First(k => !learned.Contains(k));

        await Task.WhenAll(s.Vm.LearnKnowledgeAsync([key]), s.Vm.LearnKnowledgeAsync([key]));

        Assert.Equal(1, s.KnowledgeCount(key));
    }

    [Fact]
    public async Task AGateLearnedWhileTheBulkUnlockAsks_IsNotAddedAgain()
    {
        using var s = await OpenAsync();
        if (s is null) return;
        var learned = s.Vm.GetLearnedKnowledgeKeys()!;
        var missing = game.Localization!.EnumerateKnowledgeByNamePrefix("AbyssGate_")
            .Select(e => e.KnowledgeKey).Where(k => !learned.Contains(k)).ToList();
        if (missing.Count == 0) return;
        s.Vm.ConfirmRequested = async (_, _) =>
        {
            await s.Vm.LearnKnowledgeAsync([missing[0]]);
            return true;
        };

        await s.Vm.UnlockAllAbyssGatesCommand.ExecuteAsync(null);

        Assert.All(missing, k => Assert.Equal(1, s.KnowledgeCount(k)));
    }

    /// <summary>
    /// The main window's Mark and the challenge window's sweep on the same
    /// challenge: whichever comes second finds the save changed.
    /// </summary>
    [Fact]
    public async Task MarkAndSweepOfOneChallenge_CompleteItOnce()
    {
        using var s = await OpenAsync();
        if (s is null) return;
        var candidates = s.Vm.ScanSealedArtifactCandidates().Candidates;
        if (candidates.Count == 0) return;
        var c = candidates[0];
        await LiveEdit.SelectBlockAsync(s.Vm, s.Vm.VisibleBlocks.Single(b => b.Index == c.MissionTopBlockIdx));
        s.Vm.DrillIntoFieldCommand.Execute(s.Vm.CurrentBlock!.Fields[c.MissionListFieldIdx]);
        s.Vm.DrillIntoElementCommand.Execute(Missions()[c.CatalogElementIdx]);
        var answer = new TaskCompletionSource<bool>();
        s.Vm.ConfirmRequested = (_, _) => answer.Task;
        var window = await SealedArtifactChallengeViewModel.CreateAsync(s.Vm);
        window.ConfirmRequested = (_, _) => Task.FromResult(true);
        foreach (var r in window.Rows)
        {
            r.IsChecked = r.CatalogKey == c.CatalogKey;
        }
        var before = Missions().Count;

        var mark = s.Vm.MarkCurrentChallengeCompleteCommand.ExecuteAsync(null);
        var sweep = window.CompleteSelectedCommand.ExecuteAsync(null);
        answer.SetResult(true);
        await Task.WhenAll(mark, sweep);

        Assert.Equal(1, Missions().Count(m => LiveEdit.Scalar(m, SaveSchemaNames.Key) == c.FollowUpKey));
        Assert.Equal(before + 1, Missions().Count);
        Assert.Equal(1, s.Vm.Journal.Count);

        IReadOnlyList<BlockDetails> Missions() =>
            s.Loader.LoadBlockDetails(s.Save.Path, c.MissionTopBlockIdx).Fields[c.MissionListFieldIdx].Elements!;
    }

    /// <summary>Mark reads its challenge through the index of the row on screen.</summary>
    [Fact]
    public async Task Mark_OnAChallengeThatMoved_WritesNothing()
    {
        using var s = await OpenAsync();
        if (s is null) return;
        var candidates = s.Vm.ScanSealedArtifactCandidates().Candidates;
        if (candidates.Count == 0) return;
        var c = candidates[0];
        await LiveEdit.SelectBlockAsync(s.Vm, s.Vm.VisibleBlocks.Single(b => b.Index == c.MissionTopBlockIdx));
        var list = s.Vm.CurrentBlock!.Fields[c.MissionListFieldIdx];
        s.Vm.DrillIntoFieldCommand.Execute(list);
        s.Vm.DrillIntoElementCommand.Execute(list.Elements![c.CatalogElementIdx]);
        Assert.True(s.Vm.IsCurrentChallengeMarkable);
        var asked = 0;
        s.Vm.ConfirmRequested = (_, _) =>
        {
            asked++;
            return Task.FromResult(true);
        };
        s.Loader.ListCloneElement(c.MissionTopBlockIdx, [], c.MissionListFieldIdx, 0, 0);
        var version = s.Loader.GetMutationVersion();

        await s.Vm.MarkCurrentChallengeCompleteCommand.ExecuteAsync(null);

        Assert.Equal(0, asked);
        Assert.Equal(version, s.Loader.GetMutationVersion());
        Assert.False(string.IsNullOrEmpty(s.Vm.BulkOpStatus));
        Assert.Equal(0, s.Vm.Journal.Count);
    }

    [Fact]
    public async Task AbyssGate_WhoseElementMoved_IsNotToggledButOneStillInPlaceIs()
    {
        using var s = await OpenAsync();
        if (s is null) return;
        var gates = await AbyssGatesViewModel.CreateAsync(
            s.Loader, game.Localization!, new ChangeJournal(), s.Save.Path, s.Vm.Summary!.Blocks);
        var rows = gates.Rows.Where(r => r.CanUnlock && r.Path[0].ElementIndex > 0).ToList();
        if (rows.Count < 2) return;
        var row = rows.MaxBy(r => (r.BlockIndex, r.Path[0].ElementIndex))!;
        var inPlace = rows.Where(r => r.BlockIndex == row.BlockIndex).MinBy(r => r.Path[0].ElementIndex)!;
        if (inPlace == row) return;
        s.Loader.ListRemoveElement(
            row.BlockIndex, [], (int)row.Path[0].FieldIndex, (int)inPlace.Path[0].ElementIndex + 1);
        var neighbour = LiveEdit.Dump(LiveEdit.Walk(s.Loader, s.Save.Path, row.BlockIndex, row.Path));

        row.UnlockCommand.Execute(null);

        Assert.NotNull(row.LastError);
        Assert.False(gates.IsDirty);
        Assert.Equal(neighbour, LiveEdit.Dump(LiveEdit.Walk(s.Loader, s.Save.Path, row.BlockIndex, row.Path)));

        inPlace.UnlockCommand.Execute(null);

        Assert.Null(inPlace.LastError);
        Assert.Equal(AbyssGatesViewModel.ActivatedCrossed, (uint)LiveEdit.Scalar(
            LiveEdit.Walk(s.Loader, s.Save.Path, inPlace.BlockIndex, inPlace.Path), "_initStateNameHash"));
    }

    [Fact]
    public async Task Mercenary_WhoseElementMoved_IsNotRenamed()
    {
        using var s = await OpenAsync();
        if (s is null) return;
        var rename = RenameMercenaryViewModel.TryCreate(
            s.Loader, game.Localization!, new ChangeJournal(), s.Save.Path, s.Vm.Summary!.Blocks);
        if (rename is null || rename.Mercenaries.Count < 3) return;
        var row = rename.Mercenaries[1];
        var block = s.Vm.Summary!.Blocks.First(b => b.ClassName == SaveSchemaNames.MercenaryClanSaveData);
        var list = LiveEdit.Field(s.Loader.LoadBlockDetails(s.Save.Path, block.Index), SaveSchemaNames.MercenaryDataList);
        s.Loader.ListRemoveElement(block.Index, [], list.FieldIndex, 0);
        var before = LiveEdit.Dump(s.Loader.LoadBlockDetails(s.Save.Path, block.Index));
        row.NewName = "Moved";

        await rename.ApplyRenameAsync(row);

        Assert.NotNull(row.LastError);
        Assert.False(rename.IsDirty);
        Assert.Equal(before, LiveEdit.Dump(s.Loader.LoadBlockDetails(s.Save.Path, block.Index)));
    }

    [Fact]
    public async Task FactionNodes_AfterAnEditElsewhere_AreRescannedInsteadOfWritten()
    {
        using var s = await OpenAsync();
        if (s is null) return;
        var window = await FactionNodeEditorViewModel.CreateAsync(s.Vm);
        window.ConfirmRequested = (_, _) => Task.FromResult(true);
        window.SelectedTargetState = window.TargetStates.First(t => t.Value == 3);
        var row = window.Rows.FirstOrDefault(r => r.Target.CurrentState != 3);
        if (row is null) return;
        row.IsChecked = true;
        LiveEdit.TouchElsewhere(s.Loader, s.Save.Path);

        await window.SetSelectedCommand.ExecuteAsync(null);

        Assert.Equal(0, s.Vm.Journal.Count);
        var node = LiveEdit.Walk(s.Loader, s.Save.Path, row.Target.BlockIndex, row.Target.Path);
        Assert.Equal(row.Target.CurrentState, LiveEdit.Scalar(node, "_factionState"));
        Assert.DoesNotContain(row, window.Rows);
    }
}
