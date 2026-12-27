namespace CrimsonAtomtic.Ui.Services;

/// <summary>
/// One 8-bit distance-field tile of a map layer. A tile without any edge
/// ships as a small one, so <see cref="Side"/> can be less than
/// <see cref="WorldMapCompositor.TileSide"/>.
/// </summary>
public readonly record struct MapLayerTile(byte[] Values, int Side)
{
    /// <summary>A layer with nothing on this tile.</summary>
    public static MapLayerTile Empty { get; } = new([0], 1);
}

/// <summary>
/// Paints one tile of the world map from the layers the game's map screen
/// stacks: low and high ground, mountain strokes, paths and wagon roads, with
/// the sea around the land. Each layer is a distance field: 0.5 is the shape's edge and higher is inside.
/// </summary>
public static class WorldMapCompositor
{
    /// <summary>Edge of a full layer tile, in texels.</summary>
    public const int TileSide = 512;

    /// <summary>Texels averaged into one output pixel, per axis.</summary>
    public const int Reduction = 2;

    /// <summary>Edge of a painted tile, in pixels.</summary>
    public const int PaintedSide = TileSide / Reduction;

    private readonly record struct Ink(float R, float G, float B);

    // Measured on an explored map on screen. The game's own tints pass through
    // a shader that also reads the fog, so they are not usable as they stand.
    private static readonly Ink LowGround = new(195, 194, 191);
    private static readonly Ink HighGround = new(205, 204, 200);
    private static readonly Ink Sea = new(62, 103, 118);
    private static readonly Ink Mountain = new(172, 176, 166);
    private static readonly Ink Path = new(168, 167, 165);
    private static readonly Ink Road = new(169, 155, 132);

    private const float PaperStrength = 0.35f;

    // Strokes of the mountain layer barely reach the edge value, so their
    // edge lies a little lower and is sharper than the other layers'.
    private static readonly float[] MountainCover = Cover(0.4965f, 130);
    private static readonly float[] ShapeCover = Cover(0.5f, 60);

    /// <summary>How opaque a layer is at each field value: full inside, none outside.</summary>
    private static float[] Cover(float edge, float sharpness) =>
        Table(s => Math.Clamp(((s - edge) * sharpness) + 0.5f, 0, 1));

    private static float[] Table(Func<float, float> cover)
    {
        var table = new float[256];
        for (var i = 0; i < table.Length; i++)
        {
            table[i] = cover(i / 255f);
        }
        return table;
    }

    /// <summary>
    /// Paint a tile into <paramref name="rgba"/> at pixel
    /// (<paramref name="left"/>, <paramref name="top"/>).
    /// </summary>
    /// <param name="paper">
    /// Brightness of the paper texture, <see cref="TileSide"/> squared, with a mean of 1.
    /// </param>
    /// <param name="stride">Bytes per row of <paramref name="rgba"/>.</param>
    public static void Paint(
        MapLayerTile land, MapLayerTile highGround, MapLayerTile mountain, MapLayerTile path, MapLayerTile road,
        float[] paper, byte[] rgba, int stride, int left, int top)
    {
        ArgumentNullException.ThrowIfNull(paper);
        ArgumentNullException.ThrowIfNull(rgba);
        for (var y = 0; y < PaintedSide; y++)
        {
            var at = ((top + y) * stride) + (left * 4);
            for (var x = 0; x < PaintedSide; x++, at += 4)
            {
                float r = 0, g = 0, b = 0;
                for (var sy = y * Reduction; sy < (y + 1) * Reduction; sy++)
                {
                    for (var sx = x * Reduction; sx < (x + 1) * Reduction; sx++)
                    {
                        var ink = Mix(LowGround, HighGround, ShapeCover[Sample(highGround, sx, sy)]);
                        ink = Mix(ink, Mountain, MountainCover[Sample(mountain, sx, sy)]);
                        ink = Mix(ink, Path, ShapeCover[Sample(path, sx, sy)]);
                        ink = Mix(ink, Road, ShapeCover[Sample(road, sx, sy)]);
                        ink = Mix(Sea, ink, ShapeCover[Sample(land, sx, sy)]);
                        var light = 1 + ((paper[(sy * TileSide) + sx] - 1) * PaperStrength);
                        r += ink.R * light;
                        g += ink.G * light;
                        b += ink.B * light;
                    }
                }
                rgba[at] = ToByte(r);
                rgba[at + 1] = ToByte(g);
                rgba[at + 2] = ToByte(b);
                rgba[at + 3] = 255;
            }
        }
    }

    private static byte Sample(MapLayerTile tile, int x, int y) =>
        tile.Side == TileSide
            ? tile.Values[(y * TileSide) + x]
            : tile.Values[(y * tile.Side / TileSide * tile.Side) + (x * tile.Side / TileSide)];

    private static Ink Mix(Ink under, Ink over, float cover) => cover <= 0
        ? under
        : new(under.R + ((over.R - under.R) * cover),
              under.G + ((over.G - under.G) * cover),
              under.B + ((over.B - under.B) * cover));

    private static byte ToByte(float sum) =>
        (byte)Math.Clamp(sum / (Reduction * Reduction), 0, 255);
}
