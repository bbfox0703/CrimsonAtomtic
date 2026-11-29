using CommunityToolkit.Mvvm.ComponentModel;
using CrimsonAtomtic.Core;
using CrimsonAtomtic.Ui.Services;

namespace CrimsonAtomtic.Ui.ViewModels;

/// <summary>
/// Game data, names and languages: the install, the secondary and UI
/// language, icons, and the reload that swaps them.
/// </summary>
public sealed partial class MainWindowViewModel
{
    /// <summary>
    /// Status string for the icon-cache slot of the footer.
    /// Shape:
    /// - "Icons: not set" → no path configured.
    /// - "Icons: {folder} (6,011 files)" → path resolved with N webp files.
    /// - "Icons: {folder} (0 files)" → path exists but empty / wrong subfolder.
    /// - "Icons: decode failed — {last error}" → at least one file failed
    ///   to decode; surfaces the codec / IO error so the user can act.
    /// </summary>
    public string IconStatus
    {
        get
        {
            var icons = localization.Icons;
            if (!icons.IsAvailable)
            {
                return UiText.Get("IconsInaccessible", "Icons: cache folder inaccessible");
            }
            if (icons.FileCount == 0)
            {
                return UiText.Get("IconsEmpty", "Icons: none (Tools → Extract Icons from Game Data…)");
            }
            if (icons.DecodeFailures > 0 && !string.IsNullOrEmpty(icons.LastError))
            {
                return UiText.Format("IconsDecodeFailed", "Icons: {0:N0} files, {1} could not be decoded ({2})", icons.FileCount, icons.DecodeFailures, icons.LastError);
            }
            return UiText.Format("IconsCount", "Icons: {0:N0} files", icons.FileCount);
        }
    }

    /// <summary>
    /// Status string for the footer: "Localization: 102,300 entries / 6,400 items"
    /// when both layers loaded, dropping pieces when bits are missing.
    /// </summary>
    public string LocalizationStatus
    {
        get
        {
            if (!localization.IsLoaded && localization.ItemCount == 0)
            {
                return UiText.Get("LocStatusNotLoaded", "Localization: not loaded");
            }
            var parts = new List<string>(3);
            parts.Add(localization.IsLoaded
                ? UiText.Format("LocStatusEntries", "{0:N0} entries", localization.EntryCount)
                : UiText.Get("LocStatusNoPaloc", "PALOC missing"));
            if (localization.ItemCount > 0)
            {
                parts.Add(UiText.Format("LocStatusItems", "{0:N0} items", localization.ItemCount));
            }
            if (!string.IsNullOrEmpty(localization.SecondaryLanguage))
            {
                parts.Add($"+ {localization.SecondaryLanguage}");
            }
            if (localization.LoadFailures.Count is var failed and > 0)
            {
                parts.Add(UiText.Format("LocalizationLoadFailures", "{0} table(s) failed to load", failed));
            }
            return UiText.Format("LocStatus", "Localization: {0}", string.Join(" / ", parts));
        }
    }

    /// <summary>The tables that failed to load, one per line, for the status tooltip.</summary>
    public string LocalizationLoadFailures => string.Join(Environment.NewLine, localization.LoadFailures);

    /// <summary>Available secondary-language codes (per-language picker).</summary>
    public IReadOnlyList<string> AvailableLanguages =>
        localization.AvailableLanguages.OrderBy(c => c, StringComparer.Ordinal).ToList();

    /// <summary>Currently-active secondary language (null = English only).</summary>
    public string? SecondaryLanguage => localization.SecondaryLanguage;

    /// <summary>
    /// Persist a user-picked Crimson Desert install folder + re-bootstrap
    /// the localization provider against it. Validates the witness file
    /// (<c>0020\0.pamt</c>) before writing settings so a misclick can't
    /// poison <c>game_install_root</c>; returns <c>false</c> on validation
    /// failure so the caller can surface an error dialog. The override
    /// takes precedence over auto-probe (Steam libraryfolders.vdf / Epic
    /// manifest) on next launch and on every subsequent
    /// <see cref="IPlatformPaths.GameInstallRoot"/> access.
    /// </summary>
    public async Task<bool> SetGameInstallRootAsync(string installRoot)
    {
        if (string.IsNullOrWhiteSpace(installRoot)
            || !paths.LooksLikeGameInstall(installRoot))
        {
            return false;
        }
        var existing = AppSettingsStore.Load(paths.LocalAppDataDirectory);
        AppSettingsStore.TrySave(paths.LocalAppDataDirectory,
            existing with { GameInstallRoot = installRoot });
        // Re-bootstrap against the new root (best-effort: a failure leaves
        // the provider degraded), and re-seed the portrait provider, which
        // extracts from the install's 0012/0.pamt.
        await LoadGameDataAsync(() =>
        {
            localization.TryBootstrapFromGameRoot(installRoot);
            return localization.ConfigurePortraitProvider(
                PortraitProvider.ResolveRoot(paths.LocalAppDataDirectory));
        });
        return true;
    }

    /// <summary>True while game data loads; the main window is disabled meanwhile.</summary>
    [ObservableProperty]
    private bool _isLoadingGameData;

    /// <summary>
    /// Raised after game data (re)loaded, so the view can rebuild what it
    /// derives from it, such as the secondary-language menu.
    /// </summary>
    public event Action? GameDataReloaded;

    /// <summary>
    /// Run <paramref name="load"/> (a bootstrap; it returns the portrait
    /// provider it replaced, if any) on a background thread with
    /// <see cref="IsLoadingGameData"/> set, then refresh everything that
    /// shows game data. The caller keeps every window that can look a name
    /// up closed or disabled until this returns: tables are released and DLC
    /// rows merged meanwhile, which must not run alongside a lookup.
    /// </summary>
    public async Task LoadGameDataAsync(Func<PortraitProvider?> load)
    {
        ArgumentNullException.ThrowIfNull(load);
        IsLoadingGameData = true;
        PortraitProvider? displaced;
        try
        {
            displaced = await Task.Run(load);
        }
        finally
        {
            IsLoadingGameData = false;
        }
        OnPropertyChanged(nameof(LocalizationStatus));
        OnPropertyChanged(nameof(LocalizationLoadFailures));
        OnPropertyChanged(nameof(IconStatus));
        OnPropertyChanged(nameof(SecondaryLanguage));
        OnPropertyChanged(nameof(AvailableLanguages));
        // Repaint an open save view so resolved names come from the new tables.
        if (_navStack.Count > 0)
        {
            RebuildFromTop();
        }
        GameDataReloaded?.Invoke();
        // Reclaim a displaced portrait cache's native memory after the UI has
        // caught up (Background runs after render), so nothing is still bound
        // to one of its Bitmaps.
        if (displaced is not null)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(
                displaced.Dispose,
                Avalonia.Threading.DispatcherPriority.Background);
        }
    }

    /// <summary>
    /// Re-seed the icon provider against the fixed
    /// <c>%LOCALAPPDATA%\CrimsonAtomtic\IconCache\</c> directory and
    /// invalidate the Bitmap cache so newly-extracted .webp files
    /// surface in already-rendered DataGrids without a restart.
    /// Open Item Picker windows aren't refreshed here — they hold
    /// their own VMs and need close + reopen for the new icons.
    /// </summary>
    public void RefreshIconCache()
    {
        var displaced = localization.ConfigureIconProvider(
            IconProvider.ResolveRoot(paths.LocalAppDataDirectory));
        ItemKeyToIconConverter.Provider = localization.Icons;

        // Force every currently-rendered icon binding to re-query the
        // converter by rebuilding the visible row collections. The
        // converter doesn't have a "cache invalidated, re-query"
        // signal otherwise.
        if (_navStack.Count > 0)
        {
            RebuildFromTop();
        }
        OnPropertyChanged(nameof(IconStatus));

        // Dispose the displaced provider's Bitmap cache to reclaim its
        // native Skia memory — but only once the rebuilt grid has rendered
        // against the new provider. Background priority runs after the
        // pending layout/render pass, so no live Image is still bound to a
        // Bitmap from the old cache when it's disposed.
        Avalonia.Threading.Dispatcher.UIThread.Post(
            displaced.Dispose,
            Avalonia.Threading.DispatcherPriority.Background);
    }

    /// <summary>
    /// Pick a secondary language by code, or pass null to revert to
    /// English-only. Persists the choice via <see cref="AppSettingsStore"/>
    /// so the next launch reloads it. After the swap, refreshes the
    /// currently-displayed fields so their resolved names update in place.
    /// </summary>
    public async Task SetSecondaryLanguageAsync(string? langCode)
    {
        // Loading a language's tables takes a moment; LoadGameDataAsync runs
        // it off the UI thread and repaints the names afterwards. Adding a
        // language only adds tables, so open tool windows can stay.
        await LoadGameDataAsync(() =>
        {
            localization.SecondaryLanguage = langCode;
            return null;
        });
        // Preserve every other field — re-creating AppSettings from
        // scratch would otherwise drop the user's icon path, font
        // size, summary state, etc.
        var existing = AppSettingsStore.Load(paths.LocalAppDataDirectory);
        AppSettingsStore.TrySave(paths.LocalAppDataDirectory,
            existing with { SecondaryLanguage = localization.SecondaryLanguage });
    }

    /// <summary>
    /// Currently-applied UI language code (e.g. <c>"en"</c>, <c>"ja"</c>,
    /// <c>"zh-TW"</c>). Reflects what's actually on screen now —
    /// post-startup auto-detect output OR the user's latest pick. Used by
    /// the Tools → UI Language menu to highlight the active radio item.
    /// </summary>
    public string CurrentUiLanguage => uiLanguage.Current;

    /// <summary>
    /// <c>true</c> when the user has NOT set an explicit UI language
    /// override (settings.ui_language is null). The Tools → UI Language
    /// menu uses this to put a check mark next to "Auto" rather than
    /// next to the auto-detected concrete code.
    /// </summary>
    public bool IsUiLanguageAuto => _uiLanguageAuto ??=
        string.IsNullOrEmpty(AppSettingsStore.Load(paths.LocalAppDataDirectory).UiLanguage);

    // Read from settings once; SetUiLanguage keeps it current.
    private bool? _uiLanguageAuto;

    /// <summary>
    /// Swap the running UI language. <paramref name="code"/> = <c>null</c>
    /// clears any persisted override and falls back to OS auto-detect;
    /// otherwise it must be one of <see cref="UiLanguageService.SupportedCodes"/>.
    /// The change applies live — every AXAML binding that uses
    /// <c>DynamicResource</c> re-resolves against the new dictionary on
    /// the next layout pass.
    /// </summary>
    public void SetUiLanguage(string? code)
    {
        // Compute the effective code to apply. Null means "auto" — we
        // persist null but still need to figure out what to actually
        // render now, which is the same auto-detect path App.axaml.cs
        // uses at startup.
        var existing = AppSettingsStore.Load(paths.LocalAppDataDirectory);
        // ResolveActiveFromOs uses the Win32 detector — required because
        // the build sets <InvariantGlobalization>true</InvariantGlobalization>
        // (see App.axaml.cs for the rationale).
        var effective = UiLanguageService.ResolveActiveFromOs(code);
        uiLanguage.Apply(effective);

        // Persist the user's PICK (which may be null = auto), not the
        // resolved effective code — otherwise "Auto" would freeze to
        // whatever the OS reported on the last machine the settings
        // travelled to.
        AppSettingsStore.TrySave(paths.LocalAppDataDirectory,
            existing with { UiLanguage = code });
        _uiLanguageAuto = string.IsNullOrEmpty(code);

        OnPropertyChanged(nameof(CurrentUiLanguage));
        OnPropertyChanged(nameof(IsUiLanguageAuto));
    }
}
