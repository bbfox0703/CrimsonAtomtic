using System.Runtime.InteropServices;
using CrimsonAtomtic.RustInterop;
using SkiaSharp;

namespace CrimsonAtomtic.Ui.Services;

/// <summary>
/// Draws any part of the game's map at any scale, from the installed game's
/// layers. One view is drawn at a time.
/// </summary>
public sealed class GameMapRenderer : IDisposable
{
    /// <summary>Texels along one side of the map.</summary>
    public const int MapSide = GameMapBuilder.TilesPerSide * WorldMapCompositor.TileSide;

    // A full tile takes 256 KB, so about 80 MB. One view can need more.
    private const int MaxTiles = 320;

    private static readonly string[] Layers =
    [
        GameMapBuilder.LandLayer, GameMapBuilder.HighGroundLayer, GameMapBuilder.MountainLayer,
        GameMapBuilder.PathLayer, GameMapBuilder.RoadLayer,
    ];

    private readonly object _gate = new();
    private readonly IPazExtractor _paz;
    private readonly string _pamt;
    private readonly float[] _paper;
    private readonly GameMapPlaces? _places;

    // Newest use last.
    private readonly LinkedList<(int Key, MapLayerTile Tile)> _recent = new();
    private readonly Dictionary<int, LinkedListNode<(int Key, MapLayerTile Tile)>> _tiles = [];
    private bool _disposed;

    private GameMapRenderer(IPazExtractor paz, string pamt, float[] paper, GameMapPlaces? places)
    {
        _paz = paz;
        _pamt = pamt;
        _paper = paper;
        _places = places;
    }

    /// <summary>A renderer for the installed game, or null without one. Reads files.</summary>
    /// <exception cref="CrimsonSaveException">The map's textures could not be read.</exception>
    public static GameMapRenderer? Open(LocalizationProvider localization)
    {
        ArgumentNullException.ThrowIfNull(localization);
        if (localization.GameRoot is not { Length: > 0 } root)
        {
            return null;
        }
        var pamt = GameMapBuilder.Pamt(root, GameMapBuilder.UiGroup);
        if (!File.Exists(pamt))
        {
            return null;
        }
        var paper = GameMapBuilder.ReadPaper(localization.Paz, root);
        GameMapPlaces? places = null;
        try
        {
            places = GameMapPlaces.Read(localization, root, GameDataLayout.DlcNames(root));
        }
        catch (Exception ex) when (ex is CrimsonSaveException or IOException or InvalidDataException)
        {
            AppLog.Write(GameMapBuilder.LogCategory, $"The enlarged map is drawn without places: {ex}");
        }
        return new GameMapRenderer(localization.Paz, pamt, paper, places);
    }

    /// <summary>
    /// Draw <paramref name="width"/> by <paramref name="height"/> pixels at
    /// <paramref name="scale"/> pixels per texel, as RGBA. The corner is given
    /// in pixels of the whole map at that scale.
    /// </summary>
    /// <exception cref="CrimsonSaveException">A map layer could not be read.</exception>
    /// <exception cref="InvalidDataException">A map layer has an unknown format.</exception>
    public byte[] Render(long left, long top, int width, int height, double scale, CancellationToken cancel = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(scale);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            // One texel around the view, for the blend between texels.
            var x0 = Math.Clamp((int)Math.Floor(left / scale) - 1, 0, MapSide - 1);
            var y0 = Math.Clamp((int)Math.Floor(top / scale) - 1, 0, MapSide - 1);
            var x1 = Math.Clamp((int)Math.Ceiling((left + width) / scale) + 1, x0, MapSide - 1);
            var y1 = Math.Clamp((int)Math.Ceiling((top + height) / scale) + 1, y0, MapSide - 1);
            var fields = Cut(x0, y0, x1 - x0 + 1, y1 - y0 + 1, cancel);
            var pixels = new byte[width * height * 4];
            WorldMapCompositor.PaintView(
                fields[0], fields[1], fields[2], fields[3], fields[4],
                _paper, pixels, width, height, left, top, scale, cancel);
            if (_places is not null)
            {
                var pinned = GCHandle.Alloc(pixels, GCHandleType.Pinned);
                try
                {
                    using var picture = new SKBitmap();
                    picture.InstallPixels(
                        new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque),
                        pinned.AddrOfPinnedObject(), width * 4);
                    using var canvas = new SKCanvas(picture);
                    _places.Draw(canvas, left, top, scale, width, height, cancel);
                }
                finally
                {
                    pinned.Free();
                }
            }
            return pixels;
        }
    }

    /// <summary>Waits for a view being drawn.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _places?.Dispose();
            _tiles.Clear();
            _recent.Clear();
        }
    }

    private MapField[] Cut(int left, int top, int width, int height, CancellationToken cancel)
    {
        const int side = WorldMapCompositor.TileSide;
        var fields = Layers.Select(_ => new MapField(new byte[width * height], left, top, width, height)).ToArray();
        var wanted = new List<(int Layer, int Column, int Row)>();
        for (var layer = 0; layer < Layers.Length; layer++)
        {
            for (var row = top / side; row <= (top + height - 1) / side; row++)
            {
                for (var column = left / side; column <= (left + width - 1) / side; column++)
                {
                    wanted.Add((layer, column, row));
                }
            }
        }
        var read = new MapLayerTile?[wanted.Count];
        var missing = new List<int>();
        for (var i = 0; i < read.Length; i++)
        {
            if (_tiles.TryGetValue(Key(wanted[i]), out var node))
            {
                read[i] = node.Value.Tile;
                _recent.Remove(node);
                _recent.AddLast(node);
            }
            else
            {
                missing.Add(i);
            }
        }
        try
        {
            Parallel.ForEach(missing, new ParallelOptions { CancellationToken = cancel }, i =>
                read[i] = GameMapBuilder.ReadLayer(_paz, _pamt, Layers[wanted[i].Layer], wanted[i].Column, wanted[i].Row));
        }
        catch (AggregateException ex) when (ex.InnerException is { } first)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(first).Throw();
        }
        finally
        {
            // A view given up halfway leaves its tiles to the next one.
            foreach (var i in missing)
            {
                if (read[i] is { } tile)
                {
                    _tiles[Key(wanted[i])] = _recent.AddLast((Key(wanted[i]), tile));
                }
            }
            while (_recent.Count > Math.Max(MaxTiles, wanted.Count))
            {
                _tiles.Remove(_recent.First!.Value.Key);
                _recent.RemoveFirst();
            }
        }
        for (var i = 0; i < read.Length; i++)
        {
            Copy(read[i]!.Value, wanted[i].Column * side, wanted[i].Row * side, fields[wanted[i].Layer]);
        }
        return fields;
    }

    private static int Key((int Layer, int Column, int Row) tile) =>
        (((tile.Layer * GameMapBuilder.TilesPerSide) + tile.Row) * GameMapBuilder.TilesPerSide) + tile.Column;

    /// <summary>Copy the part of a tile that lies in the field.</summary>
    private static void Copy(MapLayerTile tile, int tileLeft, int tileTop, MapField field)
    {
        const int side = WorldMapCompositor.TileSide;
        var from = Math.Max(tileLeft, field.Left);
        var to = Math.Min(tileLeft + side, field.Left + field.Width);
        for (var y = Math.Max(tileTop, field.Top); y < Math.Min(tileTop + side, field.Top + field.Height); y++)
        {
            var row = field.Values.AsSpan(((y - field.Top) * field.Width) + from - field.Left, to - from);
            var tileRow = (y - tileTop) * tile.Side / side * tile.Side;
            if (tile.Side == side)
            {
                tile.Values.AsSpan(tileRow + from - tileLeft, row.Length).CopyTo(row);
                continue;
            }
            for (var x = 0; x < row.Length; x++)
            {
                row[x] = tile.Values[tileRow + ((from - tileLeft + x) * tile.Side / side)];
            }
        }
    }
}
