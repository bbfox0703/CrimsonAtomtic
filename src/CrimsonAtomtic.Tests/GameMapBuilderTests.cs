using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.RustInterop;
using SkiaSharp;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>The map picture made from the installed game's own files.</summary>
public sealed class GameMapBuilderTests : IDisposable
{
    private readonly string _cache = Directory.CreateTempSubdirectory("crimson-game-map-").FullName;

    public void Dispose() => Directory.Delete(_cache, recursive: true);

    [Fact]
    public async Task WithoutAnInstall_ThereIsNoMap()
    {
        using var noGame = new LocalizationProvider(new NativePazExtractor());

        Assert.Null(await GameMapBuilder.EnsureAsync(noGame, _cache, cancellationToken: TestContext.Current.CancellationToken));
    }

    /// <summary>A map made earlier stays usable when the game is not reachable.</summary>
    [Fact]
    public async Task WithoutAnInstall_ACachedMapIsUsed()
    {
        using var noGame = new LocalizationProvider(new NativePazExtractor());
        var file = Path.Combine(_cache, "worldmap.jpg");
        await File.WriteAllBytesAsync(file, [1], TestContext.Current.CancellationToken);

        Assert.Equal(file, await GameMapBuilder.EnsureAsync(noGame, _cache, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task LiveInstall_PaintsLandAndSeaWhereTheyAre()
    {
        var pamt = LiveInstall.FindGroupPamt("0012");
        Assert.SkipWhen(pamt is null, "No game install.");
        using var localization = new LocalizationProvider(new NativePazExtractor());
        localization.TryBootstrapFromGameRoot(Path.GetDirectoryName(Path.GetDirectoryName(pamt))!);
        var shares = new List<double>();
        var progress = new Collector(shares);

        var path = await GameMapBuilder.EnsureAsync(localization, _cache, progress, TestContext.Current.CancellationToken);

        Assert.NotNull(path);
        Assert.Equal(1.0, shares.Max());
        using var map = SKBitmap.Decode(path);
        Assert.Equal((GameMapBuilder.Side, GameMapBuilder.Side), (map.Width, map.Height));
        Assert.False(IsSea(map, -10700, -3000), "Hernand is on land.");
        Assert.False(IsSea(map, -7900, -2600), "Demeniss is on land.");
        Assert.True(IsSea(map, 1000, -9000), "The open sea is south-east of the mainland.");

        // Up to date, so nothing is drawn again.
        shares.Clear();
        Assert.Equal(path, await GameMapBuilder.EnsureAsync(localization, _cache, progress, TestContext.Current.CancellationToken));
        Assert.Empty(shares);
    }

    [Fact]
    public void WithoutAnInstall_ThereIsNoRenderer()
    {
        using var noGame = new LocalizationProvider(new NativePazExtractor());

        Assert.Null(GameMapRenderer.Open(noGame));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(12)]
    public void LiveInstall_AnEnlargedViewShowsTheSameGround(int scale)
    {
        var pamt = LiveInstall.FindGroupPamt("0012");
        Assert.SkipWhen(pamt is null, "No game install.");
        using var localization = new LocalizationProvider(new NativePazExtractor());
        localization.TryBootstrapFromGameRoot(Path.GetDirectoryName(Path.GetDirectoryName(pamt))!);
        using var renderer = GameMapRenderer.Open(localization)!;

        bool SeaAt(double worldX, double worldZ)
        {
            var (x, y) = WorldMapAffine.Game.WorldToPixel(worldX, worldZ);
            var view = renderer.Render((long)(x * scale) - 8, (long)(y * scale) - 8, 16, 16, scale, TestContext.Current.CancellationToken);
            var centre = ((8 * 16) + 8) * 4;
            return view[centre + 2] > view[centre] + 30;
        }

        Assert.False(SeaAt(-7900, -2600), "Demeniss is on land.");
        Assert.True(SeaAt(1000, -9000), "The open sea is south-east of the mainland.");
        // Past the map's rim there is nothing to read, and nothing to fail on.
        Assert.Equal(64 * 64 * 4, renderer.Render(-32, -32, 64, 64, scale, TestContext.Current.CancellationToken).Length);
    }

    [Fact]
    public void LiveInstall_AViewGivenUpLeavesTheRendererUsable()
    {
        var pamt = LiveInstall.FindGroupPamt("0012");
        Assert.SkipWhen(pamt is null, "No game install.");
        using var localization = new LocalizationProvider(new NativePazExtractor());
        localization.TryBootstrapFromGameRoot(Path.GetDirectoryName(Path.GetDirectoryName(pamt))!);
        using var renderer = GameMapRenderer.Open(localization)!;

        Assert.ThrowsAny<OperationCanceledException>(() => renderer.Render(4000, 4000, 64, 64, 1, new CancellationToken(true)));

        Assert.Equal(64 * 64 * 4, renderer.Render(4000, 4000, 64, 64, 1, TestContext.Current.CancellationToken).Length);
    }

    private static bool IsSea(SKBitmap map, double worldX, double worldZ)
    {
        var (x, y) = WorldMapAffine.Game.WorldToDisplayPixel(worldX, worldZ, map.Width, map.Height);
        var colour = map.GetPixel((int)x, (int)y);
        return colour.Blue > colour.Red + 30;
    }

    [Fact]
    public void Tile_ReadsTheTopLevelOnly()
    {
        var tile = GameMapBuilder.ReadTile([.. DdsHeader(side: 2, bits: 8), 1, 2, 3, 4, 99]);

        Assert.Equal(2, tile.Side);
        Assert.Equal<byte>([1, 2, 3, 4], tile.Values);
    }

    [Theory]
    [InlineData(2, 32, 16)]
    [InlineData(2, 8, 3)]
    [InlineData(1024, 8, 1024 * 1024)]
    public void Tile_OfAnotherFormat_IsRefused(int side, int bits, int pixelBytes) =>
        Assert.Throws<InvalidDataException>(() =>
            GameMapBuilder.ReadTile([.. DdsHeader(side, bits), .. new byte[pixelBytes]]));

    private static byte[] DdsHeader(int side, int bits)
    {
        var header = new byte[128];
        "DDS "u8.CopyTo(header);
        BitConverter.TryWriteBytes(header.AsSpan(12), side);
        BitConverter.TryWriteBytes(header.AsSpan(16), side);
        BitConverter.TryWriteBytes(header.AsSpan(88), bits);
        return header;
    }

    private sealed class Collector(List<double> into) : IProgress<double>
    {
        public void Report(double value) { lock (into) { into.Add(value); } }
    }
}
