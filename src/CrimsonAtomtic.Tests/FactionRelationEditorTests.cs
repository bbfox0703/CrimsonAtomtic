using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Tools → Edit Faction Relations as the user drives it: Apply writes what was
/// picked and leaves the rest of the list as the save has it, including a
/// relation whose two sides disagree.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class FactionRelationEditorTests(GameDataFixture game)
{
    private static void Pick(FactionRelationRow row, FactionRelation relation) =>
        row.NewRelation = row.Options.Single(o => o.Value == relation);

    private static (FactionRelation, FactionRelation) Sides(WorldEditSession s, uint faction)
    {
        var e = s.Vm.ScanFactionRelations().Single(e => e.FactionKey == faction);
        return (e.PlayerToFaction, e.FactionToPlayer);
    }

    private static FactionRelationRow Row(FactionRelationEditorViewModel window, uint faction) =>
        window.Rows.Single(r => r.Entry.FactionKey == faction);

    private static FactionRelationRow RowWithoutRelation(FactionRelationEditorViewModel window) =>
        window.Rows.First(r => r.Entry is { PlayerToFaction: FactionRelation.GroupDefault, IsMismatched: false });

    private static async Task<FactionRelationEditorViewModel> OpenWindowAsync(WorldEditSession s, bool answer = true)
    {
        var window = await FactionRelationEditorViewModel.CreateAsync(s.Vm);
        window.ConfirmRequested = (_, _) => Task.FromResult(answer);
        return window;
    }

    /// <summary>
    /// A blood ally of the player that is at war from its own side: the game
    /// expects both to agree, so such a save comes from another tool.
    /// </summary>
    private static uint MakeOneSided(WorldEditSession s)
    {
        var faction = s.Vm.ScanFactionRelations()
            .First(e => e is { PlayerToFaction: FactionRelation.BloodAlly, FactionToPlayer: FactionRelation.BloodAlly }).FactionKey;
        var factions = LiveEdit.Field(s.Block(SaveSchemaNames.FactionSaveData), SaveSchemaNames.FactionElementSaveDataList);
        var (element, index) = factions.Elements!.Select((e, i) => (e, i))
            .First(x => LiveEdit.Scalar(x.e, SaveSchemaNames.OwnerFactionKey) == faction);
        var relations = LiveEdit.Field(element, SaveSchemaNames.FactionRelationDataList);
        var (row, rowIndex) = relations.Elements!.Select((e, i) => (e, i))
            .First(x => LiveEdit.Scalar(x.e, SaveSchemaNames.TargetFactionKey) == FactionRelationService.PlayerFactionFallback);
        s.Loader.SetScalarField(s.BlockIndex(SaveSchemaNames.FactionSaveData),
            [new PathStep((uint)factions.FieldIndex, (uint)index), new PathStep((uint)relations.FieldIndex, (uint)rowIndex)],
            LiveEdit.Field(row, SaveSchemaNames.RelationTypeRaw).FieldIndex, [(byte)FactionRelation.War]);
        Assert.Equal((FactionRelation.BloodAlly, FactionRelation.War), Sides(s, faction));
        return faction;
    }

    [Fact]
    public async Task Apply_LeavesAOneSidedRelationNobodyPicked()
    {
        using var s = await WorldEditSession.OpenAsync(game);
        if (s is null) return;
        var oneSided = MakeOneSided(s);
        var window = await OpenWindowAsync(s);
        var other = RowWithoutRelation(window);
        Pick(other, FactionRelation.War);

        await window.ApplyCommand.ExecuteAsync(null);

        Assert.Equal((FactionRelation.War, FactionRelation.War), Sides(s, other.Entry.FactionKey));
        Assert.Equal((FactionRelation.BloodAlly, FactionRelation.War), Sides(s, oneSided));
        Assert.True(s.Vm.IsDirty);
        Assert.Equal(1, s.Vm.Journal.Count);
    }

    /// <summary>Picking the player's own side again is how the user settles the disagreement.</summary>
    [Fact]
    public async Task Apply_WritesAOneSidedRelationThatWasPickedToBothSides()
    {
        using var s = await WorldEditSession.OpenAsync(game);
        if (s is null) return;
        var oneSided = MakeOneSided(s);
        var window = await OpenWindowAsync(s);
        Pick(Row(window, oneSided), FactionRelation.Neutral);
        Pick(Row(window, oneSided), FactionRelation.BloodAlly);

        await window.ApplyCommand.ExecuteAsync(null);

        Assert.Equal((FactionRelation.BloodAlly, FactionRelation.BloodAlly), Sides(s, oneSided));
    }

    [Fact]
    public async Task Apply_WithNothingPicked_DoesNotAsk()
    {
        using var s = await WorldEditSession.OpenAsync(game);
        if (s is null) return;
        var window = await OpenWindowAsync(s);
        Assert.NotEmpty(window.Rows);
        var asked = false;
        window.ConfirmRequested = (_, _) => Task.FromResult(asked = true);
        var version = s.Loader.GetEditVersion();

        await window.ApplyCommand.ExecuteAsync(null);

        Assert.False(asked);
        Assert.Equal(version, s.Loader.GetEditVersion());
        Assert.False(s.Vm.IsDirty);
    }

    [Fact]
    public async Task Apply_AnsweredWithNo_WritesNothing()
    {
        using var s = await WorldEditSession.OpenAsync(game);
        if (s is null) return;
        var window = await OpenWindowAsync(s, answer: false);
        Pick(RowWithoutRelation(window), FactionRelation.War);
        var version = s.Loader.GetEditVersion();

        await window.ApplyCommand.ExecuteAsync(null);

        Assert.Equal(version, s.Loader.GetEditVersion());
        Assert.False(s.Vm.IsDirty);
        Assert.Equal(0, s.Vm.Journal.Count);
    }

    [Fact]
    public async Task Apply_WithAnotherGroupPicked_ChangesThatFactionsGroupAndNoRelation()
    {
        using var s = await WorldEditSession.OpenAsync(game);
        if (s is null) return;
        var before = s.Vm.ScanFactionRelations();
        var window = await OpenWindowAsync(s);
        var row = RowWithoutRelation(window);
        var group = row.GroupOptions.First(g => g.Key != row.Entry.RelationGroupKey);
        row.NewGroup = group;

        await window.ApplyCommand.ExecuteAsync(null);

        Assert.Equal(
            before.Select(e => e.FactionKey == row.Entry.FactionKey ? e with { RelationGroupKey = group.Key } : e),
            s.Vm.ScanFactionRelations());
        Assert.True(s.Vm.IsDirty);
        Assert.Equal(1, s.Vm.Journal.Count);
    }

    /// <summary>The preview follows the group picked, before anything is written.</summary>
    [Theory]
    [InlineData(16967, FactionRelation.War)]       // Monster_Common
    [InlineData(16964, FactionRelation.BloodAlly)] // FriendlyCombat
    public async Task GroupEffect_ShowsTheStanceOfThePickedGroup(uint group, FactionRelation expected)
    {
        using var s = await WorldEditSession.OpenAsync(game);
        if (s is null) return;
        Assert.Equal(16963u, s.Vm.PlayerRelationGroup()); // Graymane
        var row = (await OpenWindowAsync(s)).Rows.First(r => r.GroupEffectText != FactionRelationOption.LabelOf(expected));

        row.NewGroup = row.GroupOptions.Single(g => g.Key == group);

        Assert.Equal(FactionRelationOption.LabelOf(expected), row.GroupEffectText);
    }

    /// <summary>No save uses ByGroup, so it is offered where a save has it and nowhere else.</summary>
    [Fact]
    public void ByGroup_IsOfferedOnlyToARowThatHasIt()
    {
        Assert.DoesNotContain(FactionRelationOption.For(FactionRelation.War), o => o.Value == FactionRelation.ByGroup);
        Assert.Single(FactionRelationOption.For(FactionRelation.ByGroup), o => o.Value == FactionRelation.ByGroup);
    }
}
