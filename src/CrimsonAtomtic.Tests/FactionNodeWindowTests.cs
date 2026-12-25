using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// The faction-node window's Discover all and its partial and failing writes,
/// on a copy of a test save whose first nodes are put in the states the test
/// needs.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class FactionNodeWindowTests(GameDataFixture game)
{
    private sealed class Harness(ScratchSave save, NativeSaveLoader native, FaultInjectingLoader loader,
        MainWindowViewModel vm) : IDisposable
    {
        public ScratchSave Save { get; } = save;

        public FaultInjectingLoader Loader { get; } = loader;

        public MainWindowViewModel Vm { get; } = vm;

        /// <summary>How often the window asked.</summary>
        public int Asked { get; private set; }

        /// <summary>Every node's state, in save order.</summary>
        public List<long> States(ISaveLoader? loader = null) =>
            Vm.Summary!.Blocks.Where(b => b.ClassName == SaveSchemaNames.FactionSaveData)
                .SelectMany(b => LiveEdit.FieldOrNull((loader ?? Loader).LoadBlockDetails(Save.Path, b.Index),
                    "_factionNodeElementSaveDataList")?.Elements ?? [])
                .Select(n => LiveEdit.Field(n, "_factionState"))
                .Where(f => f.Present)
                .Select(LiveEdit.Scalar)
                .ToList();

        /// <summary>Put the nodes in these states; <paramref name="state"/> gets the node's place and its state.</summary>
        public void Arrange(Func<int, byte, byte> state)
        {
            Loader.Inner.SetScalarFieldsBatch(Vm.ScanFactionNodes()
                .Select((t, i) => new ScalarBatchOp(t.BlockIndex, t.Path, t.StateFieldIndex, [state(i, t.CurrentState)]))
                .ToList());
        }

        public async Task<FactionNodeEditorViewModel> OpenWindowAsync()
        {
            var window = await FactionNodeEditorViewModel.CreateAsync(Vm);
            window.ConfirmRequested = (_, _) => { Asked++; return Task.FromResult(true); };
            return window;
        }

        public void Dispose()
        {
            native.Dispose();
            Save.Dispose();
        }
    }

    private async Task<Harness?> OpenAsync()
    {
        if (game.Localization is not { } localization || TestSaves.Newest() is not { } live) return null;
        var save = new ScratchSave(live);
        var native = new NativeSaveLoader();
        var loader = new FaultInjectingLoader(native);
        return new Harness(save, native, loader, await LiveEdit.OpenMainAsync(loader, localization, save));
    }

    [Fact]
    public async Task DiscoverAll_ActivatesOnlyTheNodesBelowActive()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        h.Arrange((i, state) => i < 5 ? (byte)i : state);
        var before = h.States();
        Assert.Equal([0, 1, 2, 3, 4], before.Take(5));
        var window = await h.OpenWindowAsync();

        await window.DiscoverAllCommand.ExecuteAsync(null);

        Assert.True(h.Vm.IsDirty, window.StatusMessage);
        Assert.Equal(1, h.Asked);
        var (fresh, _) = LiveEdit.WriteAndReload(h.Loader, h.Save);
        using (fresh)
        {
            Assert.Equal(before.Select(s => s < 2 ? 2 : s), h.States(fresh));
        }
    }

    [Fact]
    public async Task DiscoverAll_WithNothingLeftToDiscover_NeitherAsksNorWrites()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        h.Arrange((_, state) => Math.Max(state, (byte)2));
        var version = h.Loader.GetEditVersion();
        var window = await h.OpenWindowAsync();
        Assert.NotEmpty(window.Rows);

        await window.DiscoverAllCommand.ExecuteAsync(null);

        Assert.Equal(0, h.Asked);
        Assert.Equal(version, h.Loader.GetEditVersion());
        Assert.False(h.Vm.IsDirty);
    }

    [Fact]
    public async Task SetSelected_CountsTheNodesAlreadyAtTheTarget()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        h.Arrange((i, state) => i switch { 0 => 3, 1 => 2, _ => state });
        var before = h.States();
        var window = await h.OpenWindowAsync();
        window.SelectedTargetState = window.TargetStates.Single(s => s.Value == 3);
        foreach (var t in h.Vm.ScanFactionNodes().Take(2))
        {
            window.Rows.Single(r => r.Target.BlockIndex == t.BlockIndex && r.Target.Path[0] == t.Path[0]).IsChecked = true;
        }

        await window.SetSelectedCommand.ExecuteAsync(null);

        Assert.Equal(1, h.Loader.Count(nameof(ISaveLoader.SetScalarFieldsBatch)));
        Assert.Equal([3, 3, .. before.Skip(2)], h.States());
        Assert.Contains("set 1 node(s) (1 already at target)", window.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFailedWrite_ChangesNoNodeAndSaysWhy()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        h.Arrange((i, state) => i < 3 ? (byte)0 : state);
        var before = h.States();
        var window = await h.OpenWindowAsync();
        h.Loader.Fail = c => c.Op == nameof(ISaveLoader.SetScalarFieldsBatch);

        await window.DiscoverAllCommand.ExecuteAsync(null);

        Assert.Equal(1, h.Loader.Injected);
        Assert.Contains(h.Loader.ErrorCodeName, window.StatusMessage, StringComparison.Ordinal);
        Assert.Equal(before, h.States());
        Assert.False(h.Vm.IsDirty);
        Assert.Equal(0, h.Vm.Journal.Count);
        Assert.False(window.IsBusy);
    }

    /// <summary>Setting a region node by node would be tedious if every write threw the filters away.</summary>
    [Fact]
    public async Task AfterAWrite_TheRegionAndConquerorFiltersStay()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var window = await h.OpenWindowAsync();
        var row = window.Rows.First(r => r.Target.ConquerorKey != 0);
        window.SelectedRegionFilter = window.RegionFilters.Single(o => o.Text == row.Region);
        window.SelectedConquerorFilter = window.ConquerorFilters.Single(o => o.Value == row.Target.ConquerorKey);
        var shown = window.Rows.Count;
        Assert.InRange(shown, 1, h.States().Count - 1);
        window.SelectedTargetState = window.TargetStates.First(s => s.Value != row.Target.CurrentState);
        row.IsChecked = true;

        await window.SetSelectedCommand.ExecuteAsync(null);

        Assert.True(h.Vm.IsDirty, window.StatusMessage);
        Assert.DoesNotContain(row, window.Rows);
        Assert.Equal(row.Region, window.SelectedRegionFilter?.Text);
        Assert.Equal(row.Target.ConquerorKey, window.SelectedConquerorFilter?.Value);
        Assert.Equal(shown, window.Rows.Count);
        Assert.All(window.Rows, r => Assert.Equal((row.Region, row.Target.ConquerorKey), (r.Region, r.Target.ConquerorKey)));
    }
}
