using Avalonia;
using Avalonia.Controls;
using CrimsonAtomtic.Ui.Services;

namespace CrimsonAtomtic.Ui.Views;

/// <summary>
/// Where the window is: the rect to restore to after a maximize, and the
/// placement kept across restarts.
/// </summary>
public sealed partial class MainWindow
{
    // The last NORMAL rect. Avalonia on Windows can land a Maximized → Normal
    // window stretched across monitors, so it is snapshotted before the
    // maximize and re-applied on the way back.
    private readonly WindowRestoreState _restore = new();
    private WindowState _previousWindowState = WindowState.Normal;

    // During a maximize, Width / Height change BEFORE WindowState, so reading
    // the state in their handlers still sees Normal. Values are stashed and
    // committed one Background tick later, when the state has caught up.
    private bool _snapshotCommitScheduled;

    // Last "non-minimized" state. _previousWindowState is overwritten on every
    // transition, so after Maximized → Minimized it is already Minimized and
    // can't tell us the window was minimized FROM a maximized state. Track that
    // separately here so OnClosingSaveState can persist Maximized=true when the
    // window is closed while minimized-from-maximized.
    private WindowState _lastNonMinimizedState = WindowState.Normal;

    // Set once the window has closed so a deferred (Background-posted) restore
    // re-apply that fires afterwards can't set Position/Width/Height on a
    // torn-down window.
    private bool _closed;

    // ── Cross-restart placement persistence (AttachWindowState) ──────────────
    // Restores last-session position / size / maximized state, validated
    // against the monitors present THIS session (a window saved on a now-absent
    // second monitor is reset to a centered default). Reuses the normal-vs-
    // maximized snapshot above so un-maximizing a restored window lands right.
    private WindowStateStore? _stateStore;
    private bool _restorePending;     // a saved record was applied; validate on Opened
    private double _defaultWidth;     // XAML default, used when resetting off-screen
    private double _defaultHeight;

    private void OnPositionChanged(object? sender, PixelPointEventArgs e)
    {
        if (WindowState == WindowState.Normal)
        {
            _restore.SetScreens(CurrentScreenWorkingAreas());
            _restore.NotePosition(Position);
            ScheduleSnapshotCommit();
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty)
        {
            var newState = change.GetNewValue<WindowState>();
            HandleWindowStateTransition(_previousWindowState, newState);
            _previousWindowState = newState;
            if (newState != WindowState.Minimized)
                _lastNonMinimizedState = newState;
        }
        else if (change.Property == WidthProperty || change.Property == HeightProperty)
        {
            // Stash, but commit later (see the field comments). Reading
            // WindowState here is unreliable on the to-maximized
            // transition.
            if (WindowState == WindowState.Normal)
            {
                _restore.NoteSize(Width, Height);
                ScheduleSnapshotCommit();
            }
        }
    }

    /// <summary>
    /// Queue a deferred snapshot commit on the dispatcher at
    /// Background priority. Coalesced: scheduling while a commit is
    /// already pending is a no-op.
    /// </summary>
    private void ScheduleSnapshotCommit()
    {
        if (_snapshotCommitScheduled)
        {
            return;
        }
        _snapshotCommitScheduled = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(
            CommitSnapshot,
            Avalonia.Threading.DispatcherPriority.Background);
    }

    /// <summary>
    /// Promote the stash, unless the window has left Normal since: then the
    /// stashed values are the maximized dimensions.
    /// </summary>
    private void CommitSnapshot()
    {
        _snapshotCommitScheduled = false;
        _restore.SetScreens(CurrentScreenWorkingAreas());
        _restore.Commit(WindowState == WindowState.Normal);
    }

    private void HandleWindowStateTransition(WindowState oldState, WindowState newState)
    {
        // Leaving Normal: snapshot was already kept fresh by the
        // property-change branch above. Nothing to do here.
        if (oldState == WindowState.Normal && newState != WindowState.Normal)
        {
            return;
        }
        // Returning to Normal: re-apply the snapshot. Without this, restoring from
        // Maximized on a multi-monitor setup can land the window straddling both screens.
        //
        // DEFER the re-apply to a Background dispatcher tick rather than setting
        // Position/Width/Height synchronously inside the WindowState change. The
        // synchronous set fought the OS mid-un-maximize: it emitted a maximized-origin
        // (~0,0) position transient that latched into the snapshot and re-surfaced as the
        // window jumping to 0,0 on the SECOND restore, and lost the placement race against a
        // window BORN maximized (cross-restart). Background priority runs FIFO after the
        // current Win32 message burst, so the re-apply lands AFTER any OS placement and
        // OVERRIDES it; re-seeding the stash stops the events it triggers from being read as
        // a fresh user move.
        if (newState == WindowState.Normal && oldState != WindowState.Normal)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(
                ReapplyNormalSnapshot,
                Avalonia.Threading.DispatcherPriority.Background);
        }
    }

    /// <summary>
    /// Force the live window back onto the saved normal snapshot. Posted at Background
    /// priority from the Maximized/Minimized → Normal transition. Gated so it never runs
    /// during startup placement restore (<see cref="_restorePending"/> — that path is the
    /// sole authority until validated) nor on a closed window.
    /// </summary>
    private void ReapplyNormalSnapshot()
    {
        if (_closed || _restorePending) return;
        if (WindowState != WindowState.Normal) return;
        if (!_restore.TryGetRestoreRect(out var pos, out var w, out var h)) return;
        // Size before position so final DPI scaling resolves against the target monitor.
        Width = w;
        Height = h;
        Position = pos;
        // The events this triggers are not a user move.
        _restore.OnRestoreReapplied();
    }

    /// <summary>
    /// Wire up cross-restart window placement. Called once by App right after
    /// construction and BEFORE the window is shown, so saved geometry is applied
    /// without a visible jump. Validation against the monitors present THIS
    /// session happens on Opened (Screens is only reliable once the platform
    /// window exists).
    /// </summary>
    public void AttachWindowState(WindowStateStore store)
    {
        _stateStore = store;
        Closing += OnClosingSaveState;

        if (store.Load() is not { } r)
        {
            return; // first run / corrupt → keep XAML defaults + OS placement
        }

        // Clamp restored size to at least the window minimum so a tiny saved
        // size can't make the window unusable.
        double w = Math.Max(r.Width, MinWidth);
        double h = Math.Max(r.Height, MinHeight);
        var pos = new PixelPoint(r.X, r.Y);

        // Take placement over from the OS and seed BOTH the live geometry and
        // the normal-vs-maximized snapshot, so a later un-maximize restores to
        // exactly this rect.
        WindowStartupLocation = WindowStartupLocation.Manual;
        Position = pos;
        Width = w;
        Height = h;
        _restore.Seed(pos, w, h);

        _restorePending = true;
        if (r.Maximized)
        {
            // Show maximized immediately; the snapshot above is the restore-down
            // target. Avalonia doesn't reliably keep the normal rect across a
            // maximize, and a born-maximized window has no valid OS restore
            // rectangle — so the first un-maximize is corrected by the deferred
            // ReapplyNormalSnapshot, which consumes this seeded snapshot.
            WindowState = WindowState.Maximized;
        }

        Opened += OnOpenedValidatePlacement;
    }

    /// <summary>
    /// Once the platform window exists (Screens reliable), confirm the restored
    /// NORMAL rect is reachable on some current monitor. If not — the monitor was
    /// removed or the resolution shrank — reset to a default size centered on the
    /// primary screen. Runs once.
    /// </summary>
    private void OnOpenedValidatePlacement(object? sender, EventArgs e)
    {
        Opened -= OnOpenedValidatePlacement;
        if (!_restorePending) return;
        _restorePending = false;

        var screens = CurrentScreenWorkingAreas();
        if (screens.Count == 0) return; // no screen info — leave as restored

        // RenderScaling reflects the monitor the window is CURRENTLY on; it is
        // fine for the visibility tolerance check (the restored rect is on that
        // monitor), but must NOT be used to convert the default size for primary-
        // screen centering — see ResetToDefaultPlacement / PrimaryScaling().
        double scale = RenderScaling > 0 ? RenderScaling : 1.0;
        int rx = _restore.NormalPosition?.X ?? 0;
        int ry = _restore.NormalPosition?.Y ?? 0;
        int rw = (int)Math.Round(_restore.NormalWidth * scale);
        int rh = (int)Math.Round(_restore.NormalHeight * scale);

        if (WindowPlacement.IsVisibleEnough(rx, ry, rw, rh, screens))
            return; // restored placement is reachable — keep it

        ResetToDefaultPlacement();
    }

    /// <summary>Drop to a default-size window centered on the primary monitor.</summary>
    private void ResetToDefaultPlacement()
    {
        if (WindowState != WindowState.Normal)
            WindowState = WindowState.Normal;

        Width = _defaultWidth;
        Height = _defaultHeight;

        // Convert the default DIP size to physical px using the PRIMARY screen's
        // own scaling — NOT the window's current RenderScaling. On a mixed-DPI
        // multi-monitor setup the two differ, and using the current monitor's
        // scale offsets the window from center (can push the title bar off the
        // working area).
        var primary = PrimaryWorkingArea();
        double primaryScale = PrimaryScaling();
        int pw = (int)Math.Round(_defaultWidth * primaryScale);
        int ph = (int)Math.Round(_defaultHeight * primaryScale);
        var (cx, cy) = WindowPlacement.CenterIn(primary, pw, ph);
        var pos = new PixelPoint(cx, cy);
        Position = pos;
        _restore.Seed(pos, _defaultWidth, _defaultHeight);
    }

    /// <summary>
    /// Persist the current placement on close (geometry still valid). Runs
    /// independently of the dirty-save confirm in <see cref="OnWindowClosing"/> —
    /// Closing multicasts to every handler regardless of <c>e.Cancel</c>, so the
    /// placement is saved even when the first close attempt is cancelled to prompt.
    /// </summary>
    private void OnClosingSaveState(object? sender, WindowClosingEventArgs e)
    {
        if (_stateStore is null) return;

        bool maximized = WindowState == WindowState.Maximized
            || (WindowState == WindowState.Minimized && _lastNonMinimizedState == WindowState.Maximized);

        int x, y;
        double w, h;
        if (WindowState == WindowState.Normal)
        {
            // Live geometry is authoritative when Normal.
            x = Position.X;
            y = Position.Y;
            w = Width;
            h = Height;
        }
        else
        {
            // Maximized / minimized report sentinel geometry — use the tracked
            // normal snapshot so we persist the real restore-down rect.
            var p = _restore.NormalPosition ?? Position;
            x = p.X;
            y = p.Y;
            w = _restore.NormalWidth;
            h = _restore.NormalHeight;
        }

        _stateStore.Save(new WindowStateRecord(x, y, w, h, maximized));
    }

    /// <summary>Current monitors' working areas as plain physical-pixel rects.</summary>
    private List<(int X, int Y, int W, int H)> CurrentScreenWorkingAreas()
    {
        var list = new List<(int X, int Y, int W, int H)>();
        var all = Screens?.All;
        if (all == null) return list;
        foreach (var s in all)
        {
            var wa = s.WorkingArea;
            list.Add((wa.X, wa.Y, wa.Width, wa.Height));
        }
        return list;
    }

    /// <summary>Primary monitor working area (fallback: first screen, then 1080p).</summary>
    private (int X, int Y, int W, int H) PrimaryWorkingArea()
    {
        var primary = Screens?.Primary;
        if (primary == null)
        {
            var all = Screens?.All;
            if (all != null && all.Count > 0) primary = all[0];
        }
        if (primary != null)
        {
            var wa = primary.WorkingArea;
            return (wa.X, wa.Y, wa.Width, wa.Height);
        }
        return (0, 0, 1920, 1080);
    }

    /// <summary>
    /// Primary monitor's scaling (fallback: first screen, then 1.0). Used for the
    /// DIP→physical-px conversion when centering on the primary screen, so a
    /// mixed-DPI second monitor's RenderScaling can't skew the centered result.
    /// </summary>
    private double PrimaryScaling()
    {
        var primary = Screens?.Primary;
        if (primary == null)
        {
            var all = Screens?.All;
            if (all != null && all.Count > 0) primary = all[0];
        }
        double s = primary?.Scaling ?? 1.0;
        return s > 0 ? s : 1.0;
    }
}
