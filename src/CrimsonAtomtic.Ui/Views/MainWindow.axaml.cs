using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;

namespace CrimsonAtomtic.Ui.Views;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        // Position isn't an AvaloniaProperty in 12 — listen via the
        // explicit event instead. Width / Height are AvaloniaProperty
        // and flow through OnPropertyChanged.
        PositionChanged += OnPositionChanged;
        // Seed the snapshot with the XAML size; the position arrives with the
        // first move.
        _restore.SeedSize(Width, Height);
        // Remember the XAML default size as the reset fallback for when a
        // restored placement turns out to be off every current monitor.
        _defaultWidth = Width;
        _defaultHeight = Height;
        // Block any still-queued Background restore re-apply from touching the
        // torn-down window once we've closed.
        Closed += (_, _) => _closed = true;
        // Close-on-dirty confirm — Closing fires before the window
        // tears down so we can cancel + show the modal + re-close.
        Closing += OnWindowClosing;
        // Tool windows write through the shared loader without telling this
        // window; re-derive the dirty flag and the main view from the loader's
        // mutation version so the title, Save, the close prompt and the rows
        // shown here see their edits.
        _dirtyPoll = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _dirtyPoll.Tick += (_, _) =>
        {
            // A write under way holds the native handle: asking it anything
            // would stop this thread until the write is done.
            if (!WriteGate.IsBusy && DataContext is MainWindowViewModel pollVm)
            {
                pollVm.RefreshDirty();
                pollVm.RefreshViewIfChangedElsewhere();
            }
        };
        _dirtyPoll.Start();
        Closed += (_, _) => _dirtyPoll.Stop();
    }

    private readonly Avalonia.Threading.DispatcherTimer _dirtyPoll;

    /// <summary>
    /// Set true once the user has confirmed via the change-summary
    /// dialog that they want to close (either Save+exit or Discard).
    /// Subsequent Closing events bypass the confirm so the second
    /// Close() call goes through.
    /// </summary>
    private bool _allowCloseWithoutPrompt;

    private async void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_allowCloseWithoutPrompt) return;
        if (DataContext is not MainWindowViewModel vm) return;
        if (!vm.HasUnsavedChanges) return;
        // Cancel the default close and re-close once the user has chosen;
        // Avalonia 12's Closing allows the cancel before the first await.
        e.Cancel = true;
        if (await ConfirmDiscardChangesAsync(closingContext: true))
        {
            _allowCloseWithoutPrompt = true;
            Close();
        }
    }

    /// <summary>
    /// Ask what to do with unsaved edits before the document is closed or
    /// replaced (close, Open, Restore): Save, Discard or Cancel. Returns
    /// <c>true</c> when the caller may go ahead: nothing was unsaved, the
    /// user discarded, or the save went through.
    /// </summary>
    private async Task<bool> ConfirmDiscardChangesAsync(bool closingContext = false)
    {
        if (DataContext is not MainWindowViewModel vm || !vm.HasUnsavedChanges)
        {
            return true;
        }
        var document = _documentNo;
        var result = await ChangeSummaryDialog.ShowAsync(this, vm.Journal, closingContext);
        switch (result)
        {
            case ChangeSummaryDialogResult.Save:
                // Await the command itself so the window stays up while
                // SaveAsync's own confirms run; SaveAsync reports a failed
                // write and leaves the document dirty.
                if (vm.SaveCommand.CanExecute(null))
                {
                    await vm.SaveCommand.ExecuteAsync(null);
                }
                // Declining a confirm inside Save writes nothing; go ahead
                // only when the edits are on disk. A save that finished opening
                // meanwhile is clean, which says nothing about those edits.
                return document == _documentNo && !vm.HasUnsavedChanges;
            case ChangeSummaryDialogResult.Discard:
                return true;
            default:
                return false;
        }
    }

    private async void OnReviewChangesClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (!vm.Journal.HasUnsavedChanges)
        {
            await ConfirmDialog.ShowAlertAsync(this,
                UiText.Get("ChangeSummaryNoChangesTitle", "No pending changes"),
                UiText.Get("ChangeSummaryNoChangesBody", "Nothing has been edited."));
            return;
        }
        var result = await ChangeSummaryDialog.ShowAsync(this, vm.Journal, closingContext: false);
        // Review mode: Save fires the Save command; Discard is
        // routed to "reload the save without writing" since the
        // user explicitly opted into discarding edits without
        // closing.
        switch (result)
        {
            case ChangeSummaryDialogResult.Save:
                // Await the async save so a write failure is caught here
                // rather than rethrown on the dispatcher and crashing the
                // process.
                try
                {
                    if (vm.SaveCommand.CanExecute(null))
                    {
                        await vm.SaveCommand.ExecuteAsync(null);
                    }
                }
                catch (System.Exception ex)
                {
                    await ConfirmDialog.ShowAlertAsync(this,
                        UiText.Get("SaveFailedTitle", "Save failed"),
                        UiText.Format("SaveFailedBody",
                            "Could not write save: {0}. The app stayed open so you can retry or use Discard.",
                            ErrorText.Of(ex)));
                }
                break;
            case ChangeSummaryDialogResult.Discard:
                if (vm.LoadedPath is { } path
                    && vm.LoadSaveCommand.CanExecute(path))
                {
                    // Reload the save bytes from disk → journal +
                    // IsDirty both clear via the normal Load flow. A
                    // reload failure (file deleted / locked since load)
                    // must surface as an alert, not crash the app.
                    try
                    {
                        await vm.LoadSaveCommand.ExecuteAsync(path);
                    }
                    catch (CrimsonAtomtic.RustInterop.CrimsonSaveException ex)
                    {
                        await ConfirmDialog.ShowAlertAsync(this,
                            UiText.Get("OpenSaveFailedTitle", "Could not open save"),
                            UiText.Format("OpenSaveFailedBody",
                                "Failed to load the save file: {0}. The file may be corrupt, locked by the running game, or from an unsupported version.",
                                ErrorText.Of(ex)));
                    }
                }
                break;
        }
    }

    /// <summary>
    /// VM reference held so we can detach scroll-event handlers when
    /// the DataContext flips. Null until OnDataContextChanged sees the
    /// first MainWindowViewModel; tracked here rather than rechecking
    /// DataContext each time so the detach path uses the exact instance
    /// we subscribed to.
    /// </summary>
    private MainWindowViewModel? _wiredVm;

    /// <summary>
    /// Rebuild Tools → Secondary Language with the languages the
    /// LocalizationProvider discovered, plus a "checked" indicator on
    /// the currently-active one. Keeps the static "English only" entry
    /// at index 0 (Tag = "").
    /// </summary>
    private void OnDataContextChanged(object? sender, System.EventArgs e)
    {
        // Detach from the previous VM (if any) before binding the new
        // one — otherwise a swap leaks handlers and stale targets keep
        // scrolling out from under the user.
        if (_wiredVm is { } prev)
        {
            prev.FieldScrollRequested -= ScrollFieldIntoView;
            prev.ElementScrollRequested -= ScrollElementIntoView;
            prev.ConfirmRequested = null;
            prev.AlertRequested = null;
            prev.DocumentReplaced -= CloseToolWindows;
            prev.GameDataReloaded -= RebuildSecondaryLanguageMenu;
            prev.PropertyChanged -= OnLoadingGameDataChanged;
            _wiredVm = null;
        }
        if (DataContext is not MainWindowViewModel vm)
        {
            return;
        }
        vm.FieldScrollRequested += ScrollFieldIntoView;
        vm.ElementScrollRequested += ScrollElementIntoView;
        // Bridge VM-side confirm requests to the actual modal dialog.
        // Lambda captures the Window directly so the VM never sees a
        // Window type — keeps the MVVM boundary intact.
        vm.ConfirmRequested = (title, msg) => ConfirmDialog.ShowAsync(this, title, msg);
        vm.AlertRequested = (title, msg) => ConfirmDialog.ShowAlertAsync(this, title, msg);
        vm.DocumentReplaced += CloseToolWindows;
        _wiredVm = vm;
        vm.GameDataReloaded += RebuildSecondaryLanguageMenu;
        vm.PropertyChanged += OnLoadingGameDataChanged;
        RebuildSecondaryLanguageMenu();
    }

    // The window takes no input while game data loads (see LoadGameDataAsync).
    private void OnLoadingGameDataChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.IsLoadingGameData) && sender is MainWindowViewModel vm)
        {
            IsEnabled = !vm.IsLoadingGameData;
        }
    }

    /// <summary>
    /// Fill the secondary-language menu from the languages the loaded game
    /// data ships, and refresh the ticks of it and of the font-size and UI
    /// language menus.
    /// </summary>
    private void RebuildSecondaryLanguageMenu()
    {
        if (DataContext is not MainWindowViewModel vm)
        {
            return;
        }
        var menu = SecondaryLanguageMenu;
        // Clear any dynamic entries (everything past the static "English
        // only" placeholder at index 0).
        while (menu.Items.Count > 1)
        {
            menu.Items.RemoveAt(menu.Items.Count - 1);
        }
        var current = vm.SecondaryLanguage ?? string.Empty;
        // Update the static "English only" toggle state.
        if (menu.Items[0] is MenuItem englishOnly)
        {
            englishOnly.Icon = string.IsNullOrEmpty(current)
                ? new TextBlock { Text = "✓" }
                : null;
        }
        foreach (var code in vm.AvailableLanguages)
        {
            if (string.Equals(code, "eng", System.StringComparison.OrdinalIgnoreCase))
            {
                continue; // "English only" is the no-secondary path
            }
            var item = new MenuItem
            {
                Header = code,
                Tag = code,
                Icon = string.Equals(code, current, System.StringComparison.OrdinalIgnoreCase)
                    ? new TextBlock { Text = "✓" }
                    : null,
            };
            item.Click += OnSetSecondaryLanguageClick;
            menu.Items.Add(item);
        }

        // Refresh the Font Size submenu's check marks. Each static
        // menu item carries a Tag with its size value; the entry
        // whose Tag matches FontSize gets the ✓ icon.
        RefreshFontSizeCheckmarks(vm.FontSize);

        // Refresh the UI Language submenu's check marks. Auto is
        // marked when the user has no persisted override; otherwise
        // the entry whose Tag matches the active code gets ✓.
        RefreshUiLanguageCheckmarks(vm.IsUiLanguageAuto, vm.CurrentUiLanguage);
    }

    /// <summary>
    /// Walk the Font Size submenu and set ✓ next to the entry whose
    /// numeric tag matches <paramref name="active"/>. Tolerant of
    /// non-preset values: nothing is checked when no preset is within
    /// 0.01 of the active size. Called once from
    /// <see cref="OnDataContextChanged"/> at startup and again from
    /// <see cref="OnSetFontSizeClick"/> after each menu pick so the
    /// check mark tracks the live state.
    /// </summary>
    private void RefreshFontSizeCheckmarks(double active)
    {
        foreach (var item in FontSizeMenu.Items)
        {
            if (item is not MenuItem mi || mi.Tag is not string tagText)
            {
                continue;
            }
            if (!double.TryParse(tagText, System.Globalization.CultureInfo.InvariantCulture, out var size))
            {
                continue;
            }
            mi.Icon = System.Math.Abs(size - active) < 0.01
                ? new TextBlock { Text = "✓" }
                : null;
        }
    }

    private void OnSetFontSizeClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm
            || sender is not MenuItem mi
            || mi.Tag is not string tagText
            || !double.TryParse(tagText, System.Globalization.CultureInfo.InvariantCulture, out var size))
        {
            return;
        }
        vm.SetFontSize(size);
        RefreshFontSizeCheckmarks(vm.FontSize);
    }

    /// <summary>
    /// Scroll <paramref name="row"/> into the viewport of the fields
    /// DataGrid. Triggered by <see cref="MainWindowViewModel.FieldScrollRequested"/>
    /// right after a breadcrumb pop restores the previously-drilled row.
    /// Posted via <see cref="Avalonia.Threading.Dispatcher"/> so the
    /// scroll happens after the binding cycle has populated the grid
    /// — calling ScrollIntoView before the row is materialized is a
    /// silent no-op on Avalonia 12.
    /// </summary>
    private void ScrollFieldIntoView(FieldRowViewModel row)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            FieldsDataGrid.ScrollIntoView(row, null);
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private void ScrollElementIntoView(ElementRowViewModel row)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            ElementsDataGrid.ScrollIntoView(row, null);
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private async void OnOpenSaveClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
        {
            return;
        }
        if (!await ConfirmDiscardChangesAsync())
        {
            return;
        }

        // Default to the Crimson Desert save folder when it exists.
        // TryGetFolderFromPathAsync returns null for non-existent paths,
        // in which case the picker falls back to its own default.
        IStorageFolder? startLocation = null;
        // Finding the save root walks the launchers' folders; off the UI thread.
        var startPath = await Task.Run(() => vm.DefaultOpenSaveStartingPath);
        if (Directory.Exists(startPath))
        {
            startLocation = await StorageProvider.TryGetFolderFromPathAsync(startPath);
        }

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = UiText.Get("PickerOpenSaveTitle", "Open Crimson Desert save"),
            AllowMultiple = false,
            SuggestedStartLocation = startLocation,
            FileTypeFilter =
            [
                new FilePickerFileType(UiText.Get("PickerSaveFiles", "Save files")) { Patterns = ["*.save"] },
                FilePickerFileTypes.All,
            ],
        });
        if (files.Count == 0)
        {
            return;
        }

        var path = files[0].TryGetLocalPath();
        if (!string.IsNullOrEmpty(path))
        {
            // LoadSave throws CrimsonSaveException on any parse / HMAC /
            // IO failure (corrupt file, file picked mid-write by the
            // running game, unsupported schema version). Awaiting the command
            // brings the throw here, where it becomes an alert.
            try
            {
                await vm.LoadSaveCommand.ExecuteAsync(path);
            }
            catch (CrimsonAtomtic.RustInterop.CrimsonSaveException ex)
            {
                await ConfirmDialog.ShowAlertAsync(this,
                    UiText.Get("OpenSaveFailedTitle", "Could not open save"),
                    UiText.Format("OpenSaveFailedBody",
                        "Failed to load the save file: {0}. The file may be corrupt, locked by the running game, or from an unsupported version.",
                        ErrorText.Of(ex)));
            }
        }
    }

    private async void OnSaveAsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm || !vm.HasSave)
        {
            return;
        }

        // Suggest the directory of the currently-loaded save plus a
        // ".edited.save" filename so the user doesn't accidentally
        // overwrite the original by clicking through the picker.
        IStorageFolder? startLocation = null;
        var document = _documentNo;
        var loaded = vm.LoadedPath;
        if (!string.IsNullOrEmpty(loaded))
        {
            var dir = Path.GetDirectoryName(loaded);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                startLocation = await StorageProvider.TryGetFolderFromPathAsync(dir);
            }
        }
        var suggestedName = !string.IsNullOrEmpty(loaded)
            ? $"{Path.GetFileNameWithoutExtension(loaded)}.edited.save"
            : "save.edited.save";

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = UiText.Get("PickerSaveAsTitle", "Save Crimson Desert save as…"),
            SuggestedStartLocation = startLocation,
            SuggestedFileName = suggestedName,
            DefaultExtension = "save",
            FileTypeChoices =
            [
                new FilePickerFileType(UiText.Get("PickerSaveFiles", "Save files")) { Patterns = ["*.save"] },
                FilePickerFileTypes.All,
            ],
        });
        if (file is null)
        {
            return;
        }
        if (document != _documentNo)
        {
            // The name was picked for the save that was open then.
            vm.RefuseForAnotherSave();
            return;
        }

        var path = file.TryGetLocalPath();
        if (!string.IsNullOrEmpty(path))
        {
            // Save As writes the file then re-loads it to re-anchor the
            // handle, so it can throw on either the write or the verify
            // re-load. Await the async command + catch so a failure is
            // reported instead of crashing the process.
            try
            {
                await vm.SaveAsCommand.ExecuteAsync(path);
            }
            catch (System.Exception ex)
            {
                await ConfirmDialog.ShowAlertAsync(this,
                    UiText.Get("SaveFailedTitle", "Save failed"),
                    UiText.Format("SaveFailedBody",
                        "Could not write save: {0}. The app stayed open so you can retry or use Discard.",
                        ErrorText.Of(ex)));
            }
        }
    }

    /// <summary>
    /// Quality-of-life for the edit textbox: Enter commits, Escape reverts.
    /// IsDefault on the Apply button already handles Enter on its own, but
    /// catching it here means the user doesn't have to tab to the button.
    /// </summary>
    private void OnEditValueKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm || vm.SelectedField is not { } row)
        {
            return;
        }
        if (e.Key == Key.Enter)
        {
            vm.CommitFieldEditCommand.Execute(row);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            vm.RevertFieldEditCommand.Execute(row);
            e.Handled = true;
        }
    }

    private async void OnSetSecondaryLanguageClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
        {
            return;
        }
        if (sender is not MenuItem mi)
        {
            return;
        }
        // Tag carries the language code ("" = English only).
        var code = mi.Tag as string;
        await vm.SetSecondaryLanguageAsync(string.IsNullOrEmpty(code) ? null : code);
        // The menu ticks are repainted by GameDataReloaded.
    }

    private void OnSetUiLanguageClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
        {
            return;
        }
        if (sender is not MenuItem mi)
        {
            return;
        }
        // Tag carries the language code; empty string = Auto (clear
        // override, fall back to OS detection).
        var code = mi.Tag as string;
        vm.SetUiLanguage(string.IsNullOrEmpty(code) ? null : code);
        RefreshUiLanguageCheckmarks(vm.IsUiLanguageAuto, vm.CurrentUiLanguage);
    }

    /// <summary>
    /// Walk the UI Language submenu and set ✓ next to the active
    /// entry. When <paramref name="isAuto"/> is true the "Auto" entry
    /// (empty-string Tag) gets the mark; otherwise the entry whose
    /// Tag matches <paramref name="activeCode"/> (case-insensitive)
    /// is marked. Called from <see cref="OnDataContextChanged"/> at
    /// startup and from <see cref="OnSetUiLanguageClick"/> after each
    /// menu pick.
    /// </summary>
    private void RefreshUiLanguageCheckmarks(bool isAuto, string activeCode)
    {
        foreach (var item in UiLanguageMenu.Items)
        {
            if (item is not MenuItem mi || mi.Tag is not string tagText)
            {
                continue;
            }
            bool isThisOne;
            if (string.IsNullOrEmpty(tagText))
            {
                isThisOne = isAuto;
            }
            else
            {
                isThisOne = !isAuto && string.Equals(tagText, activeCode, System.StringComparison.OrdinalIgnoreCase);
            }
            mi.Icon = isThisOne ? new TextBlock { Text = "✓" } : null;
        }
    }

    private async void OnBrowseLocalizationClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
        {
            return;
        }
        // Don't open the dialog when there's no PALOC loaded — the empty
        // grid would just confuse the user. The status footer already
        // explains why; we keep the menu item enabled so the affordance
        // stays discoverable.
        if (!vm.Localization.IsLoaded)
        {
            return;
        }
        // Copying ~180k PALOC entries takes a moment; off the UI thread.
        var searchVm = await Task.Run(() => new LocalizationSearchViewModel(vm.Localization));
        var child = new LocalizationSearchWindow
        {
            DataContext = searchVm,
        };
        child.Show(this);
    }

    /// <summary>
    /// File → Restore from Backup… opens the picker dialog. The dialog
    /// surfaces every backup currently under
    /// %LOCALAPPDATA%\CrimsonAtomtic\Backups\; click-Restore on a row
    /// fires the picker VM's RestoreRequested event which routes to
    /// <c>MainWindowViewModel.RestoreFromBackupAsync</c>. Same
    /// decoupling pattern as Browse Items / "+ Bag".
    /// </summary>
    private async void OnRestoreFromBackupClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
        {
            return;
        }
        // One picker at a time: two open pickers could start overlapping
        // restores of the same slot.
        if (_restoreWindow is { } open)
        {
            open.Activate();
            return;
        }
        // Listing walks the whole backup tree; off the UI thread.
        var entries = await Task.Run(() => vm.BackupService.ListBackups());
        if (_restoreWindow is not null)
        {
            return;
        }
        var restoreVm = new RestoreFromBackupViewModel(vm.BackupService, entries);
        restoreVm.RestoreRequested += entry => RestoreAsync(vm, entry).SafeFireAndForget(
            ex => vm.BulkOpStatus = UiText.Format("RestoreFailed", "Restore failed: {0}", ErrorText.Of(ex)));
        var dialog = new RestoreFromBackupWindow
        {
            DataContext = restoreVm,
        };
        _restoreWindow = dialog;
        dialog.Closed += (_, _) => _restoreWindow = null;
        dialog.Show(this);
    }

    /// <summary>
    /// Close every window this one owns. Tool windows hold element indices
    /// and the path of the document they opened on; once another document
    /// is loaded (Open, Save As, Restore) their writes would land in it at
    /// the wrong place, and their reads would come from the old file.
    /// </summary>
    private void CloseToolWindows()
    {
        _documentNo++;
        foreach (var owned in OwnedWindows.ToList())
        {
            owned.Close();
        }
    }

    private RestoreFromBackupWindow? _restoreWindow;
    private bool _restoreRunning;

    private async Task RestoreAsync(MainWindowViewModel vm, BackupEntry entry)
    {
        if (_restoreRunning)
        {
            return;
        }
        _restoreRunning = true;
        try
        {
            if (await ConfirmDiscardChangesAsync())
            {
                await vm.RestoreFromBackupAsync(entry);
            }
        }
        finally
        {
            _restoreRunning = false;
        }
    }

    /// <summary>
    /// Tools → Extract Icons from Game Data. Drives
    /// <see cref="IconExtractionProgressDialog"/> against the loaded
    /// LocalizationProvider, writing into the fixed
    /// <c>%LOCALAPPDATA%\CrimsonAtomtic\IconCache\</c> directory.
    /// Re-seeds the IconProvider on success so the new icons appear
    /// in already-rendered DataGrids without a restart.
    ///
    /// Degrades silently when stringinfo isn't loaded (no game install
    /// found at bootstrap). The status footer is the user-facing
    /// signal for that case.
    /// </summary>
    private async void OnExtractIconsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
        {
            return;
        }
        var loc = vm.Localization;
        if (!loc.HasStringInfo || string.IsNullOrEmpty(loc.GameRoot))
        {
            // Bootstrap didn't find the install — nothing to extract from.
            return;
        }

        // Always target the canonical IconCache root under LocalAppData.
        // IconProvider creates the directory on construction, so the
        // path is guaranteed to exist at this point.
        var cacheDir = loc.Icons.Root;
        // Icons are named by item key only; after a game update every one
        // is extracted again rather than kept from the old build.
        var stale = !CacheStamp.IsCurrent(cacheDir, loc.AssetCacheStamp);

        var result = await IconExtractionProgressDialog.RunAsync(
            owner: this,
            localization: loc,
            paz: loc.Paz,
            gameRoot: loc.GameRoot!,
            cacheDirectory: cacheDir,
            overwriteExisting: stale);
        if (result is not null && result.Failed == 0)
        {
            CacheStamp.Write(cacheDir, loc.AssetCacheStamp);
        }

        // Re-seed the icon provider so newly-written .webp files
        // appear immediately in already-rendered DataGrids — drops
        // the per-key Bitmap dict, refreshes FileCount, repaints.
        if (result is not null && result.Written > 0)
        {
            vm.RefreshIconCache();
        }
    }

    /// <summary>
    /// Tools → Set Game Install Folder. Opens an Avalonia folder picker
    /// for the user to point at their Crimson Desert install when the
    /// auto-probe didn't find it (e.g. Steam library in an unusual
    /// location, Epic install elsewhere, or assets copied out of the
    /// Game Pass WindowsApps tree). Validates the witness file before
    /// persisting; on success, the localization provider re-bootstraps
    /// against the new root so resolved-name columns light up
    /// immediately without restarting.
    /// </summary>
    private async void OnSetGameInstallFolderClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
        {
            return;
        }
        // Anchor the picker at the currently-resolved game install when
        // there is one, so the user can adjust an existing override
        // without re-navigating from drive C:\.
        IStorageFolder? startLocation = null;
        var current = vm.Localization.GameRoot;
        if (!string.IsNullOrEmpty(current) && Directory.Exists(current))
        {
            startLocation = await StorageProvider.TryGetFolderFromPathAsync(current);
        }
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = UiText.Get("PickerInstallFolderTitle", "Select Crimson Desert install folder"),
            AllowMultiple = false,
            SuggestedStartLocation = startLocation,
        });
        if (picked.Count == 0)
        {
            return;
        }
        var folder = picked[0];
        var path = folder.TryGetLocalPath();
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        // Tool windows look names up; none may run while the tables reload.
        CloseToolWindows();
        var ok = await vm.SetGameInstallRootAsync(path);
        if (!ok)
        {
            await ConfirmDialog.ShowAlertAsync(this,
                UiText.Get("SetGameInstallFolderInvalidTitle", "Invalid install folder"),
                UiText.Get("SetGameInstallFolderInvalidBody",
                    "The selected folder doesn't look like a Crimson Desert install."));
        }
    }

    // Close() runs the Closing handler and its unsaved-edits prompt; the
    // lifetime's Shutdown() would close the window without it.
    private void OnExitClick(object? sender, RoutedEventArgs e) => Close();
}
