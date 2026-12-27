using System.Runtime.InteropServices;
using System.Text;
using CrimsonAtomtic.RustInterop;
using SkiaSharp;

namespace CrimsonAtomtic.Ui.Services;

/// <summary>
/// The towns, strongholds and region titles of the game's map, drawn over any
/// part of it at any scale. Not safe for use from several threads at once.
/// </summary>
internal sealed class GameMapPlaces : IDisposable
{
    private const string TitleDirectory = "ui/texture/image/worldmapregiontitle";
    private const string PlaceImageDirectory = "ui/texture/image/knowledgeimage";
    private const string StyleSheetDirectory = "ui/xml/gamemain/template";
    private const string StyleSheetFile = "worldmapicon.css";

    private const string TownStyle = "WorldmapIcon_Setting_Faction_Town(";
    private const string NodeStyle = "WorldmapIcon_Setting_Faction(";
    private const string TitleStyle = "WorldmapIcon_RegionTitle(";
    private const string SeaSuffix = " Sea";

    // The Abyss is a map of its own over the same coordinates.
    private const string AbyssMark = "Abyss";

    // A stronghold icon keeps this size, in pixels per style pixel, until its
    // own ground is larger on screen.
    private const double NodeScale = 1.44;
    private const double SmallestTitleScale = 1;

    // A title texture is four times the size its style draws it at.
    private const double TitleTextureScale = 4;

    private static readonly SKColor TitleInk = new(52, 84, 84, 225);
    private static readonly SKColor SeaTitleInk = new(205, 214, 216, 200);
    private static readonly SKSamplingOptions Shrink = new(SKFilterMode.Linear, SKMipmapMode.Linear);
    private static readonly SKSamplingOptions Enlarge = new(SKCubicResampler.Mitchell);

    private readonly List<Place> _places;
    private readonly ImageSource _images;

    private GameMapPlaces(List<Place> places, ImageSource images)
    {
        _places = places;
        _images = images;
    }

    /// <exception cref="CrimsonSaveException">A table could not be read.</exception>
    /// <exception cref="InvalidDataException">The places table has an unknown layout.</exception>
    public static GameMapPlaces Read(LocalizationProvider localization, string root, IReadOnlyList<string> dlc) =>
        new(ReadPlaces(localization, root, dlc), new ImageSource(localization.Paz, root, dlc));

    public void Dispose() => _images.Dispose();

    private enum PlaceKind { Town, Node, Title }

    private readonly record struct Place(PlaceKind Kind, MapIconStyle Style, string Image, bool AtSea, float X, float Z);

    /// <summary>
    /// The places to draw, in drawing order: town plans, then strongholds from
    /// north to south so that a nearer one covers a farther one, then titles.
    /// </summary>
    private static List<Place> ReadPlaces(LocalizationProvider localization, string root, IReadOnlyList<string> dlc)
    {
        var paz = localization.Paz;
        var styles = WorldMapStyleSheet.Parse(Encoding.UTF8.GetString(
            paz.ExtractFile(GameMapBuilder.Pamt(root, GameMapBuilder.UiGroup), StyleSheetDirectory, StyleSheetFile)));
        var basePamt = GameMapBuilder.Pamt(root, GameDataLayout.GameDataGroup);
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

    /// <summary>
    /// Draw the places of one view of the map: <paramref name="width"/> by
    /// <paramref name="height"/> pixels at <paramref name="scale"/> pixels per
    /// texel, whose corner is at pixel (<paramref name="left"/>,
    /// <paramref name="top"/>) of the whole map at that scale.
    /// </summary>
    public void Draw(
        SKCanvas canvas, double left, double top, double scale, int width, int height, CancellationToken cancel)
    {
        // Town plans cover their ground. The rest stays readable: it shrinks
        // with the map only when the map is smaller than its layers.
        var shrink = Math.Min(scale, 1);
        foreach (var place in _places)
        {
            cancel.ThrowIfCancellationRequested();
            var style = place.Style;
            var size = place.Kind switch
            {
                PlaceKind.Town => scale,
                PlaceKind.Node => Math.Max(NodeScale * shrink, scale),
                _ => Math.Max(style.Scale, SmallestTitleScale) * shrink,
            };
            var (texelX, texelY) = WorldMapAffine.Game.WorldToPixel(place.X, place.Z);
            var (x, y) = ((texelX * scale) - left, (texelY * scale) - top);
            // No place is taller than it is wide by more than two to one.
            var reach = style.Width * size * 2;
            if (x + reach < 0 || y + reach < 0 || x - reach > width || y - reach > height)
            {
                continue;
            }
            var directory = place.Kind == PlaceKind.Title ? TitleDirectory : PlaceImageDirectory;
            // Rows can name an image the game does not ship.
            if (_images.Find(directory, place.Image) is not { } image)
            {
                continue;
            }
            var (w, h) = (style.Width * size, style.Height * size);
            if (place.Kind == PlaceKind.Title)
            {
                DrawTitle(canvas, image, x, y, w, place.AtSea ? SeaTitleInk : TitleInk);
                continue;
            }
            canvas.DrawImage(image, SKRect.Create(
                (float)(x + (w * style.OffsetX)), (float)(y + (h * style.OffsetY)), (float)w, (float)h),
                w > image.Width ? Enlarge : Shrink);
        }
    }

    /// <summary>A title is a distance field: its edge is sharpened at the size it is drawn.</summary>
    private static void DrawTitle(SKCanvas canvas, SKImage field, double x, double y, double width, SKColor ink)
    {
        var w = Math.Max(1, (int)Math.Round(width));
        var h = Math.Max(1, (int)Math.Round(width * field.Height / field.Width));
        using var small = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Opaque));
        using (var pixels = small.PeekPixels())
        {
            if (!field.ScalePixels(pixels, w > field.Width ? Enlarge : Shrink))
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
            GameMapBuilder.Pamt(root, GameMapBuilder.UiGroup),
            .. dlc.Select(d => Path.Combine(root, GameDataLayout.DlcDirectory, d, GameMapBuilder.UiGroup, "0.pamt")).Where(File.Exists),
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
}
