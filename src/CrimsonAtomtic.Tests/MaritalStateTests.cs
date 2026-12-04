using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Resetting a divorced NPC, on the game's own marriage saves and on marital
/// states a test writes into a copy of another save.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class MaritalStateTests(GameDataFixture game)
{
    private const uint Kliff = 1;
    private const uint Dalia = 4009;
    private const uint Areciel = 1002938;
    private const string AffinityList = "_affinityList";

    [Fact]
    public void IsMarriageable_ReadsTheCharacterRowsFlag_Live()
    {
        if (game.Localization is not { } localization) return;
        Assert.True(localization.IsMarriageable(Dalia));
        Assert.False(localization.IsMarriageable(Kliff));
        Assert.Null(localization.IsMarriageable(uint.MaxValue));
        Assert.All(MaritalStateService.Witches, w => Assert.True(localization.IsMarriageable(w)));
    }

    /// <summary>The seven saves of one marriage (Kliff and Dalia): only the divorced one lists her.</summary>
    [Theory]
    [InlineData("1-before", 0)]
    [InlineData("2-flirt-20", 0)]
    [InlineData("3-affinity-95", 0)]
    [InlineData("4-married", 0)]
    [InlineData("5-travelling", 0)]
    [InlineData("6-divorced", 1)]
    [InlineData("7-reset-courted-again", 0)]
    public void Scan_ListsOnlyTheDivorcedStageOfAMarriage(string stage, int expected)
    {
        if (game.Localization is not { } localization
            || TestSaves.Fixture($"2.06.01/marriage/{stage}") is not { } path) return;
        using var native = new NativeSaveLoader();
        var summary = native.Load(path);
        var scan = new MaritalStateService(native, path, summary.Blocks, localization.IsMarriageable).Scan();
        Assert.Equal(expected, scan.Resettable.Count);
        Assert.Equal(0, scan.Withheld);
    }

    /// <summary>On the game's divorced save the reset entry equals the heroes who never had a relationship.</summary>
    [Fact]
    public void Reset_OfTheGamesDivorcedSave_LeavesTheNoRelationshipShape()
    {
        if (game.Localization is not { } localization
            || TestSaves.Fixture("2.06.01/marriage/6-divorced") is not { } divorced) return;
        using var save = new ScratchSave(divorced);
        using var native = new NativeSaveLoader();
        var summary = native.Load(save.Path);
        var service = new MaritalStateService(native, save.Path, summary.Blocks, localization.IsMarriageable);
        var entry = Assert.Single(service.Scan().Resettable);
        Assert.Equal((Dalia, Kliff, true), (entry.NpcKey, entry.HeroKey, entry.IsParty));

        service.Reset([entry]);

        Assert.Empty(service.Scan().Resettable);
        var (fresh, after) = LiveEdit.WriteAndReload(native, save);
        using (fresh)
        {
            var heroes = fresh.LoadBlockDetails(save.Path, entry.BlockIndex).Fields[entry.ListFieldIndex].Elements!;
            Assert.All(heroes, h => Assert.Equal(
                [SaveSchemaNames.PlayableCharacterKey], h.Fields.Where(f => f.Present).Select(f => f.Name)));
            var resized = summary.Blocks.Zip(after.Blocks).Where(p => p.First.DataSize != p.Second.DataSize).ToList();
            var (before, now) = Assert.Single(resized);
            Assert.Equal(entry.BlockIndex, before.Index);
            Assert.Equal(before.DataSize - 2, now.DataSize);
        }
    }

    /// <summary>The reset entry has the shape of one that never had a relationship, and nothing else moves.</summary>
    [Fact]
    public async Task ResetSelected_ClearsTheTickedEntryAndNothingElse()
    {
        if (game.Localization is not { } localization || SaveWithMaritalLists() is not { } live) return;
        using var save = new ScratchSave(live);
        using var native = new NativeSaveLoader();
        var vm = await LiveEdit.OpenMainAsync(native, localization, save);
        var npc = Npcs(native, save.Path, vm.Summary!.Blocks).First(n => localization.IsMarriageable(n.Key) == true);
        var untouched = LiveEdit.Dump(native.LoadBlockDetails(save.Path, npc.Block));
        SetState(native, save.Path, npc, element: 0, MaritalStateService.Divorced, party: true);
        SetState(native, save.Path, npc, element: 1, MaritalStateService.Divorced, party: false);

        var window = await DivorceResetViewModel.CreateAsync(vm);
        window.ConfirmRequested = (_, _) => Task.FromResult(true);
        var rows = window.Rows.Where(r => r.Entry.BlockIndex == npc.Block).ToList();
        Assert.Equal([0, 1], rows.Select(r => r.Entry.ElementIndex));
        Assert.Equal([true, false], rows.Select(r => r.Entry.IsParty));
        Assert.Equal("Tried in game", rows[0].TriedText);      // Kliff
        Assert.Equal("Not tried in game", rows[1].TriedText);
        await window.ResetSelectedCommand.ExecuteAsync(null);  // nothing ticked
        Assert.False(vm.IsDirty);
        rows[0].IsChecked = true;
        await window.ResetSelectedCommand.ExecuteAsync(null);
        Assert.True(vm.IsDirty, window.StatusMessage);
        Assert.Equal(1, vm.Journal.Count);
        var left = Assert.Single(window.Rows, r => r.Entry.BlockIndex == npc.Block);
        Assert.Equal(1, left.Entry.ElementIndex);
        left.IsChecked = true;
        await window.ResetSelectedCommand.ExecuteAsync(null);

        var (fresh, summary) = LiveEdit.WriteAndReload(native, save);
        using (fresh)
        {
            Assert.Equal(untouched, LiveEdit.Dump(fresh.LoadBlockDetails(save.Path, npc.Block)));
            using var original = new NativeSaveLoader();
            var before = original.Load(live);
            Assert.Equal(before.Blocks.Select(b => (b.ClassName, b.DataSize)), summary.Blocks.Select(b => (b.ClassName, b.DataSize)));
        }
    }

    /// <summary>Single, Dating and Married are not offered, and a divorce is not once it is another state.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Reset_RefusesAnyStateButDivorced(byte state)
    {
        if (SaveWithMaritalLists() is not { } live) return;
        using var save = new ScratchSave(live);
        using var native = new NativeSaveLoader();
        var summary = native.Load(save.Path);
        var service = new MaritalStateService(native, save.Path, summary.Blocks, _ => true);
        var npc = Npcs(native, save.Path, summary.Blocks).First();
        SetState(native, save.Path, npc, element: 0, MaritalStateService.Divorced, party: false);
        var entry = Assert.Single(service.Scan().Resettable, e => e.BlockIndex == npc.Block);

        SetState(native, save.Path, npc, element: 0, state, party: false);

        Assert.DoesNotContain(service.Scan().Resettable, e => e.BlockIndex == npc.Block);
        var version = native.GetEditVersion();
        Assert.Throws<InvalidOperationException>(() => service.Reset([entry]));
        Assert.Equal(version, native.GetEditVersion());
    }

    /// <summary>A witch is refused though marriageable, and so is a character not known to be marriageable.</summary>
    [Fact]
    public void Reset_RefusesAWitchAndACharacterNotKnownMarriageable()
    {
        if (SaveWithMaritalLists() is not { } live) return;
        using var save = new ScratchSave(live);
        using var native = new NativeSaveLoader();
        var summary = native.Load(save.Path);
        var npc = Npcs(native, save.Path, summary.Blocks).First();
        SetState(native, save.Path, npc, element: 0, MaritalStateService.Divorced, party: false);
        var open = new MaritalStateService(native, save.Path, summary.Blocks, _ => true).Scan();
        var entry = Assert.Single(open.Resettable, e => e.BlockIndex == npc.Block);
        Assert.Equal(0, open.Withheld);

        foreach (var flag in (bool?[])[false, null])
        {
            var service = new MaritalStateService(native, save.Path, summary.Blocks, _ => flag);
            Assert.Empty(service.Scan().Resettable);
            Assert.Equal(open.Resettable.Count, service.Scan().Withheld);
            Assert.Throws<InvalidOperationException>(() => service.Reset([entry]));
        }

        var keyField = LiveEdit.Field(native.LoadBlockDetails(save.Path, npc.Block), SaveSchemaNames.CharacterKey);
        native.SetScalarField(npc.Block, [], keyField.FieldIndex, BitConverter.GetBytes(Areciel));
        var witches = new MaritalStateService(native, save.Path, summary.Blocks, _ => true);
        Assert.DoesNotContain(witches.Scan().Resettable, e => e.BlockIndex == npc.Block);
        Assert.Equal(1, witches.Scan().Withheld);
        Assert.Throws<InvalidOperationException>(() => witches.Reset([entry with { NpcKey = Areciel }]));
    }

    /// <summary>
    /// The field editor writes what the dropdown picks with no check across
    /// NPCs: Kliff married to two, affinity set, then one back to Single.
    /// </summary>
    [Fact]
    public async Task FieldEditor_MarriesTwoNpcs_AndSingleMakesTheStateAbsent()
    {
        if (game.Localization is not { } localization || SaveWithMaritalLists() is not { } live) return;
        using var save = new ScratchSave(live);
        using var native = new NativeSaveLoader();
        var vm = await LiveEdit.OpenMainAsync(native, localization, save);
        vm.ConfirmRequested = (title, _) => throw new InvalidOperationException($"unexpected prompt: {title}");
        var npcs = Npcs(native, save.Path, vm.Summary!.Blocks).Take(2).ToList();
        Assert.Equal(2, npcs.Count);

        foreach (var npc in npcs)
        {
            await OpenHeroAsync(vm, npc, SaveSchemaNames.NpcMaritalStateDataList);
            await PickAsync(vm, SaveSchemaNames.MaritalState, "2");
        }
        await OpenHeroAsync(vm, npcs[0], AffinityList);
        await PickAsync(vm, SaveSchemaNames.Exp, "100");
        await OpenHeroAsync(vm, npcs[1], SaveSchemaNames.NpcMaritalStateDataList);
        await PickAsync(vm, SaveSchemaNames.MaritalState, null);

        var (fresh, _) = LiveEdit.WriteAndReload(native, save);
        using (fresh)
        {
            BlockDetails Hero(Npc n) => fresh.LoadBlockDetails(save.Path, n.Block).Fields[n.ListField].Elements![0];
            Assert.Equal((long)MaritalStateService.Married, LiveEdit.Scalar(Hero(npcs[0]), SaveSchemaNames.MaritalState));
            Assert.False(LiveEdit.Field(Hero(npcs[1]), SaveSchemaNames.MaritalState).Present);
            var kliffAffinity = LiveEdit.Field(fresh.LoadBlockDetails(save.Path, npcs[0].Block), AffinityList).Elements![0];
            Assert.Equal(100, LiveEdit.Scalar(kliffAffinity, SaveSchemaNames.Exp));
        }
    }

    /// <summary>Open <paramref name="npc"/>'s block and Kliff's element of <paramref name="list"/>, as the user does.</summary>
    private static async Task OpenHeroAsync(MainWindowViewModel vm, Npc npc, string list)
    {
        vm.SelectedBlock = vm.VisibleBlocks.Single(b => b.Index == npc.Block);
        for (var i = 0; i < 200 && !IsRootOf(vm, npc); i++)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
        Assert.True(IsRootOf(vm, npc));
        var field = LiveEdit.Field(vm.CurrentBlock!, list);
        vm.DrillIntoFieldCommand.Execute(field);
        vm.DrillIntoElementCommand.Execute(field.Elements![0]);
    }

    private static bool IsRootOf(MainWindowViewModel vm, Npc npc) =>
        vm.Breadcrumb.Count == 1 && vm.CurrentBlock is { } b
        && LiveEdit.FieldOrNull(b, SaveSchemaNames.CharacterKey) is { Present: true } key
        && LiveEdit.Scalar(key) == npc.Key;

    /// <summary>Pick <paramref name="raw"/> (null: absent) from the field's dropdown and Apply.</summary>
    private static async Task PickAsync(MainWindowViewModel vm, string field, string? raw)
    {
        var row = vm.VisibleFields.Single(f => f.Name == field);
        Assert.True(row.HasChoices);
        row.SelectedChoice = row.Choices.Single(c => c.RawValue == raw);
        await vm.CommitFieldEditCommand.ExecuteAsync(row);
        Assert.Null(row.EditError);
        Assert.False(row.IsDirtyEdit);
    }

    private readonly record struct Npc(int Block, uint Key, int ListField);

    private static IEnumerable<Npc> Npcs(NativeSaveLoader loader, string path, IReadOnlyList<BlockSummary> blocks)
    {
        foreach (var b in blocks.Where(b => b.ClassName == SaveSchemaNames.FieldNpcSaveData))
        {
            var top = loader.LoadBlockDetails(path, b.Index);
            if (LiveEdit.FieldOrNull(top, SaveSchemaNames.NpcMaritalStateDataList) is { Elements.Count: >= 2 } list
                && list.Elements!.All(e => !LiveEdit.Field(e, SaveSchemaNames.MaritalState).Present)
                && LiveEdit.FieldOrNull(top, SaveSchemaNames.CharacterKey) is { Present: true } key)
            {
                yield return new Npc(b.Index, (uint)LiveEdit.Scalar(key), list.FieldIndex);
            }
        }
    }

    /// <summary>The newest save with marital lists (2.04 on) and no divorce of its own.</summary>
    private static string? SaveWithMaritalLists()
    {
        if (!File.Exists("crimson_rs.dll")) return null;
        foreach (var path in TestSaves.All())
        {
            using var native = new NativeSaveLoader();
            var summary = native.Load(path);
            if (Npcs(native, path, summary.Blocks).Any()
                && new MaritalStateService(native, path, summary.Blocks, _ => true).Scan() is { Resettable.Count: 0, Withheld: 0 })
            {
                return path;
            }
        }
        return null;
    }

    private static void SetState(NativeSaveLoader loader, string savePath, Npc npc, int element, byte state, bool party)
    {
        var path = new PathStep((uint)npc.ListField, (uint)element);
        var hero = loader.LoadBlockDetails(savePath, npc.Block).Fields[npc.ListField].Elements![element];
        ScalarPresentBatchOp Op(string name, byte value) => new(npc.Block, [path],
            LiveEdit.Field(hero, name).FieldIndex, MakePresent: value != 0, value != 0 ? [value] : []);
        loader.SetScalarFieldsPresentBatch(
            [Op(SaveSchemaNames.MaritalState, state), Op(SaveSchemaNames.IsParty, party ? (byte)1 : (byte)0)]);
    }
}
