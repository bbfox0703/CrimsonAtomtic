using System.Globalization;
using System.Text.RegularExpressions;

namespace CrimsonAtomtic.Ui.Services;

/// <summary>
/// How the game's map screen places an image: its size in map-layer pixels
/// (0 when the image's own size counts), the offset of its corner from the
/// place as a fraction of that size, a scale, and the image a style brings
/// itself.
/// </summary>
public readonly record struct MapIconStyle(
    double Width, double Height, double OffsetX, double OffsetY, double Scale, string? Image);

/// <summary>
/// Reads the placement styles from the map screen's <c>worldmapicon.css</c>,
/// so that sizes and anchors follow the installed game version.
/// </summary>
public static partial class WorldMapStyleSheet
{
    [GeneratedRegex(@"\.(WorldmapIcon_(?:Setting_Faction|RegionTitle)_\w+)\s*\{([^}]*)\}")]
    private static partial Regex Rule();

    [GeneratedRegex(@"(?<![\w-])(width|height|translate-x|translate-y|scale-x):\s*(-?[\d.]+)")]
    private static partial Regex Number();

    [GeneratedRegex(@"translate\(\s*(-?[\d.]+)%\s*,\s*(-?[\d.]+)%")]
    private static partial Regex Translate();

    [GeneratedRegex(@"textureid\((\w+)\)")]
    private static partial Regex Texture();

    public static IReadOnlyDictionary<string, MapIconStyle> Parse(string css)
    {
        ArgumentNullException.ThrowIfNull(css);
        var styles = new Dictionary<string, MapIconStyle>(StringComparer.Ordinal);
        foreach (Match rule in Rule().Matches(css))
        {
            var text = rule.Groups[2].Value;
            double width = 0, height = 0, x = -50, y = -50, scale = 1;
            foreach (Match number in Number().Matches(text))
            {
                var value = Double(number.Groups[2]);
                switch (number.Groups[1].Value)
                {
                    case "width": width = value; break;
                    case "height": height = value; break;
                    case "translate-x": x = value; break;
                    case "translate-y": y = value; break;
                    default: scale = value; break;
                }
            }
            if (Translate().Match(text) is { Success: true } move)
            {
                (x, y) = (Double(move.Groups[1]), Double(move.Groups[2]));
            }
            var texture = Texture().Match(text);
            styles.TryAdd(rule.Groups[1].Value, new MapIconStyle(
                width, height, x / 100, y / 100, scale,
                texture.Success ? texture.Groups[1].Value : null));
        }
        return styles;
    }

    private static double Double(Group group) =>
        double.TryParse(group.ValueSpan, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0;
}
