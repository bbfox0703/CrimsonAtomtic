using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;
using Challenge = CrimsonAtomtic.Ui.ViewModels.MainWindowViewModel.CurrentChallengeContext;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Completing Sealed Abyss Artifact challenges on a copy of a live save: the
/// bulk sweep, which runs as one deferred batch, and the single-challenge
/// button. Each challenge's progress tracker is flipped and a copy of it
/// becomes the follow-up mission, so a half-written challenge would leave a
/// second tracker.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class SealedAbyssSweepTests(GameDataFixture game)
{
    private sealed class Harness(ScratchSave save, NativeSaveLoader native, FaultInjectingLoader loader,
        MainWindowViewModel vm, IReadOnlyList<Challenge> challenges) : IDisposable
    {
        public ScratchSave Save { get; } = save;

        public FaultInjectingLoader Loader { get; } = loader;

        public MainWindowViewModel Vm { get; } = vm;

        public IReadOnlyList<Challenge> Challenges { get; } = challenges;

        /// <summary>The quest block's missions; every challenge of the harness lives in it.</summary>
        public IReadOnlyList<BlockDetails> Missions(ISaveLoader? loader = null)
        {
            var c = Challenges[0];
            return (loader ?? Loader).LoadBlockDetails(Save.Path, c.MissionTopBlockIdx)
                .Fields[c.MissionListFieldIdx].Elements!;
        }

        public uint[] Tags(ISaveLoader loader, int element)
        {
            var c = Challenges[0];
            return loader.DynamicArrayGetU32Elements(c.MissionTopBlockIdx,
                [new PathStep((uint)c.MissionListFieldIdx, (uint)element)], c.FarUsedTagListFieldIdx);
        }

        public void Dispose()
        {
            native.Dispose();
            Save.Dispose();
        }
    }

    /// <summary>
    /// The newest save with at least <paramref name="count"/> challenges the
    /// sweep would complete, all in one quest block; null skips.
    /// </summary>
    private async Task<Harness?> OpenAsync(int count)
    {
        if (game.Localization is not { } localization)
        {
            return null;
        }
        foreach (var live in LiveSaves.All())
        {
            var save = new ScratchSave(live);
            var native = new NativeSaveLoader();
            var loader = new FaultInjectingLoader(native);
            var vm = await LiveEdit.OpenMainAsync(loader, localization, save);
            var challenges = vm.ScanSealedArtifactCandidates().Candidates
                .GroupBy(c => c.MissionTopBlockIdx)
                .FirstOrDefault(g => g.Count() >= count);
            if (challenges is not null)
            {
                return new Harness(save, native, loader, vm, challenges.Take(count).ToList());
            }
            native.Dispose();
            save.Dispose();
        }
        return null;
    }

    private static long? CompletedTime(BlockDetails mission) =>
        LiveEdit.Field(mission, SaveSchemaNames.CompletedTime) is { Present: true } f ? LiveEdit.Scalar(f) : null;

    /// <summary>
    /// <paramref name="done"/> challenges are complete in the written save and
    /// nothing else in the mission list differs from <paramref name="before"/>.
    /// </summary>
    private static void AssertCompleted(Harness h, IReadOnlyList<BlockDetails> before,
        Dictionary<int, uint[]> tagsBefore, IReadOnlyList<Challenge> done)
    {
        var (fresh, _) = LiveEdit.WriteAndReload(h.Loader, h.Save);
        using var __ = fresh;
        var after = h.Missions(fresh);
        Assert.Equal(before.Count + done.Count(c => !c.FollowUpAlreadyExists), after.Count);

        var latest = before.Max(m => CompletedTime(m) ?? 0);
        var appended = before.Count;
        foreach (var c in done)
        {
            var far = after[c.FarElementIdx];
            Assert.Equal(5, LiveEdit.Scalar(far, SaveSchemaNames.State));
            var completed = CompletedTime(far);
            Assert.NotNull(completed);
            // Each completion sorts after every earlier one.
            Assert.True(completed > latest, $"{c.InternalName}: completed at {completed}, not after {latest}");
            latest = completed.Value;

            var tags = h.Tags(fresh, c.FarElementIdx);
            Assert.Subset(tags.ToHashSet(), tagsBefore[c.FarElementIdx].ToHashSet());
            Assert.Equal(tags.Length, tags.Distinct().Count());
            Assert.True(tags.Length > tagsBefore[c.FarElementIdx].Length);

            if (c.FollowUpAlreadyExists)
            {
                continue;
            }
            // The follow-up is the tracker as it was, under its own key and time.
            var followUp = after[appended];
            Assert.Equal(c.FollowUpKey, LiveEdit.Scalar(followUp, SaveSchemaNames.Key));
            Assert.Equal(completed, LiveEdit.Scalar(followUp, "_branchedTime"));
            Assert.Subset(new HashSet<string> { SaveSchemaNames.Key, "_branchedTime" },
                LiveEdit.ChangedFields(before[c.FarElementIdx], followUp).ToHashSet());
            Assert.Equal(tagsBefore[c.FarElementIdx], h.Tags(fresh, appended));
            appended++;
        }

        var touched = done.Select(c => c.FarElementIdx).ToHashSet();
        for (var i = 0; i < before.Count; i++)
        {
            if (!touched.Contains(i))
            {
                Assert.Equal(LiveEdit.Dump(before[i]), LiveEdit.Dump(after[i]));
            }
        }
    }

    private static Dictionary<int, uint[]> TagsBefore(Harness h) =>
        h.Challenges.ToDictionary(c => c.FarElementIdx, c => h.Tags(h.Loader, c.FarElementIdx));

    [Fact]
    public async Task Sweep_CompletesEveryChallengeInOneBatch()
    {
        using var h = await OpenAsync(3);
        if (h is null) return;
        var before = h.Missions();
        var tags = TagsBefore(h);

        var (applied, error, _) = await h.Vm.ApplySealedArtifactChallengesAsync(h.Challenges);

        Assert.Null(error);
        Assert.Equal(h.Challenges.Count, applied);
        Assert.Equal(1, h.Loader.Count(nameof(ISaveLoader.RunDeferred)));
        Assert.True(h.Vm.IsDirty);
        Assert.Equal(1, h.Vm.Journal.Count);
        AssertCompleted(h, before, tags, h.Challenges);

        // The scan skips completed challenges, so none is applied twice.
        var left = h.Vm.ScanSealedArtifactCandidates().Candidates.Select(c => c.CatalogKey).ToHashSet();
        Assert.DoesNotContain(h.Challenges, c => left.Contains(c.CatalogKey));
    }

    /// <summary>
    /// The challenges before a failing one stay, whole; of the failing one
    /// nothing does, whichever of its writes failed.
    /// </summary>
    [Theory]
    [InlineData(nameof(ISaveLoader.DynamicArraySetU32Elements), 2, 1)]
    [InlineData(nameof(ISaveLoader.SetScalarFieldsBatch), 1, 0)]
    [InlineData(FaultInjectingLoader.Commit, 1, 0)]
    public async Task Sweep_ThatFails_KeepsTheWholeChallengesBeforeTheFailure(string failingOp, int ordinal, int kept)
    {
        using var h = await OpenAsync(2);
        if (h is null || h.Challenges.Any(c => c.FollowUpAlreadyExists)) return;
        var before = h.Missions();
        var tags = TagsBefore(h);
        h.Loader.Fail = c => c.Op == failingOp && c.Ordinal == ordinal;

        var (applied, error, errorKey) = await h.Vm.ApplySealedArtifactChallengesAsync(h.Challenges);

        Assert.NotNull(error);
        Assert.Equal(1, h.Loader.Injected);
        Assert.Equal(kept, applied);
        Assert.Equal(failingOp == FaultInjectingLoader.Commit ? 0u : h.Challenges[kept].CatalogKey, errorKey);
        Assert.Equal(kept > 0, h.Vm.IsDirty);
        Assert.Equal(kept > 0 ? 1 : 0, h.Vm.Journal.Count);
        AssertCompleted(h, before, tags, h.Challenges.Take(kept).ToList());
    }

    /// <summary>
    /// The challenge window holds element indices and list counts from its
    /// scan. After another window's edit it rebuilds the list instead of
    /// completing from the old one.
    /// </summary>
    [Fact]
    public async Task ChallengeWindow_RescansInsteadOfApplyingAStaleList()
    {
        using var h = await OpenAsync(1);
        if (h is null) return;
        var window = await SealedArtifactChallengeViewModel.CreateAsync(h.Vm);
        window.ConfirmRequested = (_, _) => Task.FromResult(true);
        var first = h.Vm.ScanSealedArtifactCandidates().Candidates[0];
        await h.Vm.ApplySealedArtifactChallengesAsync([first]);
        var count = h.Missions().Count;
        var rows = window.Rows.Count;

        await window.CompleteSelectedCommand.ExecuteAsync(null);

        Assert.Equal(count, h.Missions().Count);
        Assert.Equal(rows - 1, window.Rows.Count);
        Assert.DoesNotContain(window.Rows, r => r.CatalogKey == first.CatalogKey);
    }

    // ── The single-challenge button ─────────────────────────────────

    private static async Task ShowChallengeAsync(Harness h, Challenge c)
    {
        h.Vm.SelectedBlock = h.Vm.VisibleBlocks.Single(b => b.Index == c.MissionTopBlockIdx);
        // The block is read in the background.
        for (var i = 0; i < 200 && h.Vm.CurrentBlock is null; i++)
        {
            await Task.Delay(50);
        }
        Assert.NotNull(h.Vm.CurrentBlock);
        h.Vm.DrillIntoFieldCommand.Execute(h.Vm.CurrentBlock.Fields[c.MissionListFieldIdx]);
        h.Vm.DrillIntoElementCommand.Execute(h.Missions()[c.CatalogElementIdx]);
        Assert.True(h.Vm.IsCurrentChallengeMarkable);
    }

    [Fact]
    public async Task MarkOne_CompletesTheChallengeOnScreen()
    {
        using var h = await OpenAsync(1);
        if (h is null) return;
        var before = h.Missions();
        var tags = TagsBefore(h);
        h.Vm.ConfirmRequested = (_, _) => Task.FromResult(true);
        await ShowChallengeAsync(h, h.Challenges[0]);

        await h.Vm.MarkCurrentChallengeCompleteCommand.ExecuteAsync(null);

        Assert.True(h.Vm.IsDirty, h.Vm.BulkOpStatus);
        Assert.Equal(1, h.Vm.Journal.Count);
        Assert.False(h.Vm.IsCurrentChallengeMarkable);
        AssertCompleted(h, before, tags, h.Challenges);
    }

    [Fact]
    public async Task MarkOne_ThatFails_LeavesNothingBehind()
    {
        using var h = await OpenAsync(1);
        if (h is null) return;
        var before = h.Missions();
        var tags = TagsBefore(h);
        h.Vm.ConfirmRequested = (_, _) => Task.FromResult(true);
        await ShowChallengeAsync(h, h.Challenges[0]);
        h.Loader.Fail = c => c.Op == nameof(ISaveLoader.SetScalarFieldsBatch);

        await h.Vm.MarkCurrentChallengeCompleteCommand.ExecuteAsync(null);

        Assert.Equal(1, h.Loader.Injected);
        Assert.False(h.Vm.IsDirty);
        Assert.Equal(0, h.Vm.Journal.Count);
        Assert.True(h.Vm.IsCurrentChallengeMarkable);
        AssertCompleted(h, before, tags, []);
    }
}
