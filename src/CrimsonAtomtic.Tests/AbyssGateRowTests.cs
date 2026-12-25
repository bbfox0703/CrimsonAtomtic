using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// What an abyss-gate row offers for a state and shows for a position. The
/// rows are built by hand, since a save need not hold the rare states.
/// </summary>
public sealed class AbyssGateRowTests
{
    private static AbyssGateRow Row(uint state, PositionedEntityRecord? position = null) =>
        new(parent: null!, blockIndex: 0, [new PathStep(0, 0)], stateHashFieldIndex: 0, gimmickInfoKey: 1,
            gimmickName: "gimmick_abyssone_bridge_gate_01", ownerLevelName: "AbyssRuins_Her_0030",
            fieldGimmickSaveDataKey: 1, currentStateHash: state, position: position);

    /// <summary>Flipping scenery or a state nobody has explained could break the gimmick.</summary>
    [Theory]
    [InlineData(AbyssGatesViewModel.IdleDecoration)]
    [InlineData(0x0BADF00Du)]
    [InlineData(0u)]
    public void AStateThatIsNeitherLockedNorUnlocked_IsReadOnly(uint state)
    {
        var row = Row(state);

        Assert.False(row.CanLock);
        Assert.False(row.CanUnlock);
        Assert.False(row.LockCommand.CanExecute(null));
        Assert.False(row.UnlockCommand.CanExecute(null));
    }

    /// <summary>The hash is the only thing a user can report about such a state.</summary>
    [Fact]
    public void AnUnknownState_ShowsItsHashInEightDigits() =>
        Assert.Contains("0BADF00D", Row(0x0BADF00D).StateLabel, StringComparison.Ordinal);

    [Theory]
    [InlineData(1399f, "Ground")]
    [InlineData(AbyssGatesViewModel.SkyMinHeight, "Sky")]
    [InlineData(1800f, "Sky")]
    public void Height_SplitsGroundFromSky(float height, string expected)
    {
        var row = Row(AbyssGatesViewModel.DefaultUntouched,
            FlatListLoader.Position(PositionKind.Gimmick, x: -5000, y: height, z: 25));

        Assert.Equal(expected, row.AltitudeLabel);
        Assert.NotEmpty(row.PositionText);
    }

    [Fact]
    public void WithoutAPosition_TheAltitudeIsUnknownAndNoCoordinatesShow()
    {
        var row = Row(AbyssGatesViewModel.DefaultUntouched);

        Assert.Equal("Unknown", row.AltitudeLabel);
        Assert.Empty(row.PositionText);
    }
}

/// <summary>How a region guessed from an internal name is labelled.</summary>
public sealed class GameRegionsTests
{
    private static readonly Dictionary<string, string?> GroupNames = new(StringComparer.Ordinal)
    {
        ["Hernand"] = "埃爾南德",
        ["Pailune"] = null,
        ["Demeniss"] = "Demeniss",
    };

    [Theory]
    [InlineData("Hernand", "Hernand / 埃爾南德")]
    [InlineData("Kweiden", "Kweiden")]   // no faction group of that name
    [InlineData("Pailune", "Pailune")]   // no secondary language
    [InlineData("Demeniss", "Demeniss")] // same in both languages
    public void Label_AddsTheSecondaryNameOnlyWhereThereIsAnother(string region, string expected) =>
        Assert.Equal(expected, GameRegions.Label(region, GroupNames));
}
