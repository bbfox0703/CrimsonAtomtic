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
/// A rectangle of one layer, cut out of its tiles. All layers of a view share
/// the same rectangle.
/// </summary>
/// <param name="Left">Texel column of the rectangle's first value.</param>
/// <param name="Top">Texel row of the rectangle's first value.</param>
public readonly record struct MapField(byte[] Values, int Left, int Top, int Width, int Height)
{
    /// <summary>
    /// The field between its texels, 0 to 1, at an offset from the
    /// rectangle's corner. Past the rectangle its rim goes on.
    /// </summary>
    public float At(float x, float y)
    {
        x = Math.Clamp(x, 0, Width - 1);
        y = Math.Clamp(y, 0, Height - 1);
        var (x0, y0) = ((int)x, (int)y);
        var (x1, y1) = (Math.Min(x0 + 1, Width - 1), Math.Min(y0 + 1, Height - 1));
        var (fx, fy) = (x - x0, y - y0);
        var upper = Values[(y0 * Width) + x0] * (1 - fx) + (Values[(y0 * Width) + x1] * fx);
        var lower = Values[(y1 * Width) + x0] * (1 - fx) + (Values[(y1 * Width) + x1] * fx);
        return ((upper * (1 - fy)) + (lower * fy)) / 255f;
    }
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
    private const float StrokeEdge = 0.4965f;
    private const float StrokeSharpness = 130;
    private const float ShapeEdge = 0.5f;

    // About one texel from clear to opaque.
    private const float ShapeSharpness = 60;

    // Past this the 256 steps of a field show as stairs along its edge.
    private const float LargestShapeSharpness = 300;

    private static readonly float[] MountainCover = Table(s => Cover(s, StrokeEdge, StrokeSharpness));
    private static readonly float[] ShapeCover = Table(s => Cover(s, ShapeEdge, ShapeSharpness));

    /// <summary>How opaque a layer is at a field value: full inside, none outside.</summary>
    private static float Cover(float value, float edge, float sharpness) =>
        Math.Clamp(((value - edge) * sharpness) + 0.5f, 0, 1);

    /// <summary>The colour of a spot, from how much of it each layer covers.</summary>
    private static Ink Stack(float land, float highGround, float mountain, float path, float road)
    {
        var ink = Mix(LowGround, HighGround, highGround);
        ink = Mix(ink, Mountain, mountain);
        ink = Mix(ink, Path, path);
        ink = Mix(ink, Road, road);
        return Mix(Sea, ink, land);
    }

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
                        var ink = Stack(
                            ShapeCover[Sample(land, sx, sy)],
                            ShapeCover[Sample(highGround, sx, sy)],
                            MountainCover[Sample(mountain, sx, sy)],
                            ShapeCover[Sample(path, sx, sy)],
                            ShapeCover[Sample(road, sx, sy)]);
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

    /// <summary>
    /// Paint one view of the map at any scale. Edges are recomputed for the
    /// scale, so they stay sharp however far the view is enlarged.
    /// </summary>
    /// <param name="left">The view's corner, in pixels of the whole map at <paramref name="scale"/>.</param>
    /// <param name="scale">Pixels per texel.</param>
    public static void PaintView(
        MapField land, MapField highGround, MapField mountain, MapField path, MapField road,
        float[] paper, byte[] rgba, int width, int height, long left, long top, double scale, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(paper);
        ArgumentNullException.ThrowIfNull(rgba);
        var sharpness = (float)Math.Clamp(ShapeSharpness * scale, ShapeSharpness, LargestShapeSharpness);
        float Shape(in MapField field, float x, float y) => Cover(field.At(x, y), ShapeEdge, sharpness);
        Parallel.For(0, height, new ParallelOptions { CancellationToken = cancel }, y =>
        {
            var at = y * width * 4;
            var texelY = ((top + y + 0.5) / scale) - 0.5;
            // The paper keeps its grain on screen and moves with the map.
            var paperRow = (int)((top + y) & (TileSide - 1)) * TileSide;
            for (var x = 0; x < width; x++, at += 4)
            {
                var texelX = ((left + x + 0.5) / scale) - 0.5;
                var fx = (float)(texelX - land.Left);
                var fy = (float)(texelY - land.Top);
                var ink = Stack(
                    Shape(land, fx, fy), Shape(highGround, fx, fy),
                    Cover(mountain.At(fx, fy), StrokeEdge, StrokeSharpness),
                    Shape(path, fx, fy), Shape(road, fx, fy));
                var light = 1 + ((paper[paperRow + (int)((left + x) & (TileSide - 1))] - 1) * PaperStrength);
                rgba[at] = (byte)Math.Clamp(ink.R * light, 0, 255);
                rgba[at + 1] = (byte)Math.Clamp(ink.G * light, 0, 255);
                rgba[at + 2] = (byte)Math.Clamp(ink.B * light, 0, 255);
                rgba[at + 3] = 255;
            }
        });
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
