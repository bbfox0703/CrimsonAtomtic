using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// The rows a faction relation change leaves in the save. The game writes a
/// relation on both factions, Neutral as a row without a type, and a faction
/// without relations as an absent list, so the editor has to leave the same
/// shapes, and neither side when the other cannot be written.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class FactionRelationWriteTests
{
    private const uint Player = FactionRelationService.PlayerFactionFallback;

    /// <summary>A faction key no save holds.</summary>
    private const uint NoFaction = 4_000_000_000;

    private sealed class Harness : IDisposable
    {
        private readonly NativeSaveLoader _native = new();

        public Harness(string live)
        {
            Save = new ScratchSave(live);
            Loader = new FaultInjectingLoader(_native);
            Blocks = Loader.Load(Save.Path).Blocks;
            Service = new FactionRelationService(Loader);
            Assert.Equal(Player, Service.PlayerFaction(Save.Path, Blocks));
        }

        public ScratchSave Save { get; }

        public FaultInjectingLoader Loader { get; }

        public IReadOnlyList<BlockSummary> Blocks { get; }

        public FactionRelationService Service { get; }

        public int Block => Blocks.First(b => b.ClassName == SaveSchemaNames.FactionSaveData).Index;

        public FactionRelationApplyResult Apply(params (uint Faction, FactionRelation Relation)[] changes) =>
            Service.Apply(Save.Path, Blocks, changes.Select(c => new FactionRelationChange(c.Faction, c.Relation)).ToList());

        public string Dump() => LiveEdit.Dump(Loader.LoadBlockDetails(Save.Path, Block));

        public DecodedFieldRow Relations(uint faction, ISaveLoader? loader = null) =>
            LiveEdit.Field(LiveEdit.Walk(loader ?? Loader, Save.Path, Block, [Step(faction)]), SaveSchemaNames.FactionRelationDataList);

        public BlockDetails Row(uint faction, uint target, ISaveLoader? loader = null) =>
            Assert.Single(Relations(faction, loader).Elements!, r => LiveEdit.Scalar(r, SaveSchemaNames.TargetFactionKey) == target);

        // No change adds or removes a faction, so one read serves every step.
        private DecodedFieldRow? _factions;

        public PathStep Step(uint faction)
        {
            var list = _factions ??= LiveEdit.Field(
                Loader.LoadBlockDetails(Save.Path, Block), SaveSchemaNames.FactionElementSaveDataList);
            var index = list.Elements!.Select((e, i) => (e, i))
                .First(x => LiveEdit.Scalar(x.e, SaveSchemaNames.OwnerFactionKey) == faction).i;
            return new PathStep((uint)list.FieldIndex, (uint)index);
        }

        /// <summary>The relation both sides express; fails when they disagree.</summary>
        public FactionRelation Relation(uint faction)
        {
            var entry = Service.Scan(Save.Path, Blocks).Single(e => e.FactionKey == faction);
            Assert.False(entry.IsMismatched, $"faction {faction}: {entry.PlayerToFaction} / {entry.FactionToPlayer}");
            return entry.PlayerToFaction;
        }

        /// <summary>The factions whose relation with the player is <paramref name="relation"/> on both sides.</summary>
        public List<uint> With(FactionRelation relation) =>
            Service.Scan(Save.Path, Blocks).Where(e => e.PlayerToFaction == relation && !e.IsMismatched)
                .Select(e => e.FactionKey).ToList();

        public void Dispose()
        {
            _native.Dispose();
            Save.Dispose();
        }
    }

    private static Harness? Open() =>
        File.Exists("crimson_rs.dll") && TestSaves.Newest() is { } live ? new Harness(live) : null;

    /// <summary>The factions with no relation at all, whose list is absent.</summary>
    private static List<uint> WithoutRows(Harness h)
    {
        var without = LiveEdit.Field(h.Loader.LoadBlockDetails(h.Save.Path, h.Block), SaveSchemaNames.FactionElementSaveDataList)
            .Elements!.Where(e => !LiveEdit.Field(e, SaveSchemaNames.FactionRelationDataList).Present)
            .Select(e => (uint)LiveEdit.Scalar(e, SaveSchemaNames.OwnerFactionKey)).ToHashSet();
        var found = h.With(FactionRelation.GroupDefault).Where(without.Contains).Take(2).ToList();
        Assert.Equal(2, found.Count);
        return found;
    }

    private static void AssertNeutralRow(BlockDetails row)
    {
        Assert.False(LiveEdit.Field(row, SaveSchemaNames.RelationTypeRaw).Present);
        Assert.Equal(uint.MaxValue, LiveEdit.Scalar(row, SaveSchemaNames.DueDate));
    }

    [Fact]
    public void Neutral_OnATypedRelation_KeepsBothRowsWithoutAType()
    {
        using var h = Open();
        if (h is null) return;
        var faction = h.With(FactionRelation.BloodAlly)[0];

        Assert.Equal(new FactionRelationApplyResult(1, null), h.Apply((faction, FactionRelation.Neutral)));

        var (fresh, _) = LiveEdit.WriteAndReload(h.Loader, h.Save);
        using var __ = fresh;
        AssertNeutralRow(h.Row(Player, faction, fresh));
        AssertNeutralRow(h.Row(faction, Player, fresh));
    }

    /// <summary>
    /// A new row is a copy of the list's first one, here one with a type,
    /// which must not come along.
    /// </summary>
    [Fact]
    public void Neutral_OnAFactionWithoutRows_AddsRowsWithoutAType()
    {
        using var h = Open();
        if (h is null) return;
        var faction = WithoutRows(h)[0];
        var list = h.Relations(Player);
        var type = LiveEdit.Field(list.Elements![0], SaveSchemaNames.RelationTypeRaw);
        PathStep[] first = [h.Step(Player), new PathStep((uint)list.FieldIndex, 0)];
        if (type.Present)
        {
            h.Loader.SetScalarField(h.Block, first, type.FieldIndex, [(byte)FactionRelation.War]);
        }
        else
        {
            h.Loader.SetScalarFieldPresent(h.Block, first, type.FieldIndex, makePresent: true, [(byte)FactionRelation.War]);
        }

        Assert.Equal(new FactionRelationApplyResult(1, null), h.Apply((faction, FactionRelation.Neutral)));

        var (fresh, _) = LiveEdit.WriteAndReload(h.Loader, h.Save);
        using var __ = fresh;
        AssertNeutralRow(h.Row(Player, faction, fresh));
        AssertNeutralRow(h.Row(faction, Player, fresh));
        Assert.Equal(list.Elements!.Count + 1, h.Relations(Player, fresh).Elements!.Count);
        Assert.Single(h.Relations(faction, fresh).Elements!);
    }

    [Fact]
    public void GroupDefault_RemovesOnlyThatRow_AndTheLastRowsList()
    {
        using var h = Open();
        if (h is null) return;
        var faction = h.With(FactionRelation.BloodAlly).First(f => h.Relations(f).Elements!.Count == 1);
        var others = h.Relations(Player).Elements!
            .Where(r => LiveEdit.Scalar(r, SaveSchemaNames.TargetFactionKey) != faction).Select(LiveEdit.Dump).ToList();
        Assert.NotEmpty(others);

        Assert.Equal(new FactionRelationApplyResult(1, null), h.Apply((faction, FactionRelation.GroupDefault)));

        var (fresh, _) = LiveEdit.WriteAndReload(h.Loader, h.Save);
        using var __ = fresh;
        Assert.False(h.Relations(faction, fresh).Present);
        Assert.Equal(others, h.Relations(Player, fresh).Elements!.Select(LiveEdit.Dump));
    }

    /// <summary>
    /// The player's row is written first, so each of these fails with one side
    /// already in place.
    /// </summary>
    [Theory]
    [InlineData(nameof(ISaveLoader.SetObjectListPresent), 1)]
    [InlineData(FaultInjectingLoader.Commit, 1)]
    public void ARelationThatFailsOnTheSecondSide_IsNotLeftOneSided(string failingOp, int ordinal)
    {
        using var h = Open();
        if (h is null) return;
        var faction = WithoutRows(h)[0];
        var before = h.Dump();
        h.Loader.Fail = c => c.Op == failingOp && c.Ordinal == ordinal;

        var result = h.Apply((faction, FactionRelation.BloodAlly));

        Assert.Equal(1, h.Loader.Injected);
        Assert.Equal(1, h.Loader.Count(nameof(ISaveLoader.ListCloneElement)));
        Assert.Equal(0, result.Applied);
        Assert.Contains(h.Loader.ErrorCodeName, result.Error, StringComparison.Ordinal);
        Assert.Equal(before, h.Dump());
    }

    [Fact]
    public void AFailingChange_KeepsTheOnesBeforeIt()
    {
        using var h = Open();
        if (h is null) return;
        var factions = WithoutRows(h);
        h.Loader.Fail = c => c.Op == nameof(ISaveLoader.SetObjectListPresent) && c.Ordinal == 2;

        var result = h.Apply((factions[0], FactionRelation.War), (factions[1], FactionRelation.War));

        Assert.Equal(1, h.Loader.Injected);
        Assert.Equal(1, result.Applied);
        Assert.NotNull(result.Error);
        Assert.Equal(FactionRelation.War, h.Relation(factions[0]));
        Assert.Equal(FactionRelation.GroupDefault, h.Relation(factions[1]));
    }

    [Fact]
    public void AFactionTheSaveLacks_IsRefusedAfterTheChangesBeforeIt()
    {
        using var h = Open();
        if (h is null) return;
        var faction = WithoutRows(h)[0];

        var result = h.Apply((faction, FactionRelation.War), (NoFaction, FactionRelation.War));

        Assert.Equal(1, result.Applied);
        Assert.NotNull(result.Error);
        Assert.Equal(FactionRelation.War, h.Relation(faction));
        Assert.DoesNotContain(h.Relations(Player).Elements!,
            r => LiveEdit.Scalar(r, SaveSchemaNames.TargetFactionKey) == NoFaction);
    }
}
