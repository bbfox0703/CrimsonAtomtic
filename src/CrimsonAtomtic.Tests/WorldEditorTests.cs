using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// The faction-node editor's scan and write on a copy of a test save.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class FactionNodeFlowTests(GameDataFixture game)
{
    private static List<BlockDetails> Nodes(NativeSaveLoader loader, string path, IReadOnlyList<BlockSummary> blocks) =>
        blocks.Where(b => b.ClassName == SaveSchemaNames.FactionSaveData)
            .SelectMany(b => LiveEdit.FieldOrNull(loader.LoadBlockDetails(path, b.Index), "_factionNodeElementSaveDataList")
                ?.Elements ?? [])
            .ToList();

    /// <summary>
    /// <c>_isCapital</c> is a bool in the save; the scan reads it as one, and
    /// the capital's row carries the star.
    /// </summary>
    [Fact]
    public async Task Scan_FindsTheCapitalsAndTheWindowStarsThem()
    {
        if (game.Localization is not { } localization || TestSaves.Newest() is not { } live) return;
        using var save = new ScratchSave(live);
        using var native = new NativeSaveLoader();
        var vm = await LiveEdit.OpenMainAsync(native, localization, save);
        var raw = Nodes(native, save.Path, vm.Summary!.Blocks)
            .Where(n => LiveEdit.Field(n, "_factionState").Present)
            .Count(n => LiveEdit.FieldOrNull(n, "_isCapital") is { Present: true } f && LiveEdit.Scalar(f) == 1);
        Assert.True(raw > 0, "the save has no capital node to check");

        var targets = vm.ScanFactionNodes();

        Assert.Equal(raw, targets.Count(t => t.IsCapital));
        Assert.Contains(targets, t => !t.IsCapital);
        var window = await FactionNodeEditorViewModel.CreateAsync(vm);
        Assert.Equal(raw, window.Rows.Count(r => r.CapitalText == "★"));
    }

    [Fact]
    public async Task FactionWindows_ShowEachFactionsAndNodesSource()
    {
        if (game.Localization is not { } localization || TestSaves.Newest() is not { } live) return;
        using var save = new ScratchSave(live);
        using var native = new NativeSaveLoader();
        var vm = await LiveEdit.OpenMainAsync(native, localization, save);

        var relations = await FactionRelationEditorViewModel.CreateAsync(vm);
        Assert.NotEmpty(relations.Rows);
        Assert.All(relations.Rows, r =>
            Assert.Equal(localization.FactionSource(r.Entry.FactionKey).Label, r.SourceLabel));
        relations.SearchText = "Base game";
        Assert.NotEmpty(relations.Rows);

        var nodes = await FactionNodeEditorViewModel.CreateAsync(vm);
        Assert.NotEmpty(nodes.Rows);
        Assert.All(nodes.Rows, r =>
        {
            Assert.Equal(localization.FactionNodeSource(r.Target.OwnerKey).Label, r.SourceLabel);
            Assert.Equal(r.Target.ConquerorKey == 0
                ? string.Empty
                : localization.FactionSource(r.Target.ConquerorKey).Label, r.ConquerorSourceLabel);
        });
    }

    [Fact]
    public async Task SetSelected_WritesTheStateOfTheTickedNodesAndNoOther()
    {
        if (game.Localization is not { } localization || TestSaves.Newest() is not { } live) return;
        using var save = new ScratchSave(live);
        using var native = new NativeSaveLoader();
        var vm = await LiveEdit.OpenMainAsync(native, localization, save);
        var before = Nodes(native, save.Path, vm.Summary!.Blocks);
        var window = await FactionNodeEditorViewModel.CreateAsync(vm);
        window.ConfirmRequested = (_, _) => Task.FromResult(true);
        window.SelectedTargetState = window.TargetStates.First(s => s.Value == 3);
        var picked = window.Rows.Where(r => r.Target.CurrentState != 3).Take(2).ToList();
        Assert.Equal(2, picked.Count);
        picked.ForEach(r => r.IsChecked = true);

        await window.SetSelectedCommand.ExecuteAsync(null);

        Assert.True(vm.IsDirty, window.StatusMessage);
        Assert.Equal(1, vm.Journal.Count);
        var (fresh, summary) = LiveEdit.WriteAndReload(native, save);
        using (fresh)
        {
            foreach (var r in picked)
            {
                var node = LiveEdit.Walk(fresh, save.Path, r.Target.BlockIndex, r.Target.Path);
                Assert.Equal(3, LiveEdit.Scalar(node, "_factionState"));
            }
            var after = Nodes(fresh, save.Path, summary.Blocks);
            var changed = before.Zip(after).Count(p => LiveEdit.Dump(p.First) != LiveEdit.Dump(p.Second));
            Assert.Equal(picked.Count, changed);
        }
    }
}

/// <summary>The abyss-gate buttons and the state they write.</summary>
[Collection(LiveEditGroup.Name)]
public sealed class AbyssGateToggleTests(GameDataFixture game)
{
    /// <summary>
    /// A button re-reads its CanExecute when the command says so, and the
    /// window binds nothing else. After a toggle each command has to say so.
    /// </summary>
    [Fact]
    public async Task Toggle_SwapsWhichButtonIsEnabled()
    {
        if (game.Localization is not { } localization || TestSaves.Newest() is not { } live) return;
        using var save = new ScratchSave(live);
        using var native = new NativeSaveLoader();
        var summary = native.Load(save.Path);
        var journal = new ChangeJournal();
        var vm = await AbyssGatesViewModel.CreateAsync(native, localization, journal, save.Path, summary.Blocks);
        var row = vm.Rows.FirstOrDefault(r => r.CanUnlock);
        if (row is null) return;
        var announced = new List<string>();
        row.UnlockCommand.CanExecuteChanged += (_, _) => announced.Add($"unlock {row.UnlockCommand.CanExecute(null)}");
        row.LockCommand.CanExecuteChanged += (_, _) => announced.Add($"lock {row.LockCommand.CanExecute(null)}");

        row.UnlockCommand.Execute(null);

        Assert.Null(row.LastError);
        Assert.Equal(["lock True", "unlock False"], announced.Distinct().Order());
        Assert.True(vm.IsDirty);
        Assert.Equal(1, journal.Count);
        Assert.Equal(AbyssGatesViewModel.ActivatedCrossed, StateOnDisk(native, save, row));

        announced.Clear();
        row.LockCommand.Execute(null);

        Assert.Equal(["lock False", "unlock True"], announced.Distinct().Order());
        Assert.Equal(AbyssGatesViewModel.DefaultUntouched, StateOnDisk(native, save, row));
    }

    private static uint StateOnDisk(ISaveLoader loader, ScratchSave save, AbyssGateRow row)
    {
        var (fresh, _) = LiveEdit.WriteAndReload(loader, save);
        using (fresh)
        {
            return (uint)LiveEdit.Scalar(LiveEdit.Walk(fresh, save.Path, row.BlockIndex, row.Path), "_initStateNameHash");
        }
    }
}
