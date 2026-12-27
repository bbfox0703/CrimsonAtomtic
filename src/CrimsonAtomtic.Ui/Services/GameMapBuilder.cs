using System.Runtime.InteropServices;
using System.Text;
using CrimsonAtomtic.RustInterop;
using SkiaSharp;

namespace CrimsonAtomtic.Ui.Services;

/// <summary>
/// Builds the World Map's picture from the installed game: the map layers
/// painted by <see cref="WorldMapCompositor"/>, with the towns, strongholds
/// and region titles the game's own map shows. The picture is cached and made
/// again when the game version or the installed DLC changes. Its transform is
/// <see cref="WorldMapAffine.Game"/>.
/// </summary>
public static class GameMapBuilder
{
    public const string SubdirectoryName = "WorldMapCache";

    /// <summary>Edge of the finished picture, in pixels.</summary>
    public const int Side = TilesPerSide * WorldMapCompositor.PaintedSide;

    private const string FileName = "worldmap.jpg";
    private const string LogCategory = "worldmap";

    // Bump when the drawing changes, so that a cached picture is made again.
    private const string Format = "map-1";

    private const string UiGroup = "0012";
    private const string LayerDirectory = "ui/texture/image/worldmap";
    private const string TitleDirectory = "ui/texture/image/worldmapregiontitle";
    private const string PlaceImageDirectory = "ui/texture/image/knowledgeimage";
    private const string PaperDirectory = "ui/texture";
    private const string PaperFile = "cd_worldmap_paper_pattern.dds";
    private const string StyleSheetDirectory = "ui/xml/gamemain/template";
    private const string StyleSheetFile = "worldmapicon.css";

    private const string LandLayer = "land";
    private const string HighGroundLayer = "land_2";
    private const string MountainLayer = "mountain";
    private const string PathLayer = "road";
    private const string RoadLayer = "road_wagon";

    private const string TownStyle = "WorldmapIcon_Setting_Faction_Town(";
    private const string NodeStyle = "WorldmapIcon_Setting_Faction(";
    private const string TitleStyle = "WorldmapIcon_RegionTitle(";
    private const string SeaSuffix = " Sea";

    // The Abyss is a map of its own over the same coordinates.
    private const string AbyssMark = "Abyss";

    private const int TilesPerSide = 25;
    private const int DdsHeaderSize = 128;
    private const int JpegQuality = 90;

    // Town plans keep the size of the ground they cover. Stronghold icons and
    // titles keep a readable size instead, as the game's do at every zoom.
    private const double PixelsPerTexel = 1.0 / WorldMapCompositor.Reduction;
    private const double NodeScale = 0.72;
    private const double SmallestTitleScale = 0.5;

    // A title texture is four times the size its style draws it at.
    private const double TitleTextureScale = 4;

    private static readonly SKColor TitleInk = new(52, 84, 84, 225);
    private static readonly SKColor SeaTitleInk = new(205, 214, 216, 200);
    private static readonly SKSamplingOptions Smooth = new(SKFilterMode.Linear, SKMipmapMode.Linear);

    public static string ResolveRoot(string localAppDataDirectory) =>
        Path.Combine(localAppDataDirectory, SubdirectoryName);

    /// <summary>The cached picture, whichever game version it is from, or null.</summary>
    public static string? Cached(string cacheDirectory)
    {
        var path = Path.Combine(cacheDirectory, FileName);
        return File.Exists(path) ? path : null;
    }

    /// <summary>
    /// The path of an up-to-date picture, built now if there is none. Without
    /// a game install it is the cached picture, or null.
    /// </summary>
    /// <param name="progress">Share of the work done, 0 to 1.</param>
    /// <exception cref="CrimsonSaveException">A map layer could not be read.</exception>
    /// <exception cref="InvalidDataException">A map layer has an unknown format.</exception>
    public static async Task<string?> EnsureAsync(
        LocalizationProvider localization,
        string cacheDirectory,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(localization);
        ArgumentException.ThrowIfNullOrEmpty(cacheDirectory);
        return await Task.Run(
            () => Ensure(localization, cacheDirectory, progress, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    private static string? Ensure(
        LocalizationProvider localization, string cacheDirectory, IProgress<double>? progress, CancellationToken cancel)
    {
        var cached = Cached(cacheDirectory);
        if (localization.GameRoot is not { Length: > 0 } root || !File.Exists(Pamt(root, UiGroup)))
        {
            return cached;
        }
        var dlc = GameDataLayout.DlcNames(root);
        var stamp = localization.AssetCacheStamp is { } version
            ? $"{Format} {version} {string.Join(' ', dlc)}".TrimEnd()
            : null;
        if (cached is not null && CacheStamp.IsCurrent(cacheDirectory, stamp))
        {
            return cached;
        }

        var stride = Side * 4;
        var pixels = new byte[Side * stride];
        PaintLayers(localization.Paz, root, pixels, stride, progress, cancel);
        var pinned = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            using var picture = new SKBitmap();
            var info = new SKImageInfo(Side, Side, SKColorType.Rgba8888, SKAlphaType.Opaque);
            picture.InstallPixels(info, pinned.AddrOfPinnedObject(), stride);
            var complete = TryDrawPlaces(localization, root, dlc, picture, cancel);
            cancel.ThrowIfCancellationRequested();
            var target = Path.Combine(cacheDirectory, FileName);
            Save(picture, cacheDirectory, target);
            if (complete)
            {
                CacheStamp.Write(cacheDirectory, stamp);
            }
            return target;
        }
        finally
        {
            pinned.Free();
        }
    }

    private static string Pamt(string root, string group) => Path.Combine(root, group, "0.pamt");

    // ── Layers ───────────────────────────────────────────────────────

    private static void PaintLayers(
        IPazExtractor paz, string root, byte[] pixels, int stride, IProgress<double>? progress, CancellationToken cancel)
    {
        var pamt = Pamt(root, UiGroup);
        var paper = ReadPaper(paz.ExtractFile(pamt, PaperDirectory, PaperFile));
        var done = 0;
        var options = new ParallelOptions
        {
            CancellationToken = cancel,
            // Leave a core for the window that waits for this.
            MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1),
        };
        try
        {
            Parallel.For(0, TilesPerSide * TilesPerSide, options, i =>
            {
                var (row, column) = Math.DivRem(i, TilesPerSide);
                MapLayerTile Tile(string layer) => ReadTile(paz.ExtractFile(
                    pamt, LayerDirectory, $"cd_worldmap_{layer}_sdf_51200x51200_{column}_{row}.dds"));
                WorldMapCompositor.Paint(
                    Tile(LandLayer), Tile(HighGroundLayer), Tile(MountainLayer), Tile(PathLayer), Tile(RoadLayer),
                    paper, pixels, stride,
                    column * WorldMapCompositor.PaintedSide, row * WorldMapCompositor.PaintedSide);
                progress?.Report(Interlocked.Increment(ref done) / (double)(TilesPerSide * TilesPerSide));
            });
        }
        catch (AggregateException ex) when (ex.InnerException is { } first)
        {
            // Every tile fails for the same reason; callers handle that one.
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(first).Throw();
        }
    }

    /// <summary>The top mip level of an 8-bit, uncompressed DDS.</summary>
    internal static MapLayerTile ReadTile(ReadOnlySpan<byte> dds)
    {
        if (dds.Length < DdsHeaderSize || !dds.StartsWith("DDS "u8))
        {
            throw new InvalidDataException("A map layer tile is not a DDS file.");
        }
        var height = BitConverter.ToInt32(dds[12..]);
        var width = BitConverter.ToInt32(dds[16..]);
        var fourCc = BitConverter.ToInt32(dds[84..]);
        var bits = BitConverter.ToInt32(dds[88..]);
        if (fourCc != 0 || bits != 8 || width != height
            || width is < 1 or > WorldMapCompositor.TileSide
            || dds.Length - DdsHeaderSize < width * height)
        {
            throw new InvalidDataException($"A map layer tile has an unknown format ({width}×{height}, {bits} bits).");
        }
        return new MapLayerTile(dds.Slice(DdsHeaderSize, width * height).ToArray(), width);
    }

    private static float[] ReadPaper(byte[] dds)
    {
        var (rgba, width, height) = IconImageEncoder.DecodeDdsToRgba(dds);
        const int side = WorldMapCompositor.TileSide;
        if (width != side || height != side)
        {
            throw new InvalidDataException($"The map's paper texture is {width}×{height}.");
        }
        var paper = new float[side * side];
        double sum = 0;
        for (var i = 0; i < paper.Length; i++)
        {
            paper[i] = (rgba[i * 4] * 0.299f) + (rgba[(i * 4) + 1] * 0.587f) + (rgba[(i * 4) + 2] * 0.114f);
            sum += paper[i];
        }
        var mean = (float)Math.Max(sum / paper.Length, 1);
        for (var i = 0; i < paper.Length; i++)
        {
            paper[i] /= mean;
        }
        return paper;
    }

    // ── Places ───────────────────────────────────────────────────────

    private enum PlaceKind { Town, Node, Title }

    private readonly record struct Place(PlaceKind Kind, MapIconStyle Style, string Image, bool AtSea, float X, float Z);

    /// <summary>
    /// Draw the places, or leave the plain map when their table does
    /// not read: the ground and the paths alone still place a marker.
    /// </summary>
    private static bool TryDrawPlaces(
        LocalizationProvider localization, string root, IReadOnlyList<string> dlc, SKBitmap picture, CancellationToken cancel)
    {
        try
        {
            var places = ReadPlaces(localization, root, dlc);
            using var canvas = new SKCanvas(picture);
            using var images = new ImageSource(localization.Paz, root, dlc);
            foreach (var place in places)
            {
                cancel.ThrowIfCancellationRequested();
                Draw(canvas, images, place);
            }
            return true;
        }
        catch (Exception ex) when (ex is CrimsonSaveException or IOException or InvalidDataException)
        {
            AppLog.Write(LogCategory, $"The map is drawn without places: {ex}");
            return false;
        }
    }

    /// <summary>
    /// The places to draw, in drawing order: town plans, then strongholds from
    /// north to south so that a nearer one covers a farther one, then titles.
    /// </summary>
    private static List<Place> ReadPlaces(LocalizationProvider localization, string root, IReadOnlyList<string> dlc)
    {
        var paz = localization.Paz;
        var styles = WorldMapStyleSheet.Parse(Encoding.UTF8.GetString(
            paz.ExtractFile(Pamt(root, UiGroup), StyleSheetDirectory, StyleSheetFile)));
        var basePamt = Pamt(root, GameDataLayout.GameDataGroup);
        var layout = GameDataLayout.Resolve(paz, basePamt);
        IReadOnlyList<MapTextureRow> Table(string pamt, string stem) => UiMapTextureTable.Parse(
            paz.ExtractFile(pamt, layout.BinDirectory, layout.Body(stem)),
            paz.ExtractFile(pamt, layout.BinDirectory, layout.Header(stem)));

        var rows = new List<MapTextureRow>(Table(basePamt, UiMapTextureTable.Stem));
        // A DLC repeats the base game's rows under the same names, with keys of its own.
        var names = rows.Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var name in dlc)
        {
            var pamt = Path.Combine(root, GameDataLayout.DlcDirectory, name, GameDataLayout.GameDataGroup, "0.pamt");
            rows.AddRange(Table(pamt, GameDataLayout.DlcTableStem(UiMapTextureTable.Stem, name))
                .Where(r => names.Add(r.Name)));
        }

        var places = new List<Place>();
        // A camp has one row per level, all at one spot.
        var taken = new HashSet<(int, int)>();
        foreach (var row in rows)
        {
            if (ToPlace(row, styles, localization.ResolveStringInfoHash) is { } place
                && (place.Kind != PlaceKind.Node || taken.Add(((int)MathF.Round(row.WorldX), (int)MathF.Round(row.WorldZ)))))
            {
                places.Add(place);
            }
        }
        return [.. places.OrderBy(p => p.Kind).ThenByDescending(p => p.Z)];
    }

    private static Place? ToPlace(
        MapTextureRow row, IReadOnlyDictionary<string, MapIconStyle> styles, Func<uint, string?> text)
    {
        if (text(row.StyleHash) is not { Length: > 0 } styleText || !styleText.EndsWith(')')
            || styleText.Contains(AbyssMark, StringComparison.Ordinal))
        {
            return null;
        }
        var (kind, prefix, css) =
            styleText.StartsWith(TownStyle, StringComparison.Ordinal) ? (PlaceKind.Town, TownStyle, NodeStyle)
            : styleText.StartsWith(NodeStyle, StringComparison.Ordinal) ? (PlaceKind.Node, NodeStyle, NodeStyle)
            : (PlaceKind.Title, TitleStyle, TitleStyle);
        if (!styleText.StartsWith(prefix, StringComparison.Ordinal)
            || (kind == PlaceKind.Title && row.Name.Contains(AbyssMark, StringComparison.Ordinal)))
        {
            return null;
        }
        var argument = styleText[prefix.Length..^1];
        var atSea = argument.EndsWith(SeaSuffix, StringComparison.Ordinal);
        if (atSea)
        {
            argument = argument[..^SeaSuffix.Length];
        }
        if (!styles.TryGetValue($"{css[..^1]}_{argument}", out var style))
        {
            return null;
        }
        if (kind == PlaceKind.Title)
        {
            var x = argument.IndexOf('x', StringComparison.Ordinal);
            if (x < 0 || !int.TryParse(argument.AsSpan(0, x), out var textureWidth))
            {
                return null;
            }
            style = style with { Width = textureWidth / TitleTextureScale };
        }
        var image = style.Image ?? text(row.ImageHash);
        return string.IsNullOrEmpty(image) || style.Width <= 0
            ? null
            : new Place(kind, style, image, atSea, row.WorldX, row.WorldZ);
    }

    private static void Draw(SKCanvas canvas, ImageSource images, Place place)
    {
        var (x, y) = WorldMapAffine.Game.WorldToDisplayPixel(place.X, place.Z, Side, Side);
        var directory = place.Kind == PlaceKind.Title ? TitleDirectory : PlaceImageDirectory;
        // Rows can name an image the game does not ship.
        if (images.Find(directory, place.Image) is not { } image)
        {
            return;
        }
        var style = place.Style;
        if (place.Kind == PlaceKind.Title)
        {
            var scale = Math.Max(style.Scale * PixelsPerTexel, SmallestTitleScale);
            DrawTitle(canvas, image, x, y, style.Width * scale, place.AtSea ? SeaTitleInk : TitleInk);
            return;
        }
        var size = place.Kind == PlaceKind.Town ? PixelsPerTexel : NodeScale;
        var (width, height) = (style.Width * size, style.Height * size);
        canvas.DrawImage(image, SKRect.Create(
            (float)(x + (width * style.OffsetX)), (float)(y + (height * style.OffsetY)), (float)width, (float)height), Smooth);
    }

    /// <summary>A title is a distance field: its edge is sharpened at the size it is drawn.</summary>
    private static void DrawTitle(SKCanvas canvas, SKImage field, double x, double y, double width, SKColor ink)
    {
        var w = Math.Max(1, (int)Math.Round(width));
        var h = Math.Max(1, (int)Math.Round(width * field.Height / field.Width));
        using var small = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Opaque));
        using (var pixels = small.PeekPixels())
        {
            if (!field.ScalePixels(pixels, Smooth))
            {
                return;
            }
        }
        using var mask = new SKBitmap(new SKImageInfo(w, h, SKColorType.Alpha8, SKAlphaType.Premul));
        var sharpness = Math.Max(10f, 40f * w / field.Width);
        var from = small.GetPixelSpan();
        var line = new byte[w];
        for (var row = 0; row < h; row++)
        {
            for (var column = 0; column < w; column++)
            {
                var inside = (from[(row * small.RowBytes) + (column * 4)] / 255f) - 0.5f;
                line[column] = (byte)(Math.Clamp((inside * sharpness) + 0.5f, 0, 1) * 255);
            }
            Marshal.Copy(line, 0, mask.GetPixels() + (row * mask.RowBytes), w);
        }
        using var paint = new SKPaint { Color = ink };
        canvas.DrawBitmap(mask, (float)Math.Round(x - (w / 2.0)), (float)Math.Round(y - (h / 2.0)), paint);
    }

    /// <summary>Decoded images by name, looked up in the base game and then in each DLC.</summary>
    private sealed class ImageSource(IPazExtractor paz, string root, IReadOnlyList<string> dlc) : IDisposable
    {
        private readonly Dictionary<string, SKImage?> _images = new(StringComparer.OrdinalIgnoreCase);

        private readonly string[] _pamts =
        [
            Pamt(root, UiGroup),
            .. dlc.Select(d => Path.Combine(root, GameDataLayout.DlcDirectory, d, UiGroup, "0.pamt")).Where(File.Exists),
        ];

        public SKImage? Find(string directory, string name)
        {
            if (!_images.TryGetValue(name, out var image))
            {
                _images[name] = image = Load(directory, name.ToLowerInvariant() + ".dds");
            }
            return image;
        }

        private SKImage? Load(string directory, string file)
        {
            foreach (var pamt in _pamts)
            {
                try
                {
                    var (rgba, width, height) = IconImageEncoder.DecodeDdsToRgba(paz.ExtractFile(pamt, directory, file));
                    return SKImage.FromPixelCopy(
                        new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul), rgba);
                }
                catch (CrimsonSaveException ex) when (ex.ErrorCode == CrimsonErrorCode.NotFound)
                {
                }
            }
            return null;
        }

        public void Dispose()
        {
            foreach (var image in _images.Values)
            {
                image?.Dispose();
            }
        }
    }

    // ── Cache file ───────────────────────────────────────────────────

    private static void Save(SKBitmap picture, string directory, string target)
    {
        Directory.CreateDirectory(directory);
        using var encoded = picture.Encode(SKEncodedImageFormat.Jpeg, JpegQuality)
            ?? throw new InvalidOperationException("The world map could not be encoded.");
        // Written under a temporary name and renamed, so a cut-short write is never taken for the map.
        var temp = $"{target}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var file = File.Create(temp))
            {
                encoded.SaveTo(file);
            }
            File.Move(temp, target, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temp); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }
}
