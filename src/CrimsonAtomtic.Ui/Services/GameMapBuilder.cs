using System.Runtime.InteropServices;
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
    internal const string LogCategory = "worldmap";

    // Bump when the drawing changes, so that a cached picture is made again.
    private const string Format = "map-1";

    internal const string UiGroup = "0012";
    private const string LayerDirectory = "ui/texture/image/worldmap";
    private const string PaperDirectory = "ui/texture";
    private const string PaperFile = "cd_worldmap_paper_pattern.dds";
    internal const string LandLayer = "land";
    internal const string HighGroundLayer = "land_2";
    internal const string MountainLayer = "mountain";
    internal const string PathLayer = "road";
    internal const string RoadLayer = "road_wagon";

    internal const int TilesPerSide = 25;
    private const int DdsHeaderSize = 128;
    private const int JpegQuality = 90;

    private const double PixelsPerTexel = 1.0 / WorldMapCompositor.Reduction;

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

    internal static string Pamt(string root, string group) => Path.Combine(root, group, "0.pamt");

    // ── Layers ───────────────────────────────────────────────────────

    private static void PaintLayers(
        IPazExtractor paz, string root, byte[] pixels, int stride, IProgress<double>? progress, CancellationToken cancel)
    {
        var pamt = Pamt(root, UiGroup);
        var paper = ReadPaper(paz, root);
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
                MapLayerTile Tile(string layer) => ReadLayer(paz, pamt, layer, column, row);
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

    internal static MapLayerTile ReadLayer(IPazExtractor paz, string pamt, string layer, int column, int row) =>
        ReadTile(paz.ExtractFile(pamt, LayerDirectory, $"cd_worldmap_{layer}_sdf_51200x51200_{column}_{row}.dds"));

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

    /// <summary>Brightness of the paper texture, a full tile's size, with a mean of 1.</summary>
    internal static float[] ReadPaper(IPazExtractor paz, string root)
    {
        var (rgba, width, height) = IconImageEncoder.DecodeDdsToRgba(
            paz.ExtractFile(Pamt(root, UiGroup), PaperDirectory, PaperFile));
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

    /// <summary>
    /// Draw the places, or leave the plain map when their table does
    /// not read: the ground and the paths alone still place a marker.
    /// </summary>
    private static bool TryDrawPlaces(
        LocalizationProvider localization, string root, IReadOnlyList<string> dlc, SKBitmap picture, CancellationToken cancel)
    {
        try
        {
            using var places = GameMapPlaces.Read(localization, root, dlc);
            using var canvas = new SKCanvas(picture);
            places.Draw(canvas, 0, 0, PixelsPerTexel, Side, Side, cancel);
            return true;
        }
        catch (Exception ex) when (ex is CrimsonSaveException or IOException or InvalidDataException)
        {
            AppLog.Write(LogCategory, $"The map is drawn without places: {ex}");
            return false;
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
