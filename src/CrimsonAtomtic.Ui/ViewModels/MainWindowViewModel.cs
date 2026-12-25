using System.Collections.ObjectModel;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CrimsonAtomtic.Core;
using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;

namespace CrimsonAtomtic.Ui.ViewModels;

/// <summary>
/// View-model for the main window. Holds the optional loaded save plus
/// the file-open / save / edit commands. AOT-safe: every observable
/// comes from a CommunityToolkit.Mvvm source generator, no reflection.
/// </summary>
public sealed partial class MainWindowViewModel(
    ISaveLoader loader,
    IPlatformPaths paths,
    LocalizationProvider localization,
    SaveBackupService backupService,
    UiLanguageService uiLanguage) : ObservableObject
{
    /// <summary>
    /// Backup service exposed for the Restore dialog (read-only — it
    /// enumerates the on-disk backup tree). The VM owns the write side
    /// via <see cref="BackupBeforeWriteAsync"/>.
    /// </summary>
    public SaveBackupService BackupService => backupService;

    /// <summary>
    /// Localization service exposed for child view-models (e.g. the
    /// browse-localization dialog opened from the Tools menu).
    /// </summary>
    public LocalizationProvider Localization => localization;

    /// <summary>
    /// Append-only journal of "what the user changed" since the last
    /// Save / Load. Surfaced via Tools → Review changes + the
    /// close-on-dirty confirm dialog so the user knows what they're
    /// about to commit / discard.
    /// </summary>
    public ChangeJournal Journal { get; } = new ChangeJournal();

    /// <summary>
    /// Expose the active save loader for child dialogs that mutate the
    /// same handle (e.g. Rename Mercenary). The handle lives on this VM
    /// for the lifetime of the app, so handing out the reference is
    /// safe — children don't take ownership.
    /// </summary>
    internal ISaveLoader GetSaveLoader() => loader;

    /// <summary>
    /// Expose the platform-paths singleton for child dialogs that need
    /// to read / write <c>AppSettings</c> (e.g. the custom-gem-sets
    /// editor). Same instance the VM uses internally.
    /// </summary>
    internal IPlatformPaths GetPlatformPaths() => paths;

    /// <summary>
    /// Load the user's persisted custom gem sets from settings.json.
    /// Returns an empty list when the field is absent or the settings
    /// file doesn't exist yet.
    /// </summary>
    internal IReadOnlyList<CustomGemSet> LoadCustomGemSets()
    {
        var settings = AppSettingsStore.Current(paths.LocalAppDataDirectory);
        return settings.CustomGemSets ?? Array.Empty<CustomGemSet>();
    }

    /// <summary>
    /// Flip <see cref="IsDirty"/> + refresh window-title chrome when a
    /// child dialog (e.g. Rename Mercenary) has mutated the save body.
    /// Mirrors the post-edit notifications the main edit panel emits
    /// directly when the user applies a field change.
    /// </summary>
    /// <remarks>
    /// Child dialogs that own their own logging (Sockets, Rename
    /// Mercenary, etc.) call <see cref="Journal"/>.Log directly with
    /// a per-operation description, then call this method to flip
    /// the title-bar * + Save command. Callers that don't have a
    /// per-operation description can pass <paramref name="logCategory"/>
    /// + <paramref name="logSummary"/> to log a generic line at the
    /// same time.
    /// </remarks>
    internal void MarkDirtyFromExternalEdit(string? logCategory = null, string? logSummary = null)
    {
        RefreshDirty();
        OnPropertyChanged(nameof(WindowTitle));
        if (!string.IsNullOrEmpty(logCategory) && !string.IsNullOrEmpty(logSummary))
        {
            Journal.Log(logCategory, logSummary);
        }
    }

    /// <summary>
    /// When set true, the next <see cref="OnSelectedBlockChanged"/>
    /// invocation skips its fire-and-forget loader. Used by
    /// <see cref="NavigateToInventoryItemAsync"/> to drive the nav
    /// stack itself without racing against the default handler.
    /// </summary>
    private bool _suppressBlockSelectionLoad;

    private string? _loadedPath;

    /// <summary>
    /// Last-write timestamp of the file we loaded from. Captured once
    /// at load time and re-applied to every subsequent <c>WriteToFile</c>
    /// destination, so the on-disk mtime never advances past the
    /// original save. Steam Cloud uses mtime to decide which side of a
    /// sync is newer — silently bumping it would have Cloud pick the
    /// edited save over whatever the user actually wants to keep. Same
    /// reasoning for the in-game save picker, which sorts by recency.
    /// </summary>
    private DateTime? _loadedFileLastWriteTime;

    /// <summary>Currently loaded save's on-disk path, or null when no save is loaded.</summary>
    public string? LoadedPath => _loadedPath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSave))]
    [NotifyPropertyChangedFor(nameof(SchemaTypeCountText))]
    [NotifyPropertyChangedFor(nameof(TocEntryCountText))]
    [NotifyPropertyChangedFor(nameof(HmacStatusText))]
    [NotifyPropertyChangedFor(nameof(PayloadSizeText))]
    [NotifyPropertyChangedFor(nameof(UncompressedSizeText))]
    [NotifyPropertyChangedFor(nameof(WindowTitle))]
    [NotifyPropertyChangedFor(nameof(BackgroundOpacity))]
    private SaveSummary? _summary;

    /// <summary>Currently selected row in the blocks DataGrid.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedBlock))]
    private BlockSummary? _selectedBlock;

    [ObservableProperty]
    private string? _detailsError;

    /// <summary>
    /// True when the in-memory save differs from what was last loaded or
    /// written. It follows the loader's mutation version
    /// (<see cref="RefreshDirty"/>), so an edit made anywhere, a tool
    /// window included, counts.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WindowTitle))]
    private bool _isDirty;

    /// <summary>True while a save is being read in the background.</summary>
    [ObservableProperty]
    private bool _isBusy;

    // The loader's edit version when the document was last loaded or written.
    private ulong _cleanVersion;

    /// <summary>
    /// Re-derive <see cref="IsDirty"/> from the loader's edit version.
    /// Safe to call at any time; with no save loaded it clears the flag.
    /// </summary>
    public void RefreshDirty()
    {
        if (Summary is null)
        {
            IsDirty = false;
            return;
        }
        try
        {
            IsDirty = loader.GetEditVersion() != _cleanVersion;
        }
        catch (InvalidOperationException)
        {
            IsDirty = false;
        }
    }

    /// <summary>
    /// Raised when the loader holds a different document than before
    /// (Open, Save As, Restore). Windows built on the previous document
    /// must not write through the loader any more.
    /// </summary>
    public event Action? DocumentReplaced;

    // Counts the documents opened: a command that waited for the write gate
    // tells by it whether the save it was given for is still the open one.
    private ulong _documentNumber;

    /// <summary>
    /// Changes whenever the save's content does, and with the document:
    /// compare it for equality only. Tool windows read it before a scan and
    /// compare before they write.
    /// </summary>
    /// <remarks>
    /// The loader's own version starts at 0 for each document. An edit that
    /// waited while another save was opened would take that 0 for the one it
    /// read from the previous save, so the document's number goes on top.
    /// </remarks>
    internal ulong CurrentMutationVersion()
    {
        try
        {
            return (_documentNumber << 48) + loader.GetMutationVersion();
        }
        catch (InvalidOperationException)
        {
            return 0;
        }
    }

    private void AnnounceNewDocument()
    {
        _documentNumber++;
        _structuralWarningAcknowledged = false;
        DocumentReplaced?.Invoke();
    }

    // The mutation version the main view's rows were built from. Rows address
    // their element by index, so they may be written through while it is current.
    private ulong _viewVersion;

    // The version a refresh of the view last failed at, so the poll does not
    // repeat the same failing read every second.
    private ulong? _refreshFailedAt;

    /// <summary>
    /// Record the version the view was built from. Read it before the block:
    /// a write that lands between the two then leaves the view stale, not
    /// wrongly current.
    /// </summary>
    private void StampViewVersion(ulong builtFrom)
    {
        _viewVersion = builtFrom;
        _refreshFailedAt = null;
    }

    /// <summary>
    /// Whether the save changed since the view was built, so that an index
    /// taken from the navigation stack may name another element.
    /// </summary>
    private bool IsViewStale() => CurrentMutationVersion() != _viewVersion;

    /// <summary>Say that nothing was written, and show the save as it now is.</summary>
    private void RefuseStaleView()
    {
        BulkOpStatus = SaveChangedMeanwhileText();
        RefreshSelectedBlockSilently();
    }

    /// <summary>
    /// For a command that found another save open once it held the write gate.
    /// Such a command notes <see cref="_documentNumber"/> when it is given.
    /// Shown here too, because opening a save closes the tool windows.
    /// </summary>
    internal string RefuseForAnotherSave() => BulkOpStatus = UiText.Get("AnotherSaveOpened",
        "The save was replaced by another one that was opened meanwhile. Nothing was written.");

    private static string SaveChangedMeanwhileText() => UiText.Get("SaveChangedMeanwhile",
        "The save was changed in another window meanwhile. Nothing was written; try again.");

    /// <summary>
    /// Rebuild the main view when the save changed since its rows were
    /// built, which happens when a tool window writes: list rows address
    /// elements by index, and an insert or remove elsewhere shifts them.
    /// The main window's own edits refresh the view themselves and stamp
    /// the version, so this only fires for changes made elsewhere. Skipped
    /// while a deferred batch is open.
    /// </summary>
    public void RefreshViewIfChangedElsewhere()
    {
        if (Summary is null)
        {
            return;
        }
        try
        {
            if (loader.IsDeferredRedecodeOpen())
            {
                return;
            }
            var now = CurrentMutationVersion();
            if (now == _viewVersion || now == _refreshFailedAt)
            {
                return;
            }
        }
        catch (InvalidOperationException)
        {
            return;
        }
        RefreshSelectedBlockSilently();
    }

    /// <summary>Whether closing or replacing the document would lose edits.</summary>
    public bool HasUnsavedChanges
    {
        get
        {
            RefreshDirty();
            return IsDirty;
        }
    }

    private void MarkClean()
    {
        _cleanVersion = loader.GetEditVersion();
        IsDirty = false;
        Journal.Clear();
    }

    /// <summary>
    /// Live text filter for <see cref="VisibleBlocks"/>. Empty / null
    /// shows everything. Matches against the block's class name and
    /// its TOC index — covers both "I know the type of block I'm
    /// looking for" (typing "Inventory" jumps to InventorySaveData)
    /// and "I know the row number" (typing "1106" jumps directly).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BlocksFilterCountText))]
    private string? _blocksFilter;

    /// <summary>
    /// Live text filter for <see cref="VisibleFields"/>. Empty / null
    /// shows everything. Applies only when <see cref="IsShowingFields"/>.
    /// Matches against field name, type name, raw display value, and
    /// the resolved item name (so typing "gold" in a block with item
    /// references highlights the row showing "Gold").
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FieldsFilterCountText))]
    private string? _fieldsFilter;

    /// <summary>
    /// Live text filter for <see cref="VisibleElements"/>. Empty /
    /// null shows everything. Applies only when
    /// <see cref="IsShowingElements"/>. Matches against class name,
    /// raw ItemKey, and resolved item name — covers both "I know
    /// the key" and "I know the name" workflows.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ElementsCountText))]
    private string? _elementsFilter;

    /// <summary>
    /// Field selected in the field-detail DataGrid. The View binds the
    /// inline edit panel below the DataGrid to this row, so users edit by
    /// click-to-select + type, not via DataGrid cell-edit mode.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditPanelVisible))]
    [NotifyPropertyChangedFor(nameof(SelectedFieldTypeHint))]
    [NotifyPropertyChangedFor(nameof(CanFillSelectedFieldToMaxStack))]
    [NotifyPropertyChangedFor(nameof(SelectedFieldMaxStackHintText))]
    [NotifyPropertyChangedFor(nameof(IsSelectedFieldCharacterKey))]
    [NotifyPropertyChangedFor(nameof(IsSelectedFieldItemKey))]
    [NotifyCanExecuteChangedFor(nameof(FillSelectedFieldToMaxStackCommand))]
    private FieldRowViewModel? _selectedField;

    /// <summary>
    /// True when the currently-selected field is a scalar typed as
    /// <c>CharacterKey</c>. The edit panel binds the "Pick
    /// character…" button's visibility here — it surfaces only for
    /// fields the picker dialog can meaningfully fill.
    /// </summary>
    public bool IsSelectedFieldCharacterKey =>
        SelectedField is { IsEditable: true, TypeName: "CharacterKey" };

    /// <summary>
    /// True when the selected scalar is typed <c>ItemKey</c>: the edit panel
    /// shows "Pick item…" for it.
    /// </summary>
    public bool IsSelectedFieldItemKey =>
        SelectedField is { IsEditable: true, TypeName: SaveSchemaNames.ItemKeyType };

    /// <summary>True when the selected <c>ItemKey</c> is a socket's: its picker lists gems.</summary>
    public bool IsSelectedFieldSocketGem =>
        IsSelectedFieldItemKey
        && string.Equals(CurrentBlock?.ClassName, SaveSchemaNames.ItemSocketSaveData, StringComparison.Ordinal);

    /// <summary>
    /// Element selected in the element-picker DataGrid. Two-way binding
    /// lets the View highlight the row the user clicks AND lets the VM
    /// restore the previously-drilled element when popping back through
    /// the breadcrumb.
    /// </summary>
    [ObservableProperty]
    private ElementRowViewModel? _selectedElement;

    /// <summary>
    /// True when the current nav top is an ItemSaveData element list, so
    /// the Add-Item picker can clone-and-patch a new item into it. Drives
    /// the picker's top action bar (enabled state) + the per-row
    /// "Add Item…" button. Recomputed on every nav change and whenever
    /// <see cref="SelectedElement"/> changes (the clone template).
    /// </summary>
    [ObservableProperty]
    private bool _canAddItemToCurrentList;

    /// <summary>
    /// Live clone-source display name for the picker's top bar (the
    /// selected donor row's resolved name, e.g. <c>"Bullet / 子彈"</c>), or
    /// <c>null</c> when nothing is selected (first-row fallback) or adding
    /// isn't possible. The picker composes the full localized phrase from
    /// this name so each language controls word order.
    /// </summary>
    [ObservableProperty]
    private string? _addItemSourceName;

    /// <summary>
    /// Recompute <see cref="CanAddItemToCurrentList"/> +
    /// <see cref="AddItemSourceName"/> from the current nav top and
    /// <see cref="SelectedElement"/>. Mirrors the eligibility + clone-
    /// template logic in <see cref="AddItemToCurrentListAsync"/> so the
    /// picker's live bar matches what an Add will actually do.
    /// </summary>
    private void RecomputeAddItemTarget()
    {
        if (_navStack.Count > 0
            && _navStack.Peek() is ElementsFrame parent
            && parent.Elements.Count > 0
            && string.Equals(parent.Elements[0].ClassName, SaveSchemaNames.ItemSaveData, StringComparison.Ordinal))
        {
            CanAddItemToCurrentList = true;
            // Prefer the selected row (the clone donor); null = first-row
            // fallback, matching AddItemToCurrentListAsync.
            if (SelectedElement is { Block: not null } selRow)
            {
                AddItemSourceName = string.IsNullOrEmpty(selRow.ResolvedName)
                    ? selRow.KeyText
                    : selRow.ResolvedName;
            }
            else
            {
                AddItemSourceName = null;
            }
        }
        else
        {
            CanAddItemToCurrentList = false;
            AddItemSourceName = null;
        }
    }

    partial void OnSelectedElementChanged(ElementRowViewModel? value) => RecomputeAddItemTarget();

    /// <summary>
    /// Raised after a pop-back when the VM has restored selection but
    /// the View still needs to scroll the row into the viewport.
    /// Subscribed once by <c>MainWindow</c>'s code-behind, which calls
    /// <c>DataGrid.ScrollIntoView</c> on the appropriate grid. Stays
    /// outside the observable-property machinery because Avalonia
    /// DataGrid doesn't expose ScrollIntoView as a bindable property.
    /// </summary>
    public event Action<FieldRowViewModel>? FieldScrollRequested;

    /// <summary>Counterpart of <see cref="FieldScrollRequested"/> for the elements DataGrid.</summary>
    public event Action<ElementRowViewModel>? ElementScrollRequested;

    /// <summary>
    /// Async confirmation callback (title, message) → user-said-yes.
    /// Provided by <c>MainWindow</c>'s code-behind via
    /// <c>ConfirmDialog.ShowAsync</c> so the VM doesn't depend
    /// on Avalonia Window types. Null when no view is attached
    /// (headless test scenarios). A flow that cannot do without the
    /// answer then aborts; one that only warns (the structural-edit
    /// notice before a save, a present zero, making a field absent)
    /// goes ahead. Property (not field) so CA1051 stays happy.
    /// </summary>
    public Func<string, string, Task<bool>>? ConfirmRequested { get; set; }

    /// <summary>
    /// Async one-button info / refusal alert callback (title, message).
    /// Provided by <c>MainWindow</c>'s code-behind via
    /// <c>ConfirmDialog.ShowAlertAsync</c>. Null in headless
    /// test scenarios, in which case the refusal path silently falls
    /// back to <see cref="BulkOpStatus"/> only.
    /// </summary>
    public Func<string, string, Task>? AlertRequested { get; set; }

    /// <summary>
    /// Status footer text for the most recent bulk operation —
    /// "Filled 168 stacks." / "Bulk fill cancelled." etc. Lives in
    /// <see cref="DetailsError"/>'s sibling slot so it doesn't fight
    /// for screen real estate. Cleared on the next navigation.
    /// </summary>
    [ObservableProperty]
    private string? _bulkOpStatus;

    /// <summary>
    /// True when the left-side Save Summary panel is collapsed to a
    /// narrow rail. Toggled via <see cref="ToggleSummaryCollapsed"/>;
    /// the View binds the summary <c>ColumnDefinition</c>'s
    /// <c>Width</c> through <see cref="SummaryColumnWidth"/> and the
    /// inner content's <c>IsVisible</c> to
    /// <see cref="IsSummaryExpanded"/>. State persists in
    /// <see cref="AppSettings.SummaryCollapsed"/>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SummaryColumnWidth))]
    [NotifyPropertyChangedFor(nameof(IsSummaryExpanded))]
    [NotifyPropertyChangedFor(nameof(SummaryToggleGlyph))]
    private bool _isSummaryCollapsed
        = AppSettingsStore.Current(paths.LocalAppDataDirectory).SummaryCollapsed ?? false;

    /// <summary>Inverse of <see cref="IsSummaryCollapsed"/> — easier to bind for visibility.</summary>
    public bool IsSummaryExpanded => !IsSummaryCollapsed;

    /// <summary>
    /// Grid column width for the summary panel: a fixed 36px rail
    /// when collapsed, 320px when expanded. The narrow-rail width is
    /// just enough for the toggle button plus a comfortable margin —
    /// users get back ~280px of horizontal room for the main grids.
    /// </summary>
    public Avalonia.Controls.GridLength SummaryColumnWidth =>
        IsSummaryCollapsed
            ? new Avalonia.Controls.GridLength(36)
            : new Avalonia.Controls.GridLength(320);

    /// <summary>Chevron glyph shown on the toggle button — direction matches the action.</summary>
    public string SummaryToggleGlyph => IsSummaryCollapsed ? "»" : "«";

    /// <summary>
    /// Toggle the summary panel between expanded and collapsed.
    /// Persists the new state to <c>settings.json</c> so the next
    /// launch picks up the user's preference.
    /// </summary>
    [RelayCommand]
    public void ToggleSummaryCollapsed()
    {
        IsSummaryCollapsed = !IsSummaryCollapsed;
        AppSettingsStore.UpdateAsync(paths.LocalAppDataDirectory, s => s with { SummaryCollapsed = IsSummaryCollapsed }).SafeFireAndForget();
    }

    /// <summary>
    /// Base font size for the main window, in points. Avalonia
    /// cascades the Window's <c>FontSize</c> through the visual
    /// tree, so this affects every label / DataGrid cell / menu item
    /// in one shot. Driven through <see cref="SetFontSize"/> which
    /// clamps to <see cref="AppSettings.MinFontSize"/>..
    /// <see cref="AppSettings.MaxFontSize"/> and persists.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusBarFontSize))]
    private double _fontSize = Math.Clamp(
        AppSettingsStore.Current(paths.LocalAppDataDirectory).FontSize ?? AppSettings.DefaultFontSize,
        AppSettings.MinFontSize, AppSettings.MaxFontSize);

    /// <summary>
    /// Derived font size for the bottom status footer. Kept ~15%
    /// smaller than the body so the footer stays visually secondary
    /// (it carries lower-priority info — localization stats, icon
    /// cache state, transient bulk-op messages) but still scales
    /// when the user picks a larger base size.
    /// </summary>
    public double StatusBarFontSize => Math.Round(FontSize * 0.85, 1);

    /// <summary>Discrete font-size presets exposed by the Tools menu.</summary>
    public static IReadOnlyList<double> FontSizePresets { get; } =
        new[] { 10.0, 12.0, 13.0, 14.0, 16.0, 18.0, 20.0 };

    /// <summary>
    /// Apply a new font size and persist it. Values outside the
    /// supported range are clamped silently — protects against a
    /// hand-edited settings.json that would otherwise leave the UI
    /// unusable.
    /// </summary>
    public void SetFontSize(double size)
    {
        var clamped = Math.Clamp(size, AppSettings.MinFontSize, AppSettings.MaxFontSize);
        if (Math.Abs(FontSize - clamped) < 0.01)
        {
            return;
        }
        FontSize = clamped;
        AppSettingsStore.UpdateAsync(paths.LocalAppDataDirectory, s => s with { FontSize = clamped }).SafeFireAndForget();
    }

    /// <summary>
    /// Backing store for every TOC block loaded from the save. The
    /// blocks DataGrid binds to <see cref="VisibleBlocks"/>, which is
    /// the filtered projection. Mutating <see cref="BlocksFilter"/>
    /// re-derives the visible set without touching this list.
    /// </summary>
    private readonly List<BlockSummary> _allBlocks = [];

    public ObservableCollection<BlockSummary> VisibleBlocks { get; } = [];

    public bool HasSave => Summary is not null;

    public bool HasSelectedBlock => SelectedBlock is not null;

    public string SchemaTypeCountText => Summary is null ? "" : Summary.SchemaTypeCount.ToString("N0");
    public string TocEntryCountText => Summary is null ? "" : Summary.TocEntryCount.ToString("N0");
    public string HmacStatusText => Summary is null ? ""
        : Summary.HmacOk ? UiText.Get("HmacVerified", "verified") : UiText.Get("HmacFailed", "FAILED");
    public string PayloadSizeText => Summary is null ? "" : $"{Summary.PayloadSize:N0} bytes";
    public string UncompressedSizeText => Summary is null ? "" : $"{Summary.UncompressedSize:N0} bytes";

    /// <summary>
    /// Opacity for the Logo.jpg watermark behind the window. Prominent
    /// on the empty splash state (~50 %) so it reads as the app's
    /// landing image, drops to a faint watermark (~7 %) once a save is
    /// loaded so the DataGrid content stays readable.
    /// </summary>
    public double BackgroundOpacity => HasSave ? 0.07 : 0.50;

    /// <summary>Window title — appends a "*" marker when the save has unsaved edits.</summary>
    public string WindowTitle
    {
        get
        {
            const string app = "CrimsonAtomtic";
            if (_loadedPath is null)
            {
                return $"{app} {AppVersion}";
            }
            var name = Path.GetFileName(_loadedPath);
            var prefix = IsDirty ? "*" : "";
            return $"{prefix}{name} — {app} {AppVersion}";
        }
    }

    /// <summary>
    /// Application version string from assembly metadata, e.g. "v2.00.01.42".
    /// Minor + patch are zero-padded to two digits so the displayed version
    /// mirrors the game data version format ("2.00.xx") — major.minor track
    /// the game (see CrimsonAtomtic.Ui.csproj sync convention), patch is the
    /// editor's own release counter. The padding is what keeps game 2.00
    /// readable: the assembly version is 2.0.1.N, which would otherwise show
    /// as "v2.0.1.42" and not match the game's own "2.00" spelling. The 4th digit is the build number baked
    /// in from build_number.txt at compile time. Uses GetEntryAssembly rather
    /// than GetExecutingAssembly because Native AOT single-file publish trims
    /// the latter to a versionless name.
    /// </summary>
    public static string AppVersion { get; } = GetAppVersion();

    private static string GetAppVersion()
    {
        var ver = Assembly.GetEntryAssembly()?.GetName().Version;
        return ver is not null
            ? string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"v{ver.Major}.{ver.Minor:D2}.{ver.Build:D2}.{ver.Revision}")
            : "";
    }

    // ── Navigation ──────────────────────────────────────────────────────────
    //
    // Field-level inspection supports drilling into nested data:
    //   - object_locator fields with an inline child  → push a BlockFrame
    //   - object_list fields                          → push an ElementsFrame
    //                                                   (a chooser that lists
    //                                                    each element)
    //   - clicking an element in an ElementsFrame     → push a BlockFrame
    //
    // The Breadcrumb collection mirrors the stack, root → leaf. Clicking a
    // breadcrumb entry pops back to that depth.
    //
    // Scalars are editable at every depth: each frame carries the path from
    // its top-level block, and the C ABI's path-addressed setters patch the
    // nested body region it names.

    private readonly Stack<NavFrame> _navStack = new();

    private readonly List<FieldRowViewModel> _allFields = [];
    private readonly List<ElementRowViewModel> _allElements = [];
    public ObservableCollection<FieldRowViewModel> VisibleFields { get; } = [];
    public ObservableCollection<ElementRowViewModel> VisibleElements { get; } = [];
    public ObservableCollection<BreadcrumbItem> Breadcrumb { get; } = [];

    public bool IsShowingFields => _navStack.Count > 0 && _navStack.Peek() is BlockFrame;
    public bool IsShowingElements => _navStack.Count > 0 && _navStack.Peek() is ElementsFrame;

    public BlockDetails? CurrentBlock => (_navStack.Count > 0 && _navStack.Peek() is BlockFrame b) ? b.Block : null;
    public bool CanGoBack => _navStack.Count > 1;

    public string MaskBytesText => CurrentBlock?.MaskBytesHex ?? "";
    public string TrailingPadText =>
        string.IsNullOrEmpty(CurrentBlock?.TrailingPadHex) ? UiText.Get("ValueNone", "(none)") : CurrentBlock.TrailingPadHex;
    public string UndecodedRangesText
    {
        get
        {
            var ranges = CurrentBlock?.UndecodedRanges;
            if (ranges is null || ranges.Count == 0)
            {
                return UiText.Get("ValueNone", "(none)");
            }
            return string.Join(", ", ranges.Select(r => $"[{r[0]:N0}..{r[1]:N0})"));
        }
    }

    public string FieldsFilterCountText =>
        !IsShowingFields || _allFields.Count == 0 ? string.Empty
        : UiText.Format("CountOf", "{0:N0} of {1:N0}", VisibleFields.Count, _allFields.Count);

    public string ElementsCountText
    {
        get
        {
            if (!IsShowingElements)
            {
                return string.Empty;
            }
            var total = _allElements.Count;
            var visible = VisibleElements.Count;
            return string.IsNullOrEmpty(ElementsFilter)
                ? UiText.Format("ElementCount", "{0:N0} element(s)", total)
                : UiText.Format("ElementCountFiltered", "{0:N0} of {1:N0} element(s)", visible, total);
        }
    }

    /// <summary>Edit panel is shown when the user has selected an editable scalar field.</summary>
    public bool IsEditPanelVisible => SelectedField is { IsEditable: true };

    /// <summary>
    /// Type-tag hint shown in the edit panel, e.g. "u32" or "f64".
    /// For absent fields, suffix " (absent — Apply makes present)" so
    /// the user understands the click flips the presence bit, not just
    /// writes a value. The TextBox's placeholder text uses the same
    /// string, so an empty textbox spells out what's about to happen.
    /// </summary>
    public string SelectedFieldTypeHint =>
        SelectedField is not { } f ? string.Empty :
        f.Present       ? f.TypeTag :
        UiText.Format("FieldAbsentHint", "{0} (absent — Apply makes it present; absent is not 0)", f.TypeTag);

    /// <summary>
    /// True when the currently-selected scalar field can be filled
    /// with its item's <c>max_stack_count</c>. Requires:
    /// <list type="number">
    ///   <item>An editable scalar selected.</item>
    ///   <item>An integer-shaped tag (u8/u16/u32/u64) so the result
    ///         fits — max_stack values can hit 6+ digits.</item>
    ///   <item>A peer <c>ItemKey</c> field on the same block.</item>
    ///   <item>The iteminfo bridge has a <c>max_stack_count</c> entry
    ///         for that item key.</item>
    /// </list>
    /// </summary>
    public bool CanFillSelectedFieldToMaxStack => TryGetSelectedFieldMaxStack(out _);

    /// <summary>
    /// Right-aligned hint shown next to the Set-to-max button, e.g.
    /// <c>"Backpack stack: 999"</c>. Empty when no max-stack is
    /// available for the current selection.
    /// </summary>
    public string SelectedFieldMaxStackHintText =>
        TryGetSelectedFieldMaxStack(out var max)
            ? UiText.Format("MaxStackHint", "max stack: {0:N0}", max)
            : string.Empty;

    /// <summary>
    /// Find the max_stack_count value for the currently-selected
    /// field by locating its peer ItemKey on the same BlockFrame.
    /// Returns false when any link in the chain is missing.
    /// </summary>
    private bool TryGetSelectedFieldMaxStack(out ulong maxStack)
    {
        maxStack = 0;
        // Only the stack count has a max stack; offering it on another
        // integer of the item (its endurance, its slot) would pre-fill a
        // meaningless value.
        if (SelectedField is not { IsEditable: true, Name: SaveSchemaNames.StackCount } sel)
        {
            return false;
        }
        // Only sensible for integer-shaped scalars. f32/f64/bool/bytes
        // don't have a "fill to stack count" interpretation.
        if (sel.TypeTag is not ("u8" or "u16" or "u32" or "u64"
                                or "i8" or "i16" or "i32" or "i64"))
        {
            return false;
        }
        if (_navStack.Count == 0 || _navStack.Peek() is not BlockFrame top)
        {
            return false;
        }
        // Find a peer ItemKey on the same block. The conventional
        // shape is ItemSaveData with _itemKey + _stackCount as
        // sibling scalars.
        uint? itemKey = null;
        foreach (var f in top.Block.Fields)
        {
            if (f.TypeName != "ItemKey"
                || (f.Kind != "fixed_prefix" && f.Kind != "fixed_suffix"))
            {
                continue;
            }
            if (!ScalarFieldEditing.TryParse(f.Value, out var raw, out var tag)
                || tag != "u32"
                || !uint.TryParse(raw, System.Globalization.NumberStyles.Integer,
                                  System.Globalization.CultureInfo.InvariantCulture, out var k))
            {
                continue;
            }
            itemKey = k;
            break;
        }
        if (itemKey is not { } id)
        {
            return false;
        }
        var resolved = localization.GetItemMaxStackCount(id);
        if (resolved is not { } v || v == 0)
        {
            return false;
        }
        maxStack = v;
        return true;
    }

    /// <summary>
    /// Pre-fills the selected field's edit textbox with the peer
    /// ItemKey's <c>max_stack_count</c>. Deliberately doesn't auto-
    /// commit — the user reviews the value (and the resulting Apply
    /// is the single explicit "yes, write this" gesture).
    /// <para>
    /// The RawText assignment is deferred one dispatcher tick because
    /// Avalonia 12 has a "first click is a no-op" pattern when a
    /// focused TextBox is bound to the property being mutated: the
    /// VM-side property *does* change on the first click, but the
    /// focused TextBox doesn't repaint until something else (a second
    /// click, a focus loss) prods it. Posting to the dispatcher at
    /// Background priority lets the focus / binding events from the
    /// button click settle before the value lands, so the redraw
    /// fires on the next layout pass without needing a second click.
    /// </para>
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanFillSelectedFieldToMaxStack))]
    private void FillSelectedFieldToMaxStack()
    {
        if (SelectedField is not { } sel || !TryGetSelectedFieldMaxStack(out var max))
        {
            return;
        }
        var newText = max.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Avalonia.Threading.Dispatcher.UIThread.Post(
            () => sel.RawText = newText,
            Avalonia.Threading.DispatcherPriority.Background);
    }

    /// <summary>
    /// Replace the loaded block set: stashes the full list in
    /// <see cref="_allBlocks"/>, resets the filter, and re-derives
    /// <see cref="VisibleBlocks"/>. Both Load and Save As path through
    /// here so the two flows can't drift.
    /// </summary>
    private void ReplaceBlocks(IReadOnlyList<BlockSummary>? blocks)
    {
        _allBlocks.Clear();
        if (blocks is not null)
        {
            _allBlocks.AddRange(blocks);
        }
        BlocksFilter = null;
        ApplyBlocksFilter();
    }

    partial void OnSelectedBlockChanged(BlockSummary? value)
    {
        if (_suppressBlockSelectionLoad)
        {
            // External navigator (e.g. Find Items goto) is driving
            // the load + stack push itself; skip the default
            // fire-and-forget worker so we don't race against it and
            // overwrite its deeper stack with a shallow root frame.
            // The navigator handles ClearNavigation + PushFrame
            // itself.
            return;
        }
        ClearNavigation();
        if (value is null || _loadedPath is null)
        {
            return;
        }
        // Fire-and-forget: LoadBlockDetails for large blocks (e.g.
        // QuestSaveData with 4341 missions) costs ~1-2 s on first hit
        // because Rust serializes the whole block tree to JSON and C#
        // deserializes it back. Running it on the UI thread freezes
        // the window; a Task.Run worker keeps clicks responsive. Cache
        // hits return in microseconds so the Task.Run overhead is
        // negligible there too. SafeFireAndForget observes the task so a
        // fault is traced instead of crashing the process; the method's
        // own try/catch remains the primary error path.
        LoadSelectedBlockAsync(value, _loadedPath).SafeFireAndForget();
    }

    /// <summary>
    /// Worker for <see cref="OnSelectedBlockChanged"/>: fetches block
    /// details on a thread-pool thread, then pushes the root frame on
    /// the UI thread via Avalonia's synchronization context.
    /// </summary>
    /// <remarks>
    /// Race guard: the user can click a different row while this is
    /// awaiting. When the awaited fetch completes we re-check that
    /// <see cref="MainWindowViewModel.SelectedBlock"/> is still the
    /// block we started loading; if not, the result is dropped silently
    /// and the more-recent click's worker is left to handle the new
    /// selection.
    /// </remarks>
    private async Task LoadSelectedBlockAsync(BlockSummary requested, string loadedPath)
    {
        BlockDetails details;
        ulong builtFrom;
        try
        {
            (details, builtFrom) = await Task.Run(() => ReadTopBlock(loadedPath, requested.Index))
                .ConfigureAwait(true);
        }
        catch (CrimsonSaveException ex)
        {
            if (ReferenceEquals(SelectedBlock, requested))
            {
                DetailsError = ErrorText.Of(ex);
            }
            return;
        }

        if (!ReferenceEquals(SelectedBlock, requested))
        {
            return;
        }
        PushRootFrame(details, builtFrom);
    }

    /// <summary>
    /// A top-level block and the version it was read at, for
    /// <see cref="PushRootFrame"/>. Call it off the UI thread: both reads wait
    /// for a write under way.
    /// </summary>
    private (BlockDetails Top, ulong BuiltFrom) ReadTopBlock(string path, int blockIndex)
    {
        var builtFrom = CurrentMutationVersion();
        return (loader.LoadBlockDetails(path, blockIndex), builtFrom);
    }

    partial void OnFieldsFilterChanged(string? value) => ApplyFieldsFilter();

    partial void OnElementsFilterChanged(string? value) => ApplyElementsFilter();

    partial void OnBlocksFilterChanged(string? value) => ApplyBlocksFilter();

    partial void OnIsDirtyChanged(bool value)
    {
        SaveCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Apply the edit currently sitting in <paramref name="row"/>'s
    /// <see cref="FieldRowViewModel.RawText"/>. Encodes per type tag,
    /// pushes the bytes through <see cref="ISaveLoader.SetScalarField"/>,
    /// and on success re-reads the block to refresh every field's display
    /// value (a single mutation can ripple into peer fields via the schema).
    /// On failure, leaves the raw text intact and stamps
    /// <see cref="FieldRowViewModel.EditError"/>.
    /// </summary>
    /// <remarks>
    /// No special-case guard for <c>MissionStateData._state ← 5</c> /
    /// <c>_completedTime</c> promotions any more — the dedicated
    /// "Mark Challenge Complete" command (with the engine-faithful
    /// alertHistory recipe) carries its own warning, and bare-row
    /// edits to those fields are now treated as expert-mode raw edits
    /// without an extra prompt.
    /// </remarks>
    [RelayCommand]
    private async Task CommitFieldEditAsync(FieldRowViewModel? row)
    {
        var block = SelectedBlock;
        if (row is null || !row.IsEditable || _loadedPath is null || block is null)
        {
            return;
        }
        // Picking unset is the confirmation, unless the game was never seen
        // leaving this field absent.
        if (row.SelectedChoice is { RawValue: null })
        {
            if (row.Present)
            {
                await MakeAbsentAsync(row, confirm: row.ConfirmUnset);
            }
            return;
        }
        if (!ScalarFieldEditing.TryEncode(row.TypeTag, row.RawText, out var bytes, out var err))
        {
            row.EditError = err;
            return;
        }
        BulkOpStatus = null;
        var readAt = _viewVersion;
        // Absent and zero are different states: the game stores a default by
        // leaving the field absent (an unopened socket count, an undyed slot),
        // so writing a present zero makes a shape it never writes.
        if (!row.Present && bytes.All(b => b == 0) && ConfirmRequested is { } ask
            && !await ask(UiText.Get("AbsentZeroTitle", "Write a present zero?"),
                UiText.Format("AbsentZeroBody",
                    "{0} is absent. The game stores this field's default by leaving it absent, which is not the "
                    + "same as a present 0.\n\nWrite a present 0 anyway?", row.Name)))
        {
            return;
        }
        try
        {
            // Path-addressed FFI: empty path collapses to a top-level mutation,
            // non-empty walks into locator children / list elements.
            //
            // Two routes depending on the field's current presence:
            //  - Present scalar → SetScalarField (in-place byte patch over
            //    the existing field bytes; mask unchanged).
            //  - Absent scalar → SetScalarFieldPresent with makePresent=true
            //    (flips the mask bit AND fills the freshly-allocated bytes
            //    with `bytes`; encoder rewrites the block's body and all
            //    cascading TOC offsets in one pass).
            var pathArr = row.EnclosingPath is PathStep[] a ? a : row.EnclosingPath.ToArray();
            var present = row.Present;
            if (!await WriteFieldAsync(row, readAt, () =>
                {
                    if (present)
                    {
                        loader.SetScalarField(block.Index, pathArr, row.FieldIndex, bytes);
                    }
                    else
                    {
                        loader.SetScalarFieldPresent(
                            block.Index, pathArr, row.FieldIndex,
                            makePresent: true, bytes);
                    }
                }))
            {
                return;
            }
        }
        catch (CrimsonSaveException ex)
        {
            row.EditError = ErrorText.Of(ex);
            return;
        }

        // Capture the pre-mutation display value for the journal —
        // FieldRowViewModel.DisplayValue carries the formatted "<val> <tag>"
        // string that's about to be replaced. We log here (after the FFI
        // call succeeded but before refreshing the row) so the journal
        // captures the "before" exactly as the user saw it.
        var preEditValue = row.DisplayValue;

        // Re-fetch the top-level block; refresh every nav frame so popping
        // back via breadcrumb shows fresh values (the mutation may ripple
        // across peer fields via the schema). Each existing FieldRowViewModel
        // gets its DisplayValue updated in place so the DataGrid keeps its
        // scroll position and the user's selection.
        // The edit landed: account for it before re-reading, so a failed
        // re-read cannot leave a changed document that does not look dirty.
        IsDirty = true;
        var fieldEditFrom = row.Present
            ? preEditValue
            : UiText.Get("JournalFieldEditAbsentWord", "absent");
        Journal.Log(UiText.Get("JournalCatFieldEdit", "Field edit"),
            UiText.Format("JournalFieldEdit", "{0}.{1}: {2} → {3} <{4}>",
                block.ClassName, row.Name, fieldEditFrom, row.RawText, row.TypeTag));
        OnPropertyChanged(nameof(WindowTitle));
        RefreshAfterEdit(block.Index, row);
        // The "(absent — Apply makes present)" suffix on SelectedFieldTypeHint
        // depends on SelectedField.Present, which may have just flipped from
        // false → true. The accessor doesn't observe nested property changes,
        // so prod it manually here.
        OnPropertyChanged(nameof(SelectedFieldTypeHint));
    }

    /// <summary>
    /// Flip a currently-present scalar field to absent. Mirrors the
    /// "absent → present" path that <see cref="CommitFieldEditAsync"/> handles
    /// via <c>SetScalarFieldPresent(makePresent: true, …)</c>, but for
    /// the reverse direction with an empty initial-bytes span. Only
    /// reachable when the selected field is editable AND currently
    /// present — the inline edit panel's button is hidden otherwise.
    /// </summary>
    /// <remarks>
    /// The previously-stored byte content is dropped (the mask bit flips
    /// and the field's payload region is removed from the block). To
    /// restore it, the user types a fresh value and clicks Apply —
    /// <see cref="CommitFieldEditAsync"/> takes the absent → present path
    /// once <see cref="FieldRowViewModel.Present"/> is false.
    /// </remarks>
    [RelayCommand]
    private Task MakeFieldAbsentAsync(FieldRowViewModel? row) => MakeAbsentAsync(row, confirm: true);

    private async Task MakeAbsentAsync(FieldRowViewModel? row, bool confirm)
    {
        var block = SelectedBlock;
        if (row is null || !row.IsEditable || !row.Present
            || _loadedPath is null || block is null)
        {
            return;
        }
        BulkOpStatus = null;
        var readAt = _viewVersion;
        if (confirm && ConfirmRequested is { } ask
            && !await ask(UiText.Get("MakeAbsentTitle", "Make this field absent?"),
                UiText.Format("MakeAbsentBody",
                    "Removes {0} from the save; the game then reads its default. Some fields must be present "
                    + "for the game to load the save (an item's key, for example).\n\nMake it absent?", row.Name)))
        {
            return;
        }
        try
        {
            var pathArr = row.EnclosingPath is PathStep[] a ? a : row.EnclosingPath.ToArray();
            if (!await WriteFieldAsync(row, readAt, () => loader.SetScalarFieldPresent(
                    block.Index, pathArr, row.FieldIndex,
                    makePresent: false, ReadOnlySpan<byte>.Empty)))
            {
                return;
            }
        }
        catch (CrimsonSaveException ex)
        {
            row.EditError = ErrorText.Of(ex);
            return;
        }
        IsDirty = true;
        Journal.Log(UiText.Get("JournalCatFieldEdit", "Field edit"),
            UiText.Format("JournalFieldMadeAbsent", "{0}.{1}: made absent", block.ClassName, row.Name));
        OnPropertyChanged(nameof(WindowTitle));
        RefreshAfterEdit(block.Index, row);
        OnPropertyChanged(nameof(SelectedFieldTypeHint));
    }

    /// <summary>
    /// Run one field write off the UI thread. False, with nothing written,
    /// when the save changed since <paramref name="readAt"/>, the version the
    /// row was built from: the field's path holds element indices, which may
    /// have moved.
    /// </summary>
    private async Task<bool> WriteFieldAsync(FieldRowViewModel row, ulong readAt, Action write)
    {
        using var writeGate = await WriteGate.EnterAsync().ConfigureAwait(true);
        if (CurrentMutationVersion() != readAt)
        {
            row.EditError = SaveChangedMeanwhileText();
            // The row goes with the next refresh of the view; the status stays.
            BulkOpStatus = row.EditError;
            return false;
        }
        await Task.Run(write).ConfigureAwait(true);
        return true;
    }

    /// <summary>
    /// Re-read block <paramref name="blockIndex"/> after an edit and refresh
    /// the open frames in place. A failed read shows in the details pane
    /// instead of escaping the edit command.
    /// </summary>
    private void RefreshAfterEdit(int blockIndex, FieldRowViewModel edited)
    {
        // Another block may have been selected while the write ran, or this
        // one again: then its load is under way and brings the new values.
        if (_loadedPath is null || SelectedBlock?.Index != blockIndex || _navStack.Count == 0)
        {
            return;
        }
        var builtFrom = CurrentMutationVersion();
        try
        {
            RefreshNavStack(loader.LoadBlockDetails(_loadedPath, blockIndex), builtFrom, elementsMayHaveMoved: false);
            // The user may have gone to another page while the write ran; its
            // rows lead to the elements from before the edit.
            if (!_allFields.Contains(edited))
            {
                RebuildFromTop();
                RestoreDrillSelection();
            }
        }
        catch (CrimsonSaveException ex)
        {
            DetailsError = UiText.Format("RefreshAfterEditFailed",
                "The edit was applied, but re-reading the block failed: {0}", ErrorText.Of(ex));
        }
    }

    /// <summary>
    /// Linear scan for the first block whose <c>ClassName</c> matches
    /// <paramref name="className"/>. Used by bulk-op flows that
    /// target a known singleton block (KnowledgeSaveData,
    /// ContentsMiscSaveData, etc.). Returns <c>null</c> when no
    /// matching block exists in the save.
    /// </summary>
    private static BlockSummary? FindFirstBlockByClassName(
        IReadOnlyList<BlockSummary> blocks, string className)
    {
        foreach (var b in blocks)
        {
            if (string.Equals(b.ClassName, className, StringComparison.Ordinal))
            {
                return b;
            }
        }
        return null;
    }

    /// <summary>
    /// Re-fetch the currently-selected top-level block and refresh the
    /// nav stack so any open view picks up post-mutation values.
    /// No-op when nothing is selected; swallows FFI errors so a stale
    /// view (re-fetched on next click) is the worst case.
    /// </summary>
    private void RefreshSelectedBlockSilently()
    {
        if (_loadedPath is null || SelectedBlock is not { } sb || _navStack.Count == 0)
        {
            return;
        }
        var builtFrom = CurrentMutationVersion();
        try
        {
            var freshTop = loader.LoadBlockDetails(_loadedPath, sb.Index);
            RefreshNavStack(freshTop, builtFrom, elementsMayHaveMoved: true);
            RebuildFromTop();
        }
        catch (CrimsonSaveException)
        {
            // The view stays stale, so edits from its rows are refused
            // until a navigation re-fetches the block.
            _refreshFailedAt = builtFrom;
        }
    }

    /// <summary>Revert the in-progress edit on a row to its last committed value.</summary>
    [RelayCommand]
    private void RevertFieldEdit(FieldRowViewModel? row)
    {
        // Touch instance state so the RelayCommand source generator can
        // bind without CA1822 firing on a pure-delegate wrapper.
        DetailsError = null;
        row?.RevertEdit();
    }
}

/// <summary>
/// One segment of the navigation breadcrumb. <see cref="Depth"/> is its
/// 0-based position in the stack; clicking the breadcrumb pops back to
/// this depth.
/// </summary>
public sealed record BreadcrumbItem(int Depth, string Label);
