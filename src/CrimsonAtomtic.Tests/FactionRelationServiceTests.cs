using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Edit Faction Relations against a copy of the newest save: every kind of
/// change — retype a row, turn a Neutral row into War, add rows to a faction
/// that had none, remove rows back to the group default — lands in both
/// directions and reads back from the written file.
/// </summary>
public sealed class FactionRelationServiceTests(ITestOutputHelper output)
{
    [Fact]
    public void Apply_AllFourShapes_RoundTripBothWays()
    {
        if (!File.Exists("crimson_rs.dll") || TestSaves.Newest() is not { } save)
        {
            return;
        }
        var dir = Directory.CreateTempSubdirectory("crimson-rel-");
        try
        {
            using var loader = new NativeSaveLoader();
            var blocks = loader.Load(save).Blocks;
            var service = new FactionRelationService(loader);
            Assert.Equal(1000000u, service.PlayerFaction(save, blocks));
            var before = service.Scan(save, blocks);
            Assert.True(before.Count > 100, $"expected >100 factions, got {before.Count}");
            Assert.DoesNotContain(before, e => e.FactionKey == 1000000);

            static bool Typed(FactionRelationEntry e) =>
                e.PlayerToFaction is FactionRelation.War or FactionRelation.Agreement or FactionRelation.BloodAlly
                && !e.IsMismatched;
            var typed = before.Where(Typed).ToList();
            var neutral = before.FirstOrDefault(e => e is { PlayerToFaction: FactionRelation.Neutral, IsMismatched: false });
            var none = before.FirstOrDefault(e => e is { PlayerToFaction: FactionRelation.GroupDefault, FactionToPlayer: FactionRelation.GroupDefault });
            if (typed.Count < 2 || neutral is null || none is null)
            {
                return; // this save lacks one of the shapes
            }
            var retype = typed[0];
            var remove = typed[1];
            var newType = retype.PlayerToFaction == FactionRelation.Agreement ? FactionRelation.BloodAlly : FactionRelation.Agreement;
            List<FactionRelationChange> changes =
            [
                new(retype.FactionKey, newType),
                new(neutral.FactionKey, FactionRelation.War),
                new(none.FactionKey, FactionRelation.BloodAlly),
                new(remove.FactionKey, FactionRelation.GroupDefault),
            ];
            output.WriteLine(string.Join("; ", changes.Select(c =>
                $"{c.FactionKey}: {before.Single(e => e.FactionKey == c.FactionKey).PlayerToFaction} -> {c.Relation}")));
            var result = service.Apply(save, blocks, changes);
            Assert.Null(result.Error);
            Assert.Equal(4, result.Applied);

            var outPath = Path.Combine(dir.FullName, "save.save");
            loader.WriteToFile(outPath);
            using var reread = new NativeSaveLoader();
            var blocks2 = reread.Load(outPath).Blocks;
            var after = new FactionRelationService(reread).Scan(outPath, blocks2).ToDictionary(e => e.FactionKey);
            foreach (var c in changes)
            {
                var e = after[c.FactionKey];
                Assert.Equal(c.Relation, e.PlayerToFaction);
                Assert.Equal(c.Relation, e.FactionToPlayer);
            }
            // Everything else is untouched.
            foreach (var b in before.Where(b => changes.All(c => c.FactionKey != b.FactionKey)))
            {
                Assert.Equal(b, after[b.FactionKey]);
            }
            var block = blocks2.Single(b => b.ClassName == "FactionSaveData").Index;
            Assert.Empty(reread.LoadBlockDetails(outPath, block).UndecodedRanges);
            AssertNewRowShape(reread, outPath, block, none.FactionKey);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    /// <summary>A row added from scratch carries the target, the type and the permanent due date.</summary>
    private static void AssertNewRowShape(NativeSaveLoader loader, string path, int block, uint faction)
    {
        var details = loader.LoadBlockDetails(path, block);
        var element = details.Fields.Single(f => f.Name == "_factionElementSaveDataList").Elements!
            .Single(e => U(e, "_ownerFactionKey") == faction);
        var row = Assert.Single(element.Fields.Single(f => f.Name == "_factionRelationDataList").Elements!);
        Assert.Equal(1000000UL, U(row, "_targetFactionKey"));
        Assert.Equal((ulong)FactionRelation.BloodAlly, U(row, "_relationTypeRaw"));
        Assert.Equal((ulong)uint.MaxValue, U(row, "_dueDate"));
    }

    [Fact]
    public void RelationGroupNames_ResolveThroughTheTable()
    {
        if (!File.Exists("crimson_rs.dll")
            || LiveInstall.FindGroupPamt(GameDataLayout.GameDataGroup) is not { } pamt)
        {
            return;
        }
        using var loc = new LocalizationProvider(new NativePazExtractor());
        Assert.True(loc.TryBootstrapFromGameRoot(Path.GetDirectoryName(Path.GetDirectoryName(pamt))));
        Assert.Equal("Graymane", loc.ResolveByFieldTypeName("FactionRelationGroupKey", 16963));
        Assert.Equal("HostileCombat", loc.ResolveByFieldTypeName("FactionRelationGroupKey", 16965));
        Assert.Equal("Monster_Common", loc.ResolveByFieldTypeName("FactionRelationGroupKey", 16967));

        // The group matrix (crimson-rs #121), checked against the game:
        // bandits (Monster_Common) attack the player's Graymane, NPCs don't.
        Assert.Equal(FactionRelation.War, loc.GroupRelation(16963, 16967));
        Assert.Equal(FactionRelation.War, loc.GroupRelation(16967, 16963));
        Assert.Equal(FactionRelation.War, loc.GroupRelation(16963, 16965));
        Assert.Equal(FactionRelation.BloodAlly, loc.GroupRelation(16963, 16966));
        Assert.Equal(FactionRelation.BloodAlly, loc.GroupRelation(16963, 16964));
        Assert.Null(loc.GroupRelation(16963, 16963));

        // Faction-group (region) names localize the node editor's regions.
        loc.SecondaryLanguage = "zho-tw";
        var groups = loc.FactionGroupNames();
        Assert.Equal("埃爾南德", groups["Hernand"]);
        Assert.Equal("赤血沙漠", groups["Crimson Desert"]);
        Assert.Equal("大洋", groups["Great Ocean"]);
    }

    /// <summary>
    /// A faction's relation group (<c>_relationGroupKey</c>, u16) is in the
    /// save and can be changed; everything else stays as it was.
    /// </summary>
    [Fact]
    public void Apply_ChangesARelationGroup_AndReadsBack()
    {
        if (!File.Exists("crimson_rs.dll") || TestSaves.Newest() is not { } save)
        {
            return;
        }
        var dir = Directory.CreateTempSubdirectory("crimson-relgroup-");
        try
        {
            using var loader = new NativeSaveLoader();
            var blocks = loader.Load(save).Blocks;
            var service = new FactionRelationService(loader);
            var before = service.Scan(save, blocks);
            // Faction_Bandit (Monster_Common on every save seen) → FriendlyCombat.
            var bandit = before.SingleOrDefault(e => e.FactionKey == 1000128);
            if (bandit is null || bandit.RelationGroupKey == 16964)
            {
                return;
            }
            var result = service.Apply(save, blocks, [], [new FactionGroupChange(1000128, 16964)]);
            Assert.Null(result.Error);
            Assert.Equal(1, result.GroupsApplied);

            var outPath = Path.Combine(dir.FullName, "save.save");
            loader.WriteToFile(outPath);
            using var reread = new NativeSaveLoader();
            var after = new FactionRelationService(reread).Scan(outPath, reread.Load(outPath).Blocks)
                .ToDictionary(e => e.FactionKey);
            Assert.Equal(16964u, after[1000128].RelationGroupKey);
            foreach (var b in before.Where(b => b.FactionKey != 1000128))
            {
                Assert.Equal(b, after[b.FactionKey]);
            }
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    /// <summary>
    /// Member counts come from characterinfo's faction field and are what
    /// the in-game test hinged on: Hernand's guards follow Celeste_Hernand
    /// (66 characters), while the Roberts family faction has 2.
    /// </summary>
    [Fact]
    public void MemberCountsAndGroupNames_Live()
    {
        if (!File.Exists("crimson_rs.dll")
            || LiveInstall.FindGroupPamt(GameDataLayout.GameDataGroup) is not { } pamt)
        {
            return;
        }
        using var loc = new LocalizationProvider(new NativePazExtractor());
        Assert.True(loc.TryBootstrapFromGameRoot(Path.GetDirectoryName(Path.GetDirectoryName(pamt))));
        Assert.Equal(66, loc.FactionMemberCount(1000131));   // Faction_Celeste_Hernand
        // dlc_01 adds 15 Greymane characters when it is installed (merged at bootstrap).
        var hasDlc = GameDataLayout.DlcNames(Path.GetDirectoryName(Path.GetDirectoryName(pamt))!).Contains("dlc_01");
        Assert.Equal(hasDlc ? 187 : 172, loc.FactionMemberCount(1000000));  // Faction_Graymane
        Assert.Equal(2, loc.FactionMemberCount(1000001));    // Faction_Roberts
        Assert.Equal(0, loc.FactionMemberCount(1000002));    // Faction_Serkis
        Assert.Equal("Hernand", loc.ResolveFactionDisplayName(1000131).English);
        Assert.Equal("Greymanes", loc.ResolveFactionDisplayName(1000000).English);

        // Factions have no names; their members' do, and that is what the
        // editor shows. The guards are what the player sees in Hernand.
        Assert.Equal("Hernandian Guard", loc.FactionMemberNames(1000131)[0].Name);
        Assert.Equal("Bandit", loc.FactionMemberNames(1000128)[0].Name);
        Assert.Empty(loc.FactionMemberNames(1000002)); // Faction_Serkis has no members
    }

    /// <summary>
    /// A faction node has no name of its own; it names a knowledge row whose
    /// title is the place the game shows.
    /// </summary>
    [Fact]
    public void FactionNodePlaceNames_Live()
    {
        if (!File.Exists("crimson_rs.dll")
            || LiveInstall.FindGroupPamt(GameDataLayout.GameDataGroup) is not { } pamt)
        {
            return;
        }
        using var loc = new LocalizationProvider(new NativePazExtractor());
        Assert.True(loc.TryBootstrapFromGameRoot(Path.GetDirectoryName(Path.GetDirectoryName(pamt))));
        Assert.Equal("Hernand Castle", loc.ResolveFactionNodeName(1000044).English);   // Node_Her_HernandCastle
        Assert.Equal("Glenbright Farm", loc.ResolveFactionNodeName(1000311).English);  // Node_Her_GlenbrightFarm
        Assert.Equal("Howling Hill", loc.ResolveFactionNodeName(1000003).English);     // Node_Her_GreymaneCamp
        Assert.Null(loc.ResolveFactionNodeName(uint.MaxValue).English);
    }

    /// <summary>
    /// dlc_01's copies of factionnode / knowledge / faction / characterinfo
    /// are merged into the base handles, so DLC rows
    /// resolve too. Skipped on an install without the DLC.
    /// </summary>
    [Fact]
    public void DlcRows_ResolveAfterMerge_Live()
    {
        if (!File.Exists("crimson_rs.dll")
            || LiveInstall.FindGroupPamt(GameDataLayout.GameDataGroup) is not { } pamt)
        {
            return;
        }
        var root = Path.GetDirectoryName(Path.GetDirectoryName(pamt))!;
        if (!GameDataLayout.DlcNames(root).Contains("dlc_01"))
        {
            return;
        }
        using var loc = new LocalizationProvider(new NativePazExtractor());
        Assert.True(loc.TryBootstrapFromGameRoot(root));
        Assert.Equal("Iliya Island", loc.ResolveFactionNodeName(1000566).English);     // Node_Ocean_IliyaIsland
        Assert.Equal("Faction_Satyros", loc.ResolveByFieldTypeName("FactionKey", 1000099));
        Assert.Equal(9, loc.FactionMemberCount(1000099));
    }

    /// <summary>
    /// A faction or node counts as the DLC's only when the base game lacks it:
    /// dlc_01's tables repeat many base rows (1000000 and 1000044 here).
    /// </summary>
    [Fact]
    public void Source_TellsDlcRowsFromBaseRows_Live()
    {
        if (!File.Exists("crimson_rs.dll")
            || LiveInstall.FindGroupPamt(GameDataLayout.GameDataGroup) is not { } pamt)
        {
            return;
        }
        var root = Path.GetDirectoryName(Path.GetDirectoryName(pamt))!;
        using var loc = new LocalizationProvider(new NativePazExtractor());
        Assert.True(loc.TryBootstrapFromGameRoot(root));
        var baseGame = new GameDataSource(Known: true, Dlc: null);
        var unknown = new GameDataSource(Known: false, Dlc: null);
        Assert.Equal(baseGame, loc.FactionSource(1000000));      // Faction_Graymane
        Assert.Equal(baseGame, loc.FactionNodeSource(1000044));  // Node_Her_HernandCastle
        Assert.Equal(unknown, loc.FactionSource(uint.MaxValue));
        Assert.Equal(unknown, loc.FactionNodeSource(uint.MaxValue));

        var expected = GameDataLayout.DlcNames(root).Contains("dlc_01")
            ? new GameDataSource(Known: true, Dlc: "dlc_01")
            : unknown;
        Assert.Equal(expected, loc.FactionSource(1000099));      // Faction_Satyros
        Assert.Equal(expected, loc.FactionNodeSource(1000566));  // Node_Ocean_IliyaIsland
        Assert.Equal("Base game", baseGame.Label);
        Assert.Equal("DLC (dlc_01)", new GameDataSource(Known: true, Dlc: "dlc_01").Label);
        Assert.Equal("Unknown", unknown.Label);
    }

    private static ulong U(BlockDetails element, string field)
    {
        var f = element.Fields.Single(x => x.Name == field);
        return f.Present && ScalarFieldEditing.TryParse(f.Value, out var raw, out _)
            ? ulong.Parse(raw, System.Globalization.CultureInfo.InvariantCulture)
            : ulong.MaxValue - 1;
    }
}
