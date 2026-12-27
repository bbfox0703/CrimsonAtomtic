using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;

namespace CrimsonAtomtic.Ui.Views;

/// <summary>
/// Tools → World Map dialog. Shows the map built from the installed game,
/// or an image the user picked, stretched to a square display canvas, and
/// overlays a single marker for the user-picked entity. The wheel zooms
/// around the pointer and dragging moves the map.
/// </summary>
public sealed partial class WorldMapWindow : Window
{
    /// <summary>
    /// Fraction of the host monitor's short side used as the square
    /// map canvas's edge length. 0.85 leaves room for the surrounding
    /// chrome (toolbar + status bar + window title bar + taskbar).
    /// </summary>
    private const double ScreenFitFactor = 0.85;

    private const double ZoomStep = 1.3;
    // The game's map reaches far past the lands that can be visited, so it
    // opens closer in, on the mainland.
    private const double GameMapZoom = 2;
    private static readonly (double X, double Z) GameMapCentre = (-7000, -2500);

    private double _zoom = 1;
    private Point? _dragFrom;
    private Vector _dragOffset;

    public WorldMapWindow()
    {
        InitializeComponent();
        // Drift-free maximize/restore (ported window-restore design).
        CrimsonAtomtic.Ui.Services.ManagedWindowRestore.Attach(this);
        Opened += OnWindowOpened;
        // The VM owns the user's basemap bitmap (~108 MB of native Skia
        // memory for the canonical map). Dispose it when the window
        // closes instead of abandoning it to the finalizer, so repeated
        // open/close cycles don't stack native allocations.
        Closed += OnWindowClosed;
        MapScroller.SizeChanged += (_, _) => FitToWindow();
        MapScroller.ScrollChanged += (_, _) =>
            (DataContext as WorldMapViewModel)?.UpdateView(new Rect(MapScroller.Offset.X, MapScroller.Offset.Y,
                MapScroller.Viewport.Width, MapScroller.Viewport.Height), RenderScaling);
        // Tunnelled, or the scroll viewer takes the wheel for scrolling.
        MapScroller.AddHandler(PointerWheelChangedEvent, OnMapWheel, RoutingStrategies.Tunnel);
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private void OnWindowClosed(object? sender, System.EventArgs e)
    {
        if (DataContext is WorldMapViewModel vm)
        {
            vm.PropertyChanged -= OnMapPropertyChanged;
        }
        (DataContext as System.IDisposable)?.Dispose();
    }

    /// <summary>
    /// Size the window to the host monitor on first open, and build the
    /// game's map when no picture was picked.
    /// </summary>
    private void OnWindowOpened(object? sender, System.EventArgs e)
    {
        if (DataContext is not WorldMapViewModel vm) return;
        vm.PropertyChanged += OnMapPropertyChanged;
        if (!vm.HasMap)
        {
            vm.LoadGameMapAsync(forgetPicture: false).SafeFireAndForget();
        }
        var screen = Screens.ScreenFromVisual(this) ?? Screens.Primary;
        if (screen is null) return;

        // WorkingArea excludes the taskbar; safer than Bounds when the
        // user has a taskbar parked on top / bottom. Divide by scaling
        // so the canvas size is in device-independent pixels (matches
        // Width/Height bindings).
        var workArea = screen.WorkingArea;
        var scaling = screen.Scaling;
        var shortSideDip = Math.Min(workArea.Width, workArea.Height) / scaling;
        var side = shortSideDip * ScreenFitFactor;

        // Room for the toolbar and the status bar around the square map.
        Width = side + 32;
        Height = side + 96;
    }

    private void OnMapPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (DataContext is not WorldMapViewModel vm) return;
        switch (e.PropertyName)
        {
            case nameof(WorldMapViewModel.IsGameMap):
                // The other basemap has another transform and another largest zoom.
                if (vm.SelectedObject is not null)
                {
                    SetZoom(_zoom);
                    CentreOn((vm.PingedMarkerX, vm.PingedMarkerY));
                }
                else if (vm.IsGameMap)
                {
                    SetZoom(GameMapZoom);
                    CentreOn(vm.ToDisplay(GameMapCentre.X, GameMapCentre.Z));
                }
                else
                {
                    SetZoom(1);
                }
                break;
            case nameof(WorldMapViewModel.Basemap):
                SetZoom(_zoom);
                break;
            case nameof(WorldMapViewModel.SelectedObject):
                if (vm.HasPingedMarker)
                {
                    CentreOn((vm.PingedMarkerX, vm.PingedMarkerY));
                }
                break;
        }
    }

    // ── Zoom and pan ─────────────────────────────────────────────────

    /// <summary>
    /// Keep the map's size in step with the window, around the same centre:
    /// at zoom 1 the whole map shows.
    /// </summary>
    private void FitToWindow()
    {
        if (DataContext is not WorldMapViewModel vm) return;
        var before = vm.DisplaySide;
        var centre = MapScroller.Offset + new Vector(MapScroller.Viewport.Width / 2, MapScroller.Viewport.Height / 2);
        SetZoom(_zoom);
        CentreOn((centre.X * vm.DisplaySide / before, centre.Y * vm.DisplaySide / before));
    }

    private void SetZoom(double zoom)
    {
        if (DataContext is not WorldMapViewModel vm) return;
        var fit = Math.Min(MapScroller.Bounds.Width, MapScroller.Bounds.Height);
        if (fit > 0)
        {
            _zoom = Math.Clamp(zoom, 1, Math.Max(1, vm.LargestDisplaySide(RenderScaling) / fit));
            vm.DisplaySide = fit * _zoom;
            // The offset is limited to the laid-out size, so that must be current.
            MapScroller.UpdateLayout();
        }
    }

    private void CentreOn((double X, double Y) at) =>
        MapScroller.Offset = new Vector(
            at.X - (MapScroller.Viewport.Width / 2), at.Y - (MapScroller.Viewport.Height / 2));

    private void OnMapWheel(object? sender, PointerWheelEventArgs e)
    {
        if (DataContext is not WorldMapViewModel vm || e.Delta.Y == 0) return;
        e.Handled = true;
        var onMap = e.GetPosition(MapStage);
        var onScreen = e.GetPosition(MapScroller);
        var before = vm.DisplaySide;
        SetZoom(_zoom * Math.Pow(ZoomStep, e.Delta.Y));
        var ratio = vm.DisplaySide / before;
        MapScroller.Offset = new Vector((onMap.X * ratio) - onScreen.X, (onMap.Y * ratio) - onScreen.Y);
    }

    private void OnMapPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(MapStage).Properties.IsLeftButtonPressed) return;
        _dragFrom = e.GetPosition(MapScroller);
        _dragOffset = MapScroller.Offset;
        e.Pointer.Capture(MapStage);
    }

    private void OnMapPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        _dragFrom = null;
        e.Pointer.Capture(null);
    }

    /// <summary>
    /// Pointer-moved on the map canvas — update the world-coord status
    /// readout. Pointer position is in display-canvas pixels; the VM
    /// inverts the stretch + affine to derive world (X, Z).
    /// </summary>
    private void OnMapPointerMoved(object? sender, PointerEventArgs e)
    {
        if (DataContext is not WorldMapViewModel vm) return;
        // A capture lost to another window ends the drag without a release.
        if (_dragFrom is { } from && e.GetCurrentPoint(MapStage).Properties.IsLeftButtonPressed)
        {
            MapScroller.Offset = _dragOffset - (e.GetPosition(MapScroller) - from);
        }
        var pos = e.GetPosition(MapStage);
        vm.UpdateCursorCoords(pos.X, pos.Y);
    }

    /// <summary>"Game Map" toolbar handler: back to the installed game's own map.</summary>
    private async void OnGameMapClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is WorldMapViewModel vm)
        {
            await vm.LoadGameMapAsync(forgetPicture: true);
        }
    }

    /// <summary>
    /// "Pick Map…" toolbar handler. Opens the platform file picker for
    /// any image file Avalonia can load, then pushes the result into
    /// the VM (which loads the bitmap + persists the path to settings).
    /// </summary>
    private async void OnPickMapClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not WorldMapViewModel vm) return;

        IStorageFolder? startLocation = null;
        if (!string.IsNullOrEmpty(vm.BasemapPath))
        {
            var dir = System.IO.Path.GetDirectoryName(vm.BasemapPath);
            if (!string.IsNullOrEmpty(dir) && System.IO.Directory.Exists(dir))
            {
                startLocation = await StorageProvider.TryGetFolderFromPathAsync(dir);
            }
        }

        var picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = (string?)this.FindResource("WorldMapPickMapTitle") ?? "Pick world map image",
            AllowMultiple = false,
            SuggestedStartLocation = startLocation,
            FileTypeFilter =
            [
                new FilePickerFileType(Services.UiText.Get("PickerImageFiles", "Image files"))
                {
                    Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp"],
                    MimeTypes = ["image/png", "image/jpeg", "image/webp", "image/bmp"],
                },
                FilePickerFileTypes.All,
            ],
        });
        if (picked.Count == 0) return;

        var path = picked[0].TryGetLocalPath();
        if (!string.IsNullOrEmpty(path))
        {
            await vm.SetBasemapAsync(path);
        }
    }
}
