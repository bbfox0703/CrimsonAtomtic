using System.Globalization;
using System.Text.RegularExpressions;
using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>What the World Map's object search box matches.</summary>
public sealed class EntityChoiceTests
{
    private static EntityChoice Choice(uint rawKey) => new(
        PositionKind.Gimmick, "Howling Hill Nexus / 嚎叫之丘", "Howling Hill Nexus", "嚎叫之丘", "Region_Hernand",
        rawKey, WorldX: 0, WorldZ: 0, FieldInfoKey: 0);

    [Theory]
    [InlineData("howling hILL", true)]
    [InlineData("嚎叫", true)]
    [InlineData("region_hern", true)]
    [InlineData("00058", true)]
    [InlineData("", true)]
    [InlineData("Pailune", false)]
    [InlineData("999", false)]
    public void MatchesFilter_LooksAtNamesRegionAndKey(string filter, bool expected) =>
        Assert.Equal(expected, Choice(1000583).MatchesFilter(filter));

    /// <summary>The names must match by themselves: the label may be shortened or reworded.</summary>
    [Theory]
    [InlineData("nexus")]
    [InlineData("嚎叫")]
    public void MatchesFilter_FindsANameTheLabelDoesNotShow(string filter) =>
        Assert.True((Choice(1) with { DisplayLabel = "Gimmick" }).MatchesFilter(filter));

    /// <summary>Key 0 stands for "no key", so it is not something to find.</summary>
    [Fact]
    public void MatchesFilter_DoesNotMatchAMissingKey() => Assert.False(Choice(0).MatchesFilter("0"));
}

/// <summary>
/// The World Map window's object list, marker and basemap, on made-up
/// positions and without game data.
/// </summary>
public sealed partial class WorldMapViewModelTests : IDisposable
{
    private const uint ActiveCharacter = 1;

    private readonly string _appData = Directory.CreateTempSubdirectory("crimson-world-map-").FullName;
    private readonly LocalizationProvider _noGameData = new(new NativePazExtractor());

    private readonly FlatListLoader _loader = new()
    {
        Positions =
        [
            FlatListLoader.Position(PositionKind.ActiveChar, -10503.166f, 700, -4375.878f, characterKey: ActiveCharacter),
            FlatListLoader.Position(PositionKind.Mercenary, -4261.4126f, 650, -4629.5674f, characterKey: 1000791, mercenaryNo: 42),
            FlatListLoader.Position(PositionKind.Gimmick, -6196.8916f, 500, 1010.535f, gimmickKey: 1000583),
            FlatListLoader.Position(PositionKind.Gimmick, -11517.122f, 900, -4628.4424f, gimmickKey: 1000584),
        ],
    };

    public void Dispose()
    {
        _noGameData.Dispose();
        AppSettingsStore.Flush(TimeSpan.FromSeconds(10));
        Directory.Delete(_appData, recursive: true);
    }

    private WorldMapViewModel Open(string? path = null) =>
        new(_loader, new ScratchPlatformPaths(_appData), _noGameData, initialBitmap: null, initialPath: path);

    /// <summary>Asking for the game's map without a game says so, and keeps what is on show.</summary>
    [Fact]
    public async Task GameMap_WithoutAnInstall_SaysSo()
    {
        using var map = Open("picture.png");

        await map.LoadGameMapAsync(forgetPicture: true);

        Assert.False(map.IsGameMap);
        Assert.True(map.CanLoadGameMap);
        Assert.Equal("picture.png", map.BasemapPath);
        Assert.NotNull(map.BasemapNotice);
        Assert.Equal(map.BasemapNotice, map.BasemapPathLabel);
    }

    [GeneratedRegex(@"^X=(-?[\d.]+)  Z=(-?[\d.]+)$")]
    private static partial Regex CursorText();

    [Fact]
    public void Objects_ListEveryPositionWithItsWorldCoordinates()
    {
        using var map = Open();

        Assert.Equal(
            _loader.Positions.Select(p => (p.Kind, (double)p.PosX, (double)p.PosZ)),
            map.FilteredObjects.Select(o => (o.Kind, o.WorldX, o.WorldZ)));
    }

    /// <summary>Without game data the numbers are all there is to tell two objects apart.</summary>
    [Fact]
    public void Objects_WithoutGameData_AreLabelledByNumber()
    {
        using var map = Open();

        Assert.All(map.FilteredObjects.Where(o => o.Kind == PositionKind.Gimmick), o =>
            Assert.Contains(o.RawKey.ToString(CultureInfo.InvariantCulture), o.DisplayLabel, StringComparison.Ordinal));
        Assert.Contains("42", map.FilteredObjects.Single(o => o.Kind == PositionKind.Mercenary).DisplayLabel, StringComparison.Ordinal);
    }

    [Fact]
    public void ActiveCharacter_WithoutGameData_IsLabelledByKey()
    {
        using var map = Open();

        Assert.Contains(ActiveCharacter.ToString(CultureInfo.InvariantCulture),
            map.FilteredObjects.Single(o => o.Kind == PositionKind.ActiveChar).DisplayLabel, StringComparison.Ordinal);
    }

    [Fact]
    public void ObjectFilter_NarrowsTheListAndClearingItRestoresAll()
    {
        using var map = Open();

        map.ObjectFilter = "1000583";
        Assert.Equal(1000583u, Assert.Single(map.FilteredObjects).RawKey);

        map.ObjectFilter = string.Empty;
        Assert.Equal(_loader.Positions.Count, map.FilteredObjects.Count);
    }

    /// <summary>
    /// The pointer over a marker reads the marker's own coordinates. The
    /// reference map is not square and the canvas is, so an axis scaled by the
    /// wrong side is off by tens of units.
    /// </summary>
    [Fact]
    public void CursorOverTheMarker_ReadsTheObjectsCoordinates()
    {
        using var map = Open();
        map.DisplaySide = 1000;
        foreach (var o in map.FilteredObjects)
        {
            map.SelectedObject = o;
            Assert.InRange(map.PingedMarkerX, 0, map.DisplayWidth);
            Assert.InRange(map.PingedMarkerY, 0, map.DisplayHeight);

            map.UpdateCursorCoords(map.PingedMarkerX, map.PingedMarkerY);

            var text = CursorText().Match(map.CursorCoordsText);
            Assert.True(text.Success, map.CursorCoordsText);
            Assert.Equal(o.WorldX, double.Parse(text.Groups[1].Value, CultureInfo.InvariantCulture), 0.06);
            Assert.Equal(o.WorldZ, double.Parse(text.Groups[2].Value, CultureInfo.InvariantCulture), 0.06);
        }
    }

    [Fact]
    public void ResizingTheCanvas_MovesTheMarkerWithIt()
    {
        using var map = Open();
        map.DisplaySide = 800;
        map.SelectedObject = map.FilteredObjects[0];
        var (x, y) = (map.PingedMarkerX, map.PingedMarkerY);
        Assert.True(x > 0 && y > 0);

        map.DisplaySide = 1600;

        Assert.Equal(2 * x, map.PingedMarkerX, 1e-6);
        Assert.Equal(2 * y, map.PingedMarkerY, 1e-6);
    }

    [Fact]
    public void ClearSelection_RemovesTheMarkerAndItsLabel()
    {
        using var map = Open();
        map.SelectedObject = map.FilteredObjects[2];
        Assert.True(map.HasPingedMarker);
        Assert.NotEmpty(map.PingedMarkerLabel);

        map.ClearSelectionCommand.Execute(null);

        Assert.False(map.HasPingedMarker);
        Assert.Empty(map.PingedMarkerLabel);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PickingAFileThatIsNoImage_KeepsTheMapAndTheSavedPath(bool exists)
    {
        const string Before = "the map picked earlier.png";
        await AppSettingsStore.UpdateAsync(_appData, s => s with { WorldMapPath = Before });
        using var map = Open(Before);
        var picked = Path.Combine(_appData, "notes.png");
        if (exists)
        {
            await File.WriteAllTextAsync(picked, "not an image");
        }

        await map.SetBasemapAsync(picked);

        Assert.Equal(Before, map.BasemapPath);
        Assert.False(map.HasMap);
        Assert.Equal(Before, AppSettingsStore.Current(_appData).WorldMapPath);
    }

    [Fact]
    public async Task Open_WhenTheSavedMapFileIsGone_HasNoMap()
    {
        await AppSettingsStore.UpdateAsync(_appData, s => s with { WorldMapPath = Path.Combine(_appData, "gone.jpg") });

        using var map = await WorldMapViewModel.CreateAsync(_loader, new ScratchPlatformPaths(_appData), _noGameData);

        Assert.False(map.HasMap);
        Assert.Null(map.BasemapPath);
        Assert.Equal(_loader.Positions.Count, map.FilteredObjects.Count);
    }
}
