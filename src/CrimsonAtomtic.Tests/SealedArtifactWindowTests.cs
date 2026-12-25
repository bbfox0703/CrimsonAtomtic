using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// The Sealed Abyss challenge window on a copy of a test save: which rows its
/// buttons act on while a filter hides some, and its two questions.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class SealedArtifactWindowTests(GameDataFixture game)
{
    private const string StrictPrefix = "Challenge_SealedArtifact_";

    private sealed class Harness(ScratchSave save, NativeSaveLoader loader, MainWindowViewModel vm,
        SealedArtifactChallengeViewModel window) : IDisposable
    {
        public ScratchSave Save { get; } = save;

        public NativeSaveLoader Loader { get; } = loader;

        public MainWindowViewModel Vm { get; } = vm;

        public SealedArtifactChallengeViewModel Window { get; } = window;

        public void Dispose()
        {
            Loader.Dispose();
            Save.Dispose();
        }
    }

    /// <summary>The window over the newest save that lists at least three challenges; null skips.</summary>
    private async Task<Harness?> OpenAsync()
    {
        if (game.Localization is not { } localization || TestSaves.Newest() is null) return null;
        foreach (var live in TestSaves.All())
        {
            var save = new ScratchSave(live);
            var loader = new NativeSaveLoader();
            var vm = await LiveEdit.OpenMainAsync(loader, localization, save);
            var window = await SealedArtifactChallengeViewModel.CreateAsync(vm);
            if (window.Rows.Count >= 3)
            {
                return new Harness(save, loader, vm, window);
            }
            loader.Dispose();
            save.Dispose();
        }
        Assert.Fail("no test save lists three open challenges");
        return null;
    }

    /// <summary>A ticked row the filter hides is not part of what the question describes.</summary>
    [Fact]
    public async Task CompleteSelected_LeavesTickedRowsTheFilterHides()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var all = h.Window.Rows.ToList();
        Assert.All(all, r => Assert.True(r.IsChecked));
        var target = all[1];
        h.Window.SearchText = target.KeyText;
        Assert.Same(target, Assert.Single(h.Window.Rows));
        h.Window.ConfirmRequested = (_, _) => Task.FromResult(true);

        await h.Window.CompleteSelectedCommand.ExecuteAsync(null);

        Assert.True(h.Vm.IsDirty, h.Window.StatusMessage);
        Assert.Equal(all.Where(r => r != target).Select(r => r.CatalogKey).Order(),
            h.Vm.ScanSealedArtifactCandidates().Candidates.Select(c => c.CatalogKey).Order());
        var (fresh, _) = LiveEdit.WriteAndReload(h.Loader, h.Save);
        using (fresh)
        {
            foreach (var inBlock in all.GroupBy(r => (r.Context.MissionTopBlockIdx, r.Context.MissionListFieldIdx)))
            {
                var missions = fresh.LoadBlockDetails(h.Save.Path, inBlock.Key.MissionTopBlockIdx)
                    .Fields[inBlock.Key.MissionListFieldIdx].Elements!;
                Assert.All(inBlock, r => Assert.Equal(
                    r == target, LiveEdit.Scalar(missions[r.Context.FarElementIdx], SaveSchemaNames.State) == 5));
            }
        }
    }

    [Fact]
    public async Task TickButtons_WhileAFilterHidesRows()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var all = h.Window.Rows.ToList();
        var shown = all[0];
        h.Window.SearchText = shown.KeyText;
        Assert.Single(h.Window.Rows);

        // Unselect all reaches the hidden rows; the other two only the shown one.
        h.Window.UnselectAllCommand.Execute(null);
        Assert.DoesNotContain(all, r => r.IsChecked);

        h.Window.SelectAllCommand.Execute(null);
        Assert.Equal([shown], all.Where(r => r.IsChecked));

        all[1].IsChecked = true;
        h.Window.InvertSelectionCommand.Execute(null);
        Assert.Equal([all[1]], all.Where(r => r.IsChecked));
    }

    [Fact]
    public async Task CompleteSelected_Cancelled_WritesNothing()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var version = h.Loader.GetEditVersion();
        var asked = 0;
        h.Window.ConfirmRequested = (_, _) => { asked++; return Task.FromResult(false); };

        await h.Window.CompleteSelectedCommand.ExecuteAsync(null);

        Assert.Equal(1, asked);
        Assert.Equal(version, h.Loader.GetEditVersion());
        Assert.False(h.Vm.IsDirty);
        Assert.Equal(0, h.Vm.Journal.Count);
    }

    [Fact]
    public async Task BroadScan_Declined_UnticksItselfAndKeepsTheList()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var before = h.Window.Rows.ToList();
        var asked = 0;
        h.Window.ConfirmRequested = (_, _) => { asked++; return Task.FromResult(false); };

        h.Window.IncludeNonSealedArtifact = true;

        Assert.Equal(1, asked);
        Assert.False(h.Window.IncludeNonSealedArtifact);
        Assert.False(h.Window.IsBusy);
        Assert.Equal(before, h.Window.Rows);
    }

    /// <summary>The write is only verified on the linear challenges, so the default list holds no other mission.</summary>
    [Fact]
    public async Task StrictScan_LeavesOutTheOtherMissionsAnArtifactPointsAt()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var strict = h.Vm.ScanSealedArtifactCandidates();
        Assert.All(strict.Candidates, c => Assert.StartsWith(StrictPrefix, c.InternalName, StringComparison.Ordinal));

        var broad = h.Vm.ScanSealedArtifactCandidates(includeNonSealedArtifact: true);

        Assert.Superset(strict.Candidates.Select(c => c.CatalogKey).ToHashSet(),
            broad.Candidates.Select(c => c.CatalogKey).ToHashSet());
        // Counted by artifact: a save need not have such a mission open.
        Assert.True(broad.SkippedNoMission < strict.SkippedNoMission,
            $"strict passes over {strict.SkippedNoMission} artifact(s), broad over {broad.SkippedNoMission}");
    }
}
