using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CrimsonAtomtic.Core;
using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.Ui.Services;

namespace CrimsonAtomtic.Ui.ViewModels;

/// <summary>
/// One pickable entity in the World Map dialog's "ping object" dropdown.
/// Flattens an <see cref="PositionedEntityRecord"/> into the minimal
/// shape the UI needs (a display label + the world coords). Carries the
/// per-language resolved names + raw key separately so the filter can
/// substring-match against any of them (English name, secondary name,
/// region name, raw numeric ID) — typing "Howling" hits Howling Hills
/// gimmicks, typing "1000583" hits that exact key, typing the Chinese
/// region name hits everything in that region.
/// </summary>
public sealed record EntityChoice(
    PositionKind Kind,
    string DisplayLabel,
    string? EnglishName,
    string? SecondaryName,
    string? RegionName,
    uint RawKey,
    double WorldX,
    double WorldZ,
    uint FieldInfoKey)
{
    /// <summary>
    /// Case-insensitive substring match against every field the user
    /// might reasonably type: the formatted label, each per-language
    /// name, the region name, the raw key as decimal. Empty filter =
    /// pass-through.
    /// </summary>
    public bool MatchesFilter(string filter)
    {
        if (string.IsNullOrEmpty(filter)) return true;
        if (DisplayLabel.Contains(filter, StringComparison.OrdinalIgnoreCase)) return true;
        if (EnglishName?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true) return true;
        if (SecondaryName?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true) return true;
        if (RegionName?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true) return true;
        // Numeric key — users often paste the raw ID from CE / save dumps.
        if (RawKey != 0
            && RawKey.ToString(CultureInfo.InvariantCulture)
                     .Contains(filter, StringComparison.Ordinal))
        {
            return true;
        }
        return false;
    }
}

/// <summary>
/// VM for the Tools → World Map dialog: a basemap and a single-object
/// ping. The basemap is the map built from the installed game, or a picture
/// the user picked. Holds the loaded bitmap, the flat entity list pulled from <see cref="ISaveLoader.ListFieldPositions"/>,
/// and the currently-pinged marker's display-canvas coordinates.
///
/// <para>
/// Coordinate flow: world (X, Z) — pulled from the save —
/// the basemap's own <see cref="WorldMapAffine"/> → reference-pixel space
/// → stretched to the <see cref="DisplaySide"/>² canvas. A picked picture is
/// taken for a copy of the canonical web map, at any size or aspect, so
/// markers land on the right in-world location regardless of the file's
/// pixel dimensions.
/// </para>
/// </summary>
public sealed partial class WorldMapViewModel : ObservableObject, IDisposable
{
    private readonly IPlatformPaths _paths;
    private readonly LocalizationProvider _localization;
    private readonly List<EntityChoice> _allObjects;
    private WorldMapAffine _affine = WorldMapAffine.Canonical;
    private CancellationTokenSource? _build;
    private bool _disposed;

    /// <summary>Loaded basemap bitmap. <c>null</c> when no map has been picked yet.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMap), nameof(BasemapPathLabel))]
    private Bitmap? _basemap;

    /// <summary>Whether the basemap is the one built from the installed game.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BasemapPathLabel))]
    private bool _isGameMap;

    /// <summary>Whether the game's map is being built.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLoadGameMap))]
    private bool _isBuilding;

    public bool CanLoadGameMap => !IsBuilding;

    /// <summary>What the status bar says instead of the basemap's name: progress or a failure.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BasemapPathLabel))]
    private string? _basemapNotice;

    /// <summary>
    /// Absolute filesystem path of the picked picture, null for the game's
    /// own map. Mirrored into
    /// <see cref="AppSettings.WorldMapPath"/> so the same file is
    /// auto-loaded on the next launch.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BasemapPathLabel))]
    private string? _basemapPath;

    /// <summary>
    /// Edge length of the square display canvas. Set by the view from
    /// the host monitor's working-area short side (auto-fit). Drives
    /// every world-to-pixel projection plus the <c>Width</c>/<c>Height</c>
    /// of the <see cref="Basemap"/> Image element (force-stretched).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayWidth), nameof(DisplayHeight))]
    private double _displaySide = 800;

    public double DisplayWidth => DisplaySide;
    public double DisplayHeight => DisplaySide;

    public bool HasMap => Basemap is not null;

    public string BasemapPathLabel =>
        BasemapNotice
        ?? (IsGameMap ? UiText.Get("WorldMapGameMapLabel", "Map from the installed game")
            : string.IsNullOrEmpty(BasemapPath) ? UiText.Get("WorldMapNoMap", "(no map selected)")
            : BasemapPath);

    /// <summary>
    /// Filter text from the toolbar searchbox. Live-rebuilds
    /// <see cref="FilteredObjects"/> on change.
    /// </summary>
    [ObservableProperty]
    private string _objectFilter = string.Empty;

    /// <summary>
    /// Items visible in the object picker dropdown. Always a subset of
    /// the flat list built at construction time.
    /// </summary>
    public ObservableCollection<EntityChoice> FilteredObjects { get; } = new();

    /// <summary>
    /// Currently-pinged entity. <c>null</c> = no marker visible.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPingedMarker), nameof(PingedMarkerLabel))]
    private EntityChoice? _selectedObject;

    /// <summary>Pinged marker's display-canvas X (Canvas.Left target).</summary>
    [ObservableProperty]
    private double _pingedMarkerX;

    /// <summary>Pinged marker's display-canvas Y (Canvas.Top target).</summary>
    [ObservableProperty]
    private double _pingedMarkerY;

    public bool HasPingedMarker => SelectedObject is not null;

    public string PingedMarkerLabel => SelectedObject is null
        ? string.Empty
        : string.Format(
            CultureInfo.InvariantCulture,
            "{0}  (X={1:F1}, Z={2:F1})",
            SelectedObject.DisplayLabel,
            SelectedObject.WorldX,
            SelectedObject.WorldZ);

    /// <summary>
    /// Cursor world-coordinate readout (under the status bar). Updated
    /// from the view's pointer-moved handler.
    /// </summary>
    [ObservableProperty]
    private string _cursorCoordsText = string.Empty;

    /// <summary>
    /// Build the map with the picture picked last time. Without one, or when
    /// its file is gone, the map opens empty and
    /// <see cref="LoadGameMapAsync"/> fills it.
    /// </summary>
    public static async Task<WorldMapViewModel> CreateAsync(
        ISaveLoader loader, IPlatformPaths paths, LocalizationProvider localization)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var saved = AppSettingsStore.Current(paths.LocalAppDataDirectory).WorldMapPath;
        var bitmap = await Task.Run(() => WorldMapBasemapService.TryLoad(saved));
        return new WorldMapViewModel(loader, paths, localization, bitmap, bitmap is null ? null : saved);
    }

    public WorldMapViewModel(
        ISaveLoader loader,
        IPlatformPaths paths,
        LocalizationProvider localization,
        Bitmap? initialBitmap,
        string? initialPath)
    {
        ArgumentNullException.ThrowIfNull(loader);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(localization);

        _paths = paths;
        _localization = localization;
        _basemap = initialBitmap;
        _basemapPath = initialPath;
        _allObjects = BuildEntityList(loader, localization);

        RebuildFilteredObjects();
    }

    /// <summary>
    /// Flatten <see cref="ISaveLoader.ListFieldPositions"/> into a
    /// dropdown-ready <see cref="EntityChoice"/> list with resolved
    /// per-language names. Resolves:
    /// <list type="bullet">
    ///   <item>GimmickInfoKey → display name via <c>gimmickinfo.pabgb</c>
    ///     + PALOC hash-hop at <c>lo32=0x200</c>.</item>
    ///   <item>Mercenary / active char CharacterKey → display name via
    ///     <c>characterinfo.pabgb</c> + PALOC at <c>lo32=0x30</c>.</item>
    ///   <item>FieldInfoKey → region name via <c>regioninfo.pabgb</c>
    ///     (internal name only — no PALOC chain for RegionKey).</item>
    /// </list>
    /// Falls back to raw numeric IDs when any of the catalogs isn't
    /// loaded (no game install configured) so the picker stays usable.
    /// </summary>
    private static List<EntityChoice> BuildEntityList(
        ISaveLoader loader, LocalizationProvider localization)
    {
        var positions = loader.ListFieldPositions(out _);
        var list = new List<EntityChoice>(positions.Count);
        foreach (var rec in positions)
        {
            // Region label (RegionKey is internal-name only across all
            // languages — same value in English / secondary columns, so
            // RegionName is a single string rather than a pair).
            var regionRaw = localization.ResolveByFieldTypeName(
                "RegionKey", rec.FieldInfoKey);
            var regionName = string.IsNullOrEmpty(regionRaw) ? null : regionRaw;

            string? englishName = null;
            string? secondaryName = null;
            string nameDisplay;
            uint rawKey;

            switch (rec.Kind)
            {
                case PositionKind.ActiveChar:
                    rawKey = rec.CharacterKey;
                    (englishName, secondaryName) = ResolveNamePair(
                        localization, "CharacterKey", rawKey);
                    nameDisplay = FormatNamePair(englishName, secondaryName)
                                  ?? string.Format(CultureInfo.InvariantCulture, "#{0}", rawKey);
                    nameDisplay = UiText.Format("MapActiveChar", "Active character: {0}", nameDisplay);
                    break;
                case PositionKind.Mercenary:
                    rawKey = rec.CharacterKey;
                    (englishName, secondaryName) = ResolveNamePair(
                        localization, "CharacterKey", rawKey);
                    var mercName = FormatNamePair(englishName, secondaryName);
                    nameDisplay = mercName is not null
                        ? string.Format(CultureInfo.InvariantCulture,
                            "{0}  ·  Mercenary #{1}", mercName, rec.MercenaryNo)
                        : string.Format(CultureInfo.InvariantCulture,
                            "Mercenary #{0}", rec.MercenaryNo);
                    break;
                case PositionKind.Gimmick:
                    rawKey = rec.GimmickInfoKey;
                    (englishName, secondaryName) = ResolveNamePair(
                        localization, "GimmickInfoKey", rawKey);
                    var gimName = FormatNamePair(englishName, secondaryName);
                    nameDisplay = gimName is not null
                        ? string.Format(CultureInfo.InvariantCulture,
                            "{0}  ·  #{1}", gimName, rawKey)
                        : string.Format(CultureInfo.InvariantCulture,
                            "Gimmick #{0}", rawKey);
                    break;
                default:
                    rawKey = 0;
                    nameDisplay = "Unknown";
                    break;
            }

            var label = regionName is not null
                ? string.Format(CultureInfo.InvariantCulture,
                    "{0}  ·  [{1}]", nameDisplay, regionName)
                : nameDisplay;

            list.Add(new EntityChoice(
                Kind: rec.Kind,
                DisplayLabel: label,
                EnglishName: englishName,
                SecondaryName: secondaryName,
                RegionName: regionName,
                RawKey: rawKey,
                WorldX: rec.PosX,
                WorldZ: rec.PosZ,
                FieldInfoKey: rec.FieldInfoKey));
        }
        return list;
    }

    /// <summary>
    /// Resolve <paramref name="typeName"/> + <paramref name="key"/> into its
    /// English and secondary names. (null, null) when the catalog isn't
    /// loaded or the key has no entry.
    /// </summary>
    private static (string? English, string? Secondary) ResolveNamePair(
        LocalizationProvider localization, string typeName, uint key)
    {
        if (key == 0) return (null, null);
        var (english, secondary) = localization.ResolveByFieldTypeNamePair(typeName, key);
        return (string.IsNullOrEmpty(english) ? null : english,
                string.IsNullOrEmpty(secondary) ? null : secondary);
    }

    /// <summary>
    /// Re-join an English + secondary pair into a single display string.
    /// Returns <c>null</c> when neither side resolves so callers can fall
    /// back to "Gimmick #1000583"-style numeric labels.
    /// </summary>
    private static string? FormatNamePair(string? english, string? secondary)
    {
        if (english is null && secondary is null) return null;
        if (english is not null && secondary is not null)
        {
            return string.Format(CultureInfo.InvariantCulture,
                "{0} / {1}", english, secondary);
        }
        return english ?? secondary;
    }

    /// <summary>
    /// Update <see cref="Basemap"/> + <see cref="BasemapPath"/> with the
    /// newly-picked file. Persists the path into <see cref="AppSettings"/>
    /// so the dialog auto-loads it on next launch. Called by the view's
    /// "Pick Map…" handler after the file picker resolves.
    /// </summary>
    public async Task SetBasemapAsync(string path)
    {
        // Decoding a full-size map image takes a moment; off the UI thread.
        var bitmap = await Task.Run(() => WorldMapBasemapService.TryLoad(path));
        if (bitmap is null || !Show(bitmap, WorldMapAffine.Canonical))
        {
            return;
        }
        // The picture was picked over a game map that is still being built.
        _build?.Cancel();
        CloseRenderer();
        BasemapPath = path;
        IsGameMap = false;
        BasemapNotice = null;
        PersistPathToSettings(path);
    }

    /// <summary>
    /// Show the map of the installed game, building it when the cached one is
    /// missing or from another game version. Failing leaves the last map built,
    /// or whatever is on show, and says why in the status bar.
    /// </summary>
    /// <param name="forgetPicture">
    /// Whether the user asked for it, so that the picked picture is not
    /// opened next time.
    /// </param>
    public async Task LoadGameMapAsync(bool forgetPicture)
    {
        if (IsBuilding || _disposed)
        {
            return;
        }
        using var build = new CancellationTokenSource();
        _build = build;
        IsBuilding = true;
        var cacheDirectory = GameMapBuilder.ResolveRoot(_paths.LocalAppDataDirectory);
        string? failure = null;
        try
        {
            string? path;
            try
            {
                path = await GameMapBuilder.EnsureAsync(
                    _localization, cacheDirectory, new Progress<double>(ShowProgress), build.Token);
            }
            catch (Exception ex) when (ex is CrimsonSaveException or IOException or InvalidDataException
                or UnauthorizedAccessException or InvalidOperationException)
            {
                AppLog.Write("worldmap", $"The game's map could not be built: {ex}");
                failure = UiText.Format("WorldMapBuildFailed", "The map could not be built from the game files: {0}", ex.Message);
                path = GameMapBuilder.Cached(cacheDirectory);
            }
            if (path is null)
            {
                failure ??= UiText.Get("WorldMapNoGame", "No game install found, so there is no map to show. Pick a map image instead.");
            }
            var bitmap = await Task.Run(() => WorldMapBasemapService.TryLoad(path));
            if (build.IsCancellationRequested)
            {
                bitmap?.Dispose();
                return;
            }
            if (bitmap is not null && Show(bitmap, WorldMapAffine.Game))
            {
                BasemapPath = null;
                IsGameMap = true;
                if (forgetPicture)
                {
                    PersistPathToSettings(null);
                }
                await OpenRendererAsync(build.Token);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            _build = null;
            IsBuilding = false;
            BasemapNotice = failure;
        }

        void ShowProgress(double share)
        {
            // Reports are posted, so the last ones can arrive after the end.
            if (IsBuilding)
            {
                BasemapNotice = UiText.Format("WorldMapBuilding", "Drawing the map from the game files… {0}%", (int)(share * 100));
            }
        }
    }

    /// <summary>
    /// Swap the basemap in with its transform. False when the window closed
    /// meanwhile; the bitmap is released then.
    /// </summary>
    private bool Show(Bitmap bitmap, WorldMapAffine affine)
    {
        if (_disposed)
        {
            bitmap.Dispose();
            return false;
        }
        // Dispose the previous bitmap before swapping, otherwise the
        // native handle lingers until GC.
        var previous = Basemap;
        _affine = affine;
        Basemap = bitmap;
        previous?.Dispose();
        RecomputeMarkerPosition();
        return true;
    }

    /// <summary>
    /// Dispose the loaded basemap. A full map decodes to over 100 MB
    /// of native Skia memory, so leaving it to the finalizer means several
    /// open/close cycles can stack that much unreclaimed native memory.
    /// Invoked from <c>WorldMapWindow.Closed</c>; idempotent.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _build?.Cancel();
        CloseRenderer();
        Basemap?.Dispose();
        Basemap = null;
    }

    private void PersistPathToSettings(string? path)
    {
        AppSettingsStore.UpdateAsync(_paths.LocalAppDataDirectory, s => s with { WorldMapPath = path }).SafeFireAndForget();
    }

    /// <summary>
    /// Clear the pinged marker. Bound to the toolbar's clear button +
    /// invoked when the user picks the empty filter result.
    /// </summary>
    [RelayCommand]
    private void ClearSelection()
    {
        SelectedObject = null;
    }

    // ── Filter wiring ────────────────────────────────────────────────

    partial void OnObjectFilterChanged(string value) => RebuildFilteredObjects();

    private void RebuildFilteredObjects()
    {
        FilteredObjects.Clear();
        foreach (var choice in _allObjects)
        {
            if (choice.MatchesFilter(ObjectFilter))
            {
                FilteredObjects.Add(choice);
            }
        }
    }

    // ── Marker projection ────────────────────────────────────────────

    partial void OnSelectedObjectChanged(EntityChoice? value) => RecomputeMarkerPosition();

    partial void OnDisplaySideChanged(double value)
    {
        RecomputeMarkerPosition();
        PlaceDetail();
    }

    private void RecomputeMarkerPosition()
    {
        if (SelectedObject is null)
        {
            return;
        }
        (PingedMarkerX, PingedMarkerY) = ToDisplay(SelectedObject.WorldX, SelectedObject.WorldZ);
    }

    /// <summary>Where a world position is on the display canvas.</summary>
    public (double X, double Y) ToDisplay(double worldX, double worldZ) =>
        _affine.WorldToDisplayPixel(worldX, worldZ, DisplaySide, DisplaySide);

    // ── Cursor readout ───────────────────────────────────────────────

    /// <summary>
    /// Convert a display-canvas pointer position back into world coords
    /// and update the status-bar readout. Reverses the display-stretch
    /// then applies <see cref="WorldMapAffine.PixelToWorld"/>.
    /// </summary>
    public void UpdateCursorCoords(double displayPx, double displayPy)
    {
        var refPx = displayPx * _affine.ReferenceWidth / DisplaySide;
        var refPy = displayPy * _affine.ReferenceHeight / DisplaySide;
        var (wx, wz) = _affine.PixelToWorld(refPx, refPy);
        CursorCoordsText = string.Format(
            CultureInfo.InvariantCulture,
            "X={0:F1}  Z={1:F1}",
            wx, wz);
    }
}
