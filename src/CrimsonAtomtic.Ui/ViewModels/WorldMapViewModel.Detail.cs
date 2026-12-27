using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.Ui.Services;

namespace CrimsonAtomtic.Ui.ViewModels;

/// <summary>
/// The sharp part of the game's map: what the window shows, drawn from the
/// game's layers for the current zoom and laid over the basemap. The basemap
/// shows through until it is ready and where it does not reach. A picked
/// picture has no such part.
/// </summary>
public sealed partial class WorldMapViewModel
{
    // Below this many pixels per texel the basemap is sharp enough.
    private const double SmallestDetailScale = 0.75;

    // As close as the game's own map goes.
    private const double LargestDetailScale = 12;

    // A picture without detail only blurs past this many screen pixels per pixel.
    private const double LargestPictureScale = 2;

    // Drawn past each side of the view, as a share of it, so that a short drag stays sharp.
    private const double Margin = 0.2;

    private const int Dpi = 96;

    /// <summary>A rectangle of the whole map, in pixels at a scale of so many pixels per texel.</summary>
    private readonly record struct DetailArea(double Scale, long Left, long Top, int Width, int Height)
    {
        public bool Covers(DetailArea other) =>
            Math.Abs(Scale - other.Scale) < 1e-9
            && Left <= other.Left && Top <= other.Top
            && Left + Width >= other.Left + other.Width && Top + Height >= other.Top + other.Height;
    }

    private GameMapRenderer? _renderer;
    private DetailArea _detailArea;
    private Rect _view;
    private double _screenScaling = 1;
    private bool _drawing;
    private DetailArea _drawingArea;
    private CancellationTokenSource? _drawingCancel;

    [ObservableProperty]
    private Bitmap? _detail;

    [ObservableProperty]
    private double _detailLeft;

    [ObservableProperty]
    private double _detailTop;

    [ObservableProperty]
    private double _detailWidth;

    [ObservableProperty]
    private double _detailHeight;

    /// <summary>How large <see cref="DisplaySide"/> can get before the map only blurs.</summary>
    /// <param name="screenScaling">Screen pixels per display unit.</param>
    public double LargestDisplaySide(double screenScaling)
    {
        if (_renderer is not null)
        {
            return GameMapRenderer.MapSide * LargestDetailScale / screenScaling;
        }
        return Basemap is { } map
            ? Math.Max(map.PixelSize.Width, map.PixelSize.Height) * LargestPictureScale / screenScaling
            : 0;
    }

    /// <summary>Tell which part of the display canvas the window shows, so that it can be drawn sharply.</summary>
    public void UpdateView(Rect view, double screenScaling)
    {
        _view = view;
        _screenScaling = screenScaling;
        RefreshDetail();
    }

    private async Task OpenRendererAsync(CancellationToken cancel)
    {
        CloseRenderer();
        GameMapRenderer? renderer;
        try
        {
            renderer = await Task.Run(() => GameMapRenderer.Open(_localization));
        }
        catch (Exception ex) when (ex is CrimsonSaveException or IOException or InvalidDataException or InvalidOperationException)
        {
            AppLog.Write(GameMapBuilder.LogCategory, $"The map cannot be drawn enlarged: {ex}");
            return;
        }
        if (cancel.IsCancellationRequested)
        {
            renderer?.Dispose();
            return;
        }
        _renderer = renderer;
        RefreshDetail();
    }

    private void CloseRenderer()
    {
        if (_renderer is { } renderer)
        {
            _renderer = null;
            _drawingCancel?.Cancel();
            // Closing waits for a view being drawn.
            Task.Run(renderer.Dispose).SafeFireAndForget();
        }
        ShowDetail(null, default);
    }

    private void RefreshDetail()
    {
        if (!_drawing)
        {
            DrawDetailAsync().SafeFireAndForget();
        }
        else if (Math.Abs(_drawingArea.Scale - DetailScale) > 1e-9)
        {
            // A drag lets the drawing finish, so that a long one still sharpens on the way.
            _drawingCancel?.Cancel();
        }
    }

    /// <summary>Screen pixels per texel.</summary>
    private double DetailScale => DisplaySide * _screenScaling / GameMapRenderer.MapSide;

    /// <summary>Draw what the window shows, again and again until it has not moved on meanwhile.</summary>
    private async Task DrawDetailAsync()
    {
        _drawing = true;
        try
        {
            while (_renderer is { } renderer && WantedDetail() is { } area)
            {
                using var cancel = new CancellationTokenSource();
                (_drawingArea, _drawingCancel) = (area, cancel);
                Bitmap bitmap;
                try
                {
                    bitmap = await Task.Run(() => Draw(renderer, area, cancel.Token));
                }
                catch (OperationCanceledException)
                {
                    continue;
                }
                catch (Exception ex) when (ex is CrimsonSaveException or IOException or InvalidDataException or InvalidOperationException)
                {
                    if (renderer == _renderer)
                    {
                        AppLog.Write(GameMapBuilder.LogCategory, $"The enlarged map could not be drawn: {ex}");
                        CloseRenderer();
                    }
                    continue;
                }
                if (renderer == _renderer)
                {
                    ShowDetail(bitmap, area);
                }
                else
                {
                    bitmap.Dispose();
                }
            }
        }
        finally
        {
            _drawingCancel = null;
            _drawing = false;
        }
    }

    /// <summary>The area to draw now, or null when what is on show will do.</summary>
    private DetailArea? WantedDetail()
    {
        var scale = DetailScale;
        if (scale < SmallestDetailScale || _view.Width <= 0 || _view.Height <= 0)
        {
            ShowDetail(null, default);
            return null;
        }
        if (Area(scale, 0) is not { } visible || (Detail is not null && _detailArea.Covers(visible)))
        {
            return null;
        }
        return Area(scale, Margin);
    }

    private DetailArea? Area(double scale, double margin)
    {
        var view = _view.Inflate(new Thickness(_view.Width * margin, _view.Height * margin));
        var side = (long)Math.Ceiling(DisplaySide * _screenScaling);
        var left = Math.Clamp((long)Math.Floor(view.Left * _screenScaling), 0, side);
        var top = Math.Clamp((long)Math.Floor(view.Top * _screenScaling), 0, side);
        var right = Math.Clamp((long)Math.Ceiling(view.Right * _screenScaling), 0, side);
        var bottom = Math.Clamp((long)Math.Ceiling(view.Bottom * _screenScaling), 0, side);
        return right <= left || bottom <= top
            ? null
            : new DetailArea(scale, left, top, (int)(right - left), (int)(bottom - top));
    }

    private static Bitmap Draw(GameMapRenderer renderer, DetailArea area, CancellationToken cancel)
    {
        var pixels = renderer.Render(area.Left, area.Top, area.Width, area.Height, area.Scale, cancel);
        var pinned = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            return new Bitmap(PixelFormat.Rgba8888, AlphaFormat.Opaque, pinned.AddrOfPinnedObject(),
                new PixelSize(area.Width, area.Height), new Vector(Dpi, Dpi), area.Width * 4);
        }
        finally
        {
            pinned.Free();
        }
    }

    private void ShowDetail(Bitmap? bitmap, DetailArea area)
    {
        var previous = Detail;
        _detailArea = area;
        PlaceDetail();
        Detail = bitmap;
        previous?.Dispose();
    }

    /// <summary>Keep the drawn part over its ground, also while the next zoom is being drawn.</summary>
    private void PlaceDetail()
    {
        if (_detailArea.Width == 0)
        {
            return;
        }
        var unit = DisplaySide / (GameMapRenderer.MapSide * _detailArea.Scale);
        DetailLeft = _detailArea.Left * unit;
        DetailTop = _detailArea.Top * unit;
        DetailWidth = _detailArea.Width * unit;
        DetailHeight = _detailArea.Height * unit;
    }
}
