using System.Buffers.Binary;
using System.Text;
using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.Ui.Services;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>The parts of the game map that need no install: its table, its styles and its paint.</summary>
public sealed class WorldMapDrawingTests
{
    // ── uimaptextureinfo ─────────────────────────────────────────────

    private static byte[] PlacedRow(uint key, uint style, uint image, float x, float z)
    {
        var row = new byte[174];
        BinaryPrimitives.WriteUInt32LittleEndian(row, key);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(39), style);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(51), image);
        BinaryPrimitives.WriteSingleLittleEndian(row.AsSpan(135), x);
        BinaryPrimitives.WriteSingleLittleEndian(row.AsSpan(143), z);
        return row;
    }

    private static (byte[] Body, byte[] Header) Table(params (uint Key, string Name, byte[] Row)[] rows)
    {
        using var body = new MemoryStream();
        using var headerStream = new MemoryStream();
        using var header = new BinaryWriter(headerStream);
        header.Write((ushort)rows.Length);
        foreach (var (key, name, row) in rows)
        {
            header.Write(key);
            header.Write((uint)Encoding.UTF8.GetByteCount(name));
            header.Write(Encoding.UTF8.GetBytes(name));
            header.Write((uint)body.Position);
            header.Write((uint)row.Length);
            body.Write(row);
        }
        return (body.ToArray(), headerStream.ToArray());
    }

    [Fact]
    public void Table_ListsThePlacedRowsOnly()
    {
        var actor = new byte[188];
        BinaryPrimitives.WriteUInt32LittleEndian(actor, 8);
        var (body, header) = Table((8, "Actor", actor), (9, "Camp", PlacedRow(9, 11, 12, -10.5f, 20.25f)));

        var row = Assert.Single(UiMapTextureTable.Parse(body, header));

        Assert.Equal(new MapTextureRow(9, "Camp", 11, 12, -10.5f, 20.25f), row);
    }

    [Fact]
    public void Table_ThatDoesNotAddUp_IsRefused()
    {
        var (body, header) = Table((9, "Camp", PlacedRow(9, 1, 2, 0, 0)));

        Assert.Throws<InvalidDataException>(() => UiMapTextureTable.Parse(body, header.AsSpan(0, header.Length - 1)));
        Assert.Throws<InvalidDataException>(() => UiMapTextureTable.Parse(body.AsSpan(0, body.Length - 1), header));
        var (other, _) = Table((7, "Camp", PlacedRow(7, 1, 2, 0, 0)));
        Assert.Throws<InvalidDataException>(() => UiMapTextureTable.Parse(other, header));
    }

    /// <summary>A new row size after a game patch must not pass for an empty map.</summary>
    [Fact]
    public void Table_WithoutAnyKnownRow_IsRefused()
    {
        var row = new byte[180];
        row[0] = 9;
        var (body, header) = Table((9, "Camp", row));

        Assert.Throws<InvalidDataException>(() => UiMapTextureTable.Parse(body, header));
    }

    // ── worldmapicon.css ─────────────────────────────────────────────

    [Fact]
    public void Styles_ReadBothWaysAnAnchorIsWritten()
    {
        var styles = WorldMapStyleSheet.Parse(
            """
            .WorldmapIcon_Setting_Faction_40x27 { top: 50%; width: 34px; height: 23px; translate-x: -50%; translate-y: -62%; scale-x: 1; }
            .WorldmapIcon_Setting_Faction_40x27.Blockade { background-color: #914f4f; }
            .WorldmapIcon_Setting_Faction_Hernand { width: 131.5px; height: 131.5px; transform: translate(-48.6%, -50.4%); background-image: textureid(town_plan); }
            .WorldmapIcon_RegionTitle_2048x256_09 { transform:translate(-50%, -50%); scale-x: 0.9; scale-y: 0.9; }
            """);

        Assert.Equal(3, styles.Count);
        Assert.Equal(new MapIconStyle(34, 23, -0.5, -0.62, 1, null), styles["WorldmapIcon_Setting_Faction_40x27"]);
        var town = styles["WorldmapIcon_Setting_Faction_Hernand"];
        Assert.Equal((131.5, "town_plan"), (town.Width, town.Image));
        Assert.Equal(-0.486, town.OffsetX, 6);
        Assert.Equal(0.9, styles["WorldmapIcon_RegionTitle_2048x256_09"].Scale);
    }

    // ── Paint ────────────────────────────────────────────────────────

    private static readonly float[] PlainPaper =
        Enumerable.Repeat(1f, WorldMapCompositor.TileSide * WorldMapCompositor.TileSide).ToArray();

    private static byte[] Paint(MapLayerTile land, MapLayerTile road, MapLayerTile? highGround = null)
    {
        const int stride = WorldMapCompositor.PaintedSide * 4;
        var pixels = new byte[WorldMapCompositor.PaintedSide * stride];
        WorldMapCompositor.Paint(
            land, highGround ?? MapLayerTile.Empty, MapLayerTile.Empty, MapLayerTile.Empty, road, PlainPaper, pixels, stride, 0, 0);
        return pixels;
    }

    private static MapLayerTile Full(byte value) => new([value], 1);

    [Fact]
    public void SeaCoversWhatIsBelowIt()
    {
        var land = Paint(Full(255), MapLayerTile.Empty);
        var road = Paint(Full(255), Full(255));
        var sea = Paint(Full(0), Full(255));

        Assert.True(land[0] > 150 && land[2] > 150);
        Assert.True(road[0] > road[2] + 20, "A road is warmer than the ground.");
        Assert.True(sea[2] > sea[0] + 30, "The sea is blue, over a road too.");
        Assert.Equal(255, land[3]);
    }

    [Fact]
    public void HighGroundIsLighterAndOnlyOnLand()
    {
        var low = Paint(Full(255), MapLayerTile.Empty);
        var high = Paint(Full(255), MapLayerTile.Empty, Full(255));

        Assert.True(high[0] > low[0] + 5);
        Assert.Equal(Paint(Full(0), MapLayerTile.Empty), Paint(Full(0), MapLayerTile.Empty, Full(255)));
    }

    /// <summary>A tile without an edge ships small; it must fill the same area as a full one.</summary>
    [Fact]
    public void ASmallTilePaintsLikeAFullOne()
    {
        const int side = WorldMapCompositor.TileSide;
        var full = new MapLayerTile(Enumerable.Repeat((byte)255, side * side).ToArray(), side);

        Assert.Equal(Paint(full, MapLayerTile.Empty), Paint(new MapLayerTile(Enumerable.Repeat((byte)255, 64).ToArray(), 8), MapLayerTile.Empty));
    }

    [Fact]
    public void EachTexelKeepsItsPlace()
    {
        const int side = WorldMapCompositor.TileSide;
        var values = new byte[side * side];
        for (var y = 0; y < side / 2; y++)
        {
            values.AsSpan((y * side) + (side / 2), side / 2).Fill(255);
        }

        var pixels = Paint(new MapLayerTile(values, side), MapLayerTile.Empty);

        bool IsLand(int x, int y) => pixels[((y * WorldMapCompositor.PaintedSide) + x) * 4] > 150;
        Assert.True(IsLand(200, 50));
        Assert.False(IsLand(50, 50));
        Assert.False(IsLand(200, 200));
    }

    // ── A view at any scale ──────────────────────────────────────────

    /// <summary>Land from texel column 9 on, with the edge half way before it.</summary>
    private static readonly MapField Shore = new(
        [.. Enumerable.Range(0, 16 * 16).Select(i => (byte)((i % 16) < 9 ? 118 : 137))], 0, 0, 16, 16);

    private static readonly MapField NoLayer = new(new byte[16 * 16], 0, 0, 16, 16);

    private static byte[] View(int width, int height, long left, long top, double scale)
    {
        var rgba = new byte[width * height * 4];
        WorldMapCompositor.PaintView(Shore, NoLayer, NoLayer, NoLayer, NoLayer,
            PlainPaper, rgba, width, height, left, top, scale, TestContext.Current.CancellationToken);
        return rgba;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(12)]
    public void AView_KeepsItsEdgeSharpAndInPlace(int scale)
    {
        var side = 16 * scale;
        var row = View(side, 1, 0, side / 2, scale).Chunk(4).Select(p => p[0]).ToArray();

        var edge = Array.FindIndex(row, red => red > 128);
        Assert.InRange(edge, (9 * scale) - 1, (9 * scale) + 1);
        // An enlarged picture would blur the edge over as many pixels as the scale.
        Assert.InRange(row.Count(red => red > row[0] + 3 && red < row[^1] - 3), 0, Math.Max(2, scale / 2));
    }

    [Fact]
    public void AView_ShowsTheSamePixelsAsALargerOne()
    {
        var whole = View(64, 64, 0, 0, 4);
        var part = View(20, 10, 25, 30, 4);

        for (var y = 0; y < 10; y++)
        {
            Assert.Equal(whole.AsSpan((((30 + y) * 64) + 25) * 4, 80), part.AsSpan(y * 80, 80));
        }
    }

    // ── Transform ────────────────────────────────────────────────────

    [Fact]
    public void GameMap_CoversTheLayersWorldExtent()
    {
        var game = WorldMapAffine.Game;

        var (left, top) = game.PixelToWorld(0, 0);
        var (right, bottom) = game.PixelToWorld(game.ReferenceWidth, game.ReferenceHeight);

        Assert.Equal(-19456, left, 3);
        Assert.Equal(8192, top, 3);
        Assert.Equal(11264, right, 3);
        Assert.Equal(-22528, bottom, 3);
    }
}
