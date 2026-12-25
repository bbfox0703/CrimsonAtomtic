using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Reset Divorced NPCs when the answer is no, the save changed meanwhile or
/// the write fails, on the game's own divorced save with a second divorce
/// written next to the first.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class DivorceResetGuardTests(GameDataFixture game)
{
    private sealed class Harness(ScratchSave save, NativeSaveLoader native, FaultInjectingLoader loader,
        MainWindowViewModel vm, DivorceResetViewModel window) : IDisposable
    {
        public ScratchSave Save { get; } = save;

        public FaultInjectingLoader Loader { get; } = loader;

        public MainWindowViewModel Vm { get; } = vm;

        public DivorceResetViewModel Window { get; } = window;

        public ulong Version { get; } = native.GetEditVersion();

        public string Npc() => LiveEdit.Dump(Loader.LoadBlockDetails(Save.Path, Window.Rows[0].Entry.BlockIndex));

        public void Dispose()
        {
            native.Dispose();
            Save.Dispose();
        }
    }

    /// <summary>The window with two divorces, each ticked.</summary>
    private async Task<Harness?> OpenAsync()
    {
        if (game.Localization is not { } localization
            || TestSaves.Fixture("2.06.01/marriage/6-divorced") is not { } live) return null;
        var save = new ScratchSave(live);
        var native = new NativeSaveLoader();
        var loader = new FaultInjectingLoader(native);
        var vm = await LiveEdit.OpenMainAsync(loader, localization, save);
        var first = Assert.Single(vm.ScanDivorced().Resettable);
        var heroes = native.LoadBlockDetails(save.Path, first.BlockIndex).Fields[first.ListFieldIndex].Elements!;
        var other = Enumerable.Range(0, heroes.Count).First(i => i != first.ElementIndex);
        native.SetScalarFieldsPresentBatch([new ScalarPresentBatchOp(first.BlockIndex,
            [new PathStep((uint)first.ListFieldIndex, (uint)other)],
            LiveEdit.Field(heroes[other], SaveSchemaNames.MaritalState).FieldIndex, MakePresent: true,
            [MaritalStateService.Divorced])]);

        var window = await DivorceResetViewModel.CreateAsync(vm);
        Assert.Equal(2, window.Rows.Count);
        foreach (var r in window.Rows)
        {
            r.IsChecked = true;
        }
        return new Harness(save, native, loader, vm, window);
    }

    /// <summary>A row addresses its entry by index, which another edit may have moved.</summary>
    [Fact]
    public async Task Reset_AfterAnEditElsewhere_RebuildsTheListInsteadOfWriting()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var before = h.Npc();
        var rows = h.Window.Rows.ToList();
        h.Window.ConfirmRequested = (_, _) =>
        {
            LiveEdit.TouchElsewhere(h.Loader, h.Save.Path);
            return Task.FromResult(true);
        };

        await h.Window.ResetSelectedCommand.ExecuteAsync(null);

        Assert.Equal(0, h.Loader.Count(nameof(ISaveLoader.SetScalarFieldsPresentBatch)));
        Assert.Equal(before, h.Npc());
        Assert.Equal(rows.Select(r => r.Entry), h.Window.Rows.Select(r => r.Entry));
        Assert.DoesNotContain(h.Window.Rows, r => rows.Contains(r) || r.IsChecked);
        Assert.False(h.Vm.IsDirty);
        Assert.Equal(0, h.Vm.Journal.Count);
        Assert.Contains("The save changed", h.Window.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reset_ThatFails_LeavesBothDivorcesAndSaysNothingChanged()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var before = h.Npc();
        h.Window.ConfirmRequested = (_, _) => Task.FromResult(true);
        h.Loader.Fail = c => c.Op == nameof(ISaveLoader.SetScalarFieldsPresentBatch);

        await h.Window.ResetSelectedCommand.ExecuteAsync(null);

        // One batch for both, so a failure cannot leave one of them reset.
        Assert.Equal(1, h.Loader.Count(nameof(ISaveLoader.SetScalarFieldsPresentBatch)));
        Assert.Equal(h.Version, h.Loader.GetEditVersion());
        Assert.Equal(before, h.Npc());
        Assert.Equal(2, h.Window.Rows.Count);
        Assert.False(h.Vm.IsDirty);
        Assert.Equal(0, h.Vm.Journal.Count);
        Assert.Contains("Nothing was changed", h.Window.StatusMessage, StringComparison.Ordinal);
        Assert.Contains(h.Loader.ErrorCodeName, h.Window.StatusMessage, StringComparison.Ordinal);
        Assert.False(h.Window.IsBusy);
    }

    [Fact]
    public async Task Reset_Cancelled_WritesNothing()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var asked = 0;
        h.Window.ConfirmRequested = (_, _) => { asked++; return Task.FromResult(false); };

        await h.Window.ResetSelectedCommand.ExecuteAsync(null);

        Assert.Equal(1, asked);
        Assert.Equal(h.Version, h.Loader.GetEditVersion());
        Assert.False(h.Vm.IsDirty);
        Assert.All(h.Window.Rows, r => Assert.True(r.IsChecked));
    }
}

/// <summary>
/// Raise Animal Friendliness when the save changes under the question or the
/// write fails, on a copy of the main 2.07.03 test save.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class FriendlinessGuardTests(GameDataFixture game)
{
    private sealed class Harness(ScratchSave save, NativeSaveLoader native, FaultInjectingLoader loader,
        MainWindowViewModel vm, IReadOnlyList<FriendlinessEntry> below) : IDisposable
    {
        public FaultInjectingLoader Loader { get; } = loader;

        public MainWindowViewModel Vm { get; } = vm;

        /// <summary>The animals below the target when the save was opened.</summary>
        public IReadOnlyList<FriendlinessEntry> Below { get; } = below;

        public DecodedFieldRow Exp(FriendlinessEntry e) =>
            LiveEdit.Walk(Loader, save.Path, e.BlockIndex, e.Path).Fields[e.ExpFieldIndex];

        public List<long> Values() => Below.Select(e => LiveEdit.Scalar(Exp(e))).ToList();

        public void Dispose()
        {
            native.Dispose();
            save.Dispose();
        }
    }

    private async Task<Harness?> OpenAsync()
    {
        if (game.Localization is not { } localization
            || TestSaves.Fixture("crimsonatomtic/2.07.03/1-main") is not { } live) return null;
        var save = new ScratchSave(live);
        var native = new NativeSaveLoader();
        var loader = new FaultInjectingLoader(native);
        var vm = await LiveEdit.OpenMainAsync(loader, localization, save);
        var below = new FriendlinessService(loader, save.Path, vm.Summary!.Blocks, localization.LookupCharacterInternalName)
            .Scan(FriendlinessGroup.Animals).Below;
        Assert.True(below.Count > 2, $"only {below.Count} animals to raise");
        return new Harness(save, native, loader, vm, below);
    }

    /// <summary>The other windows stay usable while it asks, so what counts is the save after the answer.</summary>
    [Fact]
    public async Task Raise_WritesWhatIsBelowTheTargetAfterTheAnswer()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var raisedMeanwhile = h.Below[1];
        h.Vm.ConfirmRequested = (_, _) =>
        {
            h.Loader.SetScalarField(raisedMeanwhile.BlockIndex, raisedMeanwhile.Path, raisedMeanwhile.ExpFieldIndex,
                LiveEdit.EncodeLike(h.Exp(raisedMeanwhile), 100));
            return Task.FromResult(true);
        };

        await h.Vm.RaiseAnimalFriendlinessCommand.ExecuteAsync(null);

        Assert.True(h.Vm.IsDirty, h.Vm.BulkOpStatus);
        Assert.Equal(h.Below.Select((_, i) => i == 1 ? 100L : 95L), h.Values());
    }

    [Fact]
    public async Task Raise_ThatFails_ChangesNoValueAndSaysWhy()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var before = h.Values();
        var version = h.Loader.GetEditVersion();
        h.Vm.ConfirmRequested = (_, _) => Task.FromResult(true);
        h.Loader.Fail = c => c.Op == nameof(ISaveLoader.SetScalarFieldsBatch);

        await h.Vm.RaiseAnimalFriendlinessCommand.ExecuteAsync(null);

        // One batch for every animal, so a failure cannot leave some raised.
        Assert.Equal(1, h.Loader.Injected);
        Assert.Equal(version, h.Loader.GetEditVersion());
        Assert.Equal(before, h.Values());
        Assert.False(h.Vm.IsDirty);
        Assert.Equal(0, h.Vm.Journal.Count);
        Assert.Contains(h.Loader.ErrorCodeName, h.Vm.BulkOpStatus, StringComparison.Ordinal);
    }
}
