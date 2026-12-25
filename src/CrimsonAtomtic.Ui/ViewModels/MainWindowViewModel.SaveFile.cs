using CommunityToolkit.Mvvm.Input;
using CrimsonAtomtic.Core;
using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.Ui.Services;

namespace CrimsonAtomtic.Ui.ViewModels;

/// <summary>
/// The save file: open, save, Save As, restore, and what is asked before
/// each write.
/// </summary>
public sealed partial class MainWindowViewModel
{
    /// <summary>
    /// Best initial folder for the Open Save dialog. Picks one save root
    /// across all detected platforms (Steam / Epic / Game Pass) using
    /// the rule:
    /// <list type="number">
    ///   <item><b>Preferred platform from settings</b> — if the user has
    ///         previously opened a save successfully, the platform of
    ///         that save is persisted to <c>preferred_platform</c> and
    ///         honoured here when it still exists on disk.</item>
    ///   <item><b>Most-recently-modified save</b> — when no preference is
    ///         stored, or the preferred platform's root has since
    ///         disappeared, the platform whose latest <c>save.save</c>
    ///         was written most recently wins (proxy for "actively
    ///         being played").</item>
    ///   <item><b>Static fallback</b> — when no platform is detected at
    ///         all, returns the Steam path so the picker has a defined
    ///         starting point and the user can browse manually.</item>
    /// </list>
    /// Within the chosen platform, drills into the single user-id
    /// subfolder when exactly one exists; otherwise stops at the root.
    /// </summary>
    public string DefaultOpenSaveStartingPath
    {
        get
        {
            var root = ResolveDefaultOpenSaveRoot();
            if (!Directory.Exists(root))
            {
                return root;
            }
            // Take(2) is enough to tell "exactly one" from "two or more".
            var users = Directory.EnumerateDirectories(root).Take(2).ToArray();
            return users.Length == 1 ? users[0] : root;
        }
    }

    /// <summary>
    /// Implementation detail of <see cref="DefaultOpenSaveStartingPath"/> —
    /// returns the platform-scoped save root to anchor the picker at.
    /// </summary>
    private string ResolveDefaultOpenSaveRoot()
    {
        var discovered = paths.DiscoverSaveRoots();
        if (discovered.Count == 0)
        {
            // No launcher's save folder exists yet; start where the launcher
            // would create it.
            return paths.FallbackSaveRoot;
        }

        var preferred = AppSettingsStore.Current(paths.LocalAppDataDirectory).PreferredPlatform;
        if (!string.IsNullOrEmpty(preferred)
            && Enum.TryParse<SavePlatform>(preferred, ignoreCase: true, out var preferredEnum))
        {
            var match = discovered.FirstOrDefault(r => r.Platform == preferredEnum);
            if (match is not null)
            {
                return match.RootPath;
            }
        }
        // discovered is already ordered most-recent-first.
        return discovered[0].RootPath;
    }

    /// <summary>
    /// The folder a backup restores into (<see cref="SaveBackupService.RestoreDirectory"/>):
    /// the folder it was taken from when recorded, else the slot under the
    /// save root of the backup's own launcher. Null when neither is known,
    /// for example an <see cref="SavePlatform.Unknown"/> backup with no
    /// recorded source, or a launcher not installed on this machine.
    /// </summary>
    private string? ResolveRestoreDirectory(BackupEntry entry)
    {
        var root = paths.DiscoverSaveRoots().FirstOrDefault(r => r.Platform == entry.Platform)?.RootPath;
        return SaveBackupService.RestoreDirectory(entry, root);
    }

    /// <summary>
    /// Persist the loaded save's platform to <c>preferred_platform</c>
    /// so future Open dialogs default to the same launcher. No-op when
    /// the path doesn't sit under any known platform root (e.g. user
    /// Browse-opened a save from an unusual location — we don't want
    /// to anchor a sticky preference on a one-off).
    /// </summary>
    private void PersistLoadedSavePlatform(string savePath)
    {
        var platform = paths.ClassifySavePath(savePath);
        if (platform == SavePlatform.Unknown)
        {
            return;
        }
        var existing = AppSettingsStore.Current(paths.LocalAppDataDirectory);
        var serialized = platform.ToString();
        if (string.Equals(existing.PreferredPlatform, serialized, StringComparison.Ordinal))
        {
            return; // already at this value; skip the write
        }
        AppSettingsStore.UpdateAsync(
            paths.LocalAppDataDirectory, s => s with { PreferredPlatform = serialized }).SafeFireAndForget();
    }

    /// <summary>
    /// Called from the View when the user picks a file via the
    /// platform's file dialog. Kept on the VM (not the View) so the
    /// load behavior is testable.
    /// </summary>
    [RelayCommand]
    private async Task LoadSaveAsync(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }
        // An edit under way still writes to the document it started on.
        using var writeGate = await WriteGate.EnterAsync().ConfigureAwait(true);
        // Parsing and decoding a save takes seconds on a big one; the UI
        // stays responsive meanwhile. A failure throws to the caller.
        IsBusy = true;
        try
        {
            Summary = await Task.Run(() => loader.Load(path));
        }
        finally
        {
            IsBusy = false;
        }
        AnnounceNewDocument();
        _loadedPath = path;
        _loadedFileLastWriteTime = TryReadLastWriteTime(path);
        _loadedFileStamp = TryReadFileStamp(path);
        MarkClean();
        ReplaceBlocks(Summary?.Blocks);
        SelectedBlock = null;
        ClearNavigation();
        SaveCommand.NotifyCanExecuteChanged();
        SaveAsCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(WindowTitle));
        PersistLoadedSavePlatform(path);
    }

    /// <summary>
    /// Read the file's last-write timestamp, swallowing IO errors so a
    /// missing / locked file doesn't take down Load. Returns null when
    /// the read fails — callers should treat that as "don't try to
    /// preserve a timestamp we never captured".
    /// </summary>
    private static DateTime? TryReadLastWriteTime(string path)
    {
        try
        {
            return File.GetLastWriteTimeUtc(path);
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    // The loaded file's (last write, length) when it was last read or
    // written by the editor; a different value at Save time means
    // something else wrote it in between.
    private (DateTime WriteUtc, long Length)? _loadedFileStamp;

    private static (DateTime, long)? TryReadFileStamp(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? (info.LastWriteTimeUtc, info.Length) : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// Re-apply the captured load-time timestamp onto a freshly-written
    /// file. Best-effort: if the FS rejects the write (read-only, perm
    /// issue, file disappeared between WriteToFile and here), leave the
    /// natural "now" timestamp rather than failing the Save operation.
    /// </summary>
    private void PreserveOriginalTimestamp(string path)
    {
        if (_loadedFileLastWriteTime is not { } t)
        {
            return;
        }
        try
        {
            File.SetLastWriteTimeUtc(path, t);
        }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    /// <summary>
    /// Save back to the originally-loaded path. CanExecute gates on
    /// <see cref="IsDirty"/> so the menu item disables when there's nothing
    /// to write.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        if (_loadedPath is not { } path)
        {
            return;
        }
        var document = _documentNumber;
        if (!await ConfirmStructuralEditOrAbortAsync()
            || !await ConfirmHmacRewrapOrAbortAsync()
            || !await ConfirmOverwriteExternalChangeAsync(path))
        {
            return;
        }
        // Held until the document is marked clean, so no edit falls between
        // the file and the count of unsaved ones.
        using var writeGate = await WriteGate.EnterAsync().ConfigureAwait(true);
        if (document != _documentNumber)
        {
            RefuseForAnotherSave();
            return;
        }
        if (!await BackupBeforeWriteAsync(path) || !await TryWriteAsync(path))
        {
            return;
        }
        PreserveOriginalTimestamp(path);
        _loadedFileStamp = TryReadFileStamp(path);
        MarkClean();
        AppLog.Write("save", $"Saved {path}");
        OnPropertyChanged(nameof(WindowTitle));
    }

    private bool CanSave() => HasSave && IsDirty && _loadedPath is not null;

    /// <summary>
    /// Write the document to <paramref name="path"/>. A failure leaves the
    /// document dirty and is reported to the user instead of escaping the
    /// command; returns whether the write succeeded.
    /// </summary>
    private async Task<bool> TryWriteAsync(string path)
    {
        try
        {
            await Task.Run(() => loader.WriteToFile(path));
            return true;
        }
        catch (Exception ex) when (ex is CrimsonSaveException or IOException or UnauthorizedAccessException
                                       or InvalidOperationException)
        {
            var reason = ErrorText.Of(ex);
            BulkOpStatus = UiText.Format("SaveFailedStatus", "Save failed: {0}", reason);
            AppLog.Write("save", $"Write to {path} failed: {reason}");
            if (AlertRequested is { } alert)
            {
                await alert(UiText.Get("SaveFailedTitle", "Save failed"),
                    UiText.Format("SaveFailedBody",
                        "Could not write save: {0}. The app stayed open so you can retry or use Discard.",
                        reason));
            }
            return false;
        }
    }

    /// <summary>
    /// Gate a Save over a file that changed on disk since the editor last
    /// read or wrote it (the game saved, or another tool did). Overwriting
    /// it loses that write, and putting the old timestamp back would hide
    /// that it happened. Returns <c>true</c> to proceed; headless hosts do
    /// not overwrite a changed file.
    /// </summary>
    private async Task<bool> ConfirmOverwriteExternalChangeAsync(string path)
    {
        if (_loadedFileStamp is not { } loaded || TryReadFileStamp(path) is not { } now || now == loaded)
        {
            return true;
        }
        if (ConfirmRequested is not { } ask)
        {
            return false;
        }
        return await ask(
            UiText.Get("ExternalChangeTitle", "Save changed on disk"),
            UiText.Format("ExternalChangeBody",
                "{0} was written by something else after it was opened (the game, or another tool).\n\n"
                + "Saving replaces that version with this editor's copy. A backup of the current file is "
                + "kept. Overwrite it?",
                Path.GetFileName(path)));
    }

    // Ignores case on every platform: where case tells files apart, the cost
    // is a question too many, not an overwrite nobody was asked about.
    private static bool IsSamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    // One-shot (per loaded document) acknowledgement of the structural-
    // edit warning. Reset when the document is replaced, so each one warns
    // once.
    private bool _structuralWarningAcknowledged;

    /// <summary>
    /// Gate a write when the pending edits include length-changing /
    /// structural mutations (completing a sealed-abyss-artifact challenge,
    /// adding/removing list items, growing arrays, toggling fields present).
    /// crimson-rs writes these correctly and they round-trip byte-perfectly,
    /// but Crimson Desert's own save loader has a latent fixed-buffer
    /// overflow that can make some heavily-progressed saves fail to load
    /// after a length change (the body shifts → the game's deserializer
    /// memcpy's a record into an undersized stack buffer → access
    /// violation). In-place scalar edits (item counts, states, hashes) are
    /// unaffected. Returns <c>true</c> to proceed with the write, or
    /// <c>false</c> if the user chooses not to save. Headless / no-UI hosts
    /// (no <see cref="ConfirmRequested"/>) never block.
    /// </summary>
    private async Task<bool> ConfirmStructuralEditOrAbortAsync()
    {
        if (!loader.HasStructuralEdit || _structuralWarningAcknowledged)
        {
            return true;
        }
        if (ConfirmRequested is not { } ask)
        {
            return true;
        }
        var proceed = await ask(
            UiText.Find("StructuralEditWarningTitle")
                ?? "Structural edit — may not load",
            UiText.Find("StructuralEditWarningBody")
                ?? "This save has length-changing (structural) edits, such as completing a "
                + "sealed abyss artifact challenge or adding/removing list items.\n\n"
                + "The data is written correctly, but Crimson Desert's own save loader has a "
                + "bug that can make some heavily-progressed saves crash on load after such an "
                + "edit. In-place edits (item counts, states, gate/flag toggles) are safe.\n\n"
                + "A backup of the original is kept. Save anyway?");
        if (proceed)
        {
            _structuralWarningAcknowledged = true;
        }
        return proceed;
    }

    /// <summary>
    /// Gate a write of a save whose HMAC did not verify on load. crimson-rs
    /// refuses such a write until it is allowed explicitly, because it
    /// replaces a signature the game would reject with a valid one: the
    /// file may be damaged or edited by another tool. Returns <c>true</c>
    /// when the save verified or the user agreed; headless hosts (no
    /// <see cref="ConfirmRequested"/>) are not allowed to re-sign.
    /// </summary>
    private async Task<bool> ConfirmHmacRewrapOrAbortAsync()
    {
        if (Summary is not { HmacOk: false })
        {
            return true;
        }
        if (ConfirmRequested is not { } ask)
        {
            return false;
        }
        var proceed = await ask(
            UiText.Get("HmacRewrapWarningTitle", "Save failed its integrity check"),
            UiText.Get("HmacRewrapWarningBody",
                "This save's HMAC did not verify when it was opened: the file may be damaged "
                + "or edited by another tool.\n\nSaving re-signs it, so the game will accept "
                + "whatever it now contains. A backup of the original is kept. Save anyway?"));
        if (proceed)
        {
            loader.SetAllowHmacRewrap(true);
        }
        return proceed;
    }

    /// <summary>
    /// Save to a user-chosen path. The View invokes this after running
    /// the SaveFilePicker. Re-anchors the working document to the new
    /// path (subsequent Saves go there), matching standard "Save As"
    /// semantics.
    /// </summary>
    [RelayCommand(CanExecute = nameof(HasSave))]
    private async Task SaveAsAsync(string? destinationPath)
    {
        if (string.IsNullOrWhiteSpace(destinationPath) || _loadedPath is null)
        {
            return;
        }
        var document = _documentNumber;
        if (!await ConfirmStructuralEditOrAbortAsync()
            || !await ConfirmHmacRewrapOrAbortAsync()
            || (IsSamePath(destinationPath, _loadedPath)
                && !await ConfirmOverwriteExternalChangeAsync(destinationPath)))
        {
            return;
        }
        using var writeGate = await WriteGate.EnterAsync().ConfigureAwait(true);
        if (document != _documentNumber)
        {
            RefuseForAnotherSave();
            return;
        }
        // Save As to a brand-new path has nothing to back up (SkippedNoSource).
        if (!await BackupBeforeWriteAsync(destinationPath) || !await TryWriteAsync(destinationPath))
        {
            return;
        }
        // Stamp the destination with the original save's mtime BEFORE
        // re-loading. SaveAs re-anchors `_loadedFileLastWriteTime` to
        // the destination's now-restored timestamp below, so the next
        // Save preserves the same value rather than drifting forward.
        PreserveOriginalTimestamp(destinationPath);
        // Re-anchor: load the freshly-written file so the cached handle
        // matches the new path, then clear nav state. Re-reading also
        // proves the file round-trips (HMAC + LZ4 + ChaCha20 all good).
        // The write already succeeded, so a reload failure says so.
        try
        {
            Summary = await Task.Run(() => loader.Load(destinationPath));
        }
        catch (CrimsonSaveException ex)
        {
            BulkOpStatus = UiText.Format("SaveAsReloadFailed",
                "Saved to {0}, but reopening it failed: {1}", destinationPath, ErrorText.Of(ex));
            if (AlertRequested is { } alert)
            {
                await alert(UiText.Get("SaveFailedTitle", "Save failed"), BulkOpStatus);
            }
            return;
        }
        AnnounceNewDocument();
        _loadedPath = destinationPath;
        _loadedFileLastWriteTime = TryReadLastWriteTime(destinationPath);
        _loadedFileStamp = TryReadFileStamp(destinationPath);
        MarkClean();
        ReplaceBlocks(Summary?.Blocks);
        SelectedBlock = null;
        ClearNavigation();
        SaveCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(WindowTitle));
    }

    /// <summary>
    /// Snapshot <paramref name="targetPath"/>'s on-disk state into the
    /// backup tree and surface the result via <see cref="BulkOpStatus"/>.
    /// When the backup fails, the user decides whether to write without
    /// one; returns <c>true</c> to proceed. Headless hosts do not write
    /// without a backup.
    /// </summary>
    private async Task<bool> BackupBeforeWriteAsync(string targetPath)
    {
        var outcome = backupService.BackupBeforeWrite(targetPath);
        if (outcome.IsSuccess && outcome.Entry is { } entry)
        {
            BulkOpStatus = outcome.VersionsPruned > 0
                ? UiText.Format("BackupOkPruned", "Backup: {0} @ {1} ({2:N0} B, pruned {3}).",
                    entry.SlotName, SaveBackupService.FormatTimestamp(entry.Timestamp),
                    entry.TotalBytes, outcome.VersionsPruned)
                : UiText.Format("BackupOk", "Backup: {0} @ {1} ({2:N0} B).",
                    entry.SlotName, SaveBackupService.FormatTimestamp(entry.Timestamp), entry.TotalBytes);
        }
        else if (outcome.Kind == BackupOutcomeKind.Failed)
        {
            BulkOpStatus = UiText.Format("BackupFailedStatus", "⚠ Backup failed: {0}", outcome.Message);
            AppLog.Write("save", $"Backup of {targetPath} failed: {outcome.Message}");
            if (ConfirmRequested is not { } ask)
            {
                return false;
            }
            return await ask(
                UiText.Get("BackupFailedTitle", "Backup failed"),
                UiText.Format("BackupFailedBody",
                    "The backup of the file about to be overwritten could not be written:\n{0}\n\n"
                    + "Write the save anyway, without a backup?", outcome.Message));
        }
        // Skipped (no source, a path outside a slot folder, or identical to
        // the newest backup) needs no backup.
        return true;
    }

    /// <summary>
    /// Restore a backup snapshot back to the folder it came from, then
    /// re-load the restored save so the UI reflects it. The slot's current
    /// files move into a pre-restore snapshot first
    /// (<see cref="SaveBackupService.Restore"/>), outside the per-slot
    /// retention cap, so a restore never evicts an editor-Save backup.
    ///
    /// <para>
    /// The View opens a picker dialog that resolves the user's choice
    /// to a <see cref="BackupEntry"/> and invokes this. CanExecute
    /// gates on <see cref="ConfirmRequested"/> being wired (we always
    /// require explicit confirmation for a restore — it overwrites
    /// the on-disk save).
    /// </para>
    /// </summary>
    public async Task RestoreFromBackupAsync(BackupEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (ConfirmRequested is not { } ask)
        {
            BulkOpStatus = UiText.Get("RestoreNoHook",
                "Restore needs a confirm dialog hook — UI bug, file an issue.");
            return;
        }

        // The backup's own folder (or its launcher's tree), never the
        // currently-loaded save's: a Steam save may be open while an Epic
        // backup is restored.
        var targetSlotDir = ResolveRestoreDirectory(entry);
        if (targetSlotDir is null)
        {
            BulkOpStatus = entry.Platform == SavePlatform.Unknown
                ? UiText.Get("RestoreNoSource",
                    "Restore failed: this backup does not record the folder it came from. "
                    + "Copy its files back by hand from the backup folder.")
                : UiText.Format("RestoreNoRoot",
                    "Restore failed: no {0} save root is detected on this machine. "
                    + "The launcher that wrote the original save may not be installed here.",
                    entry.Platform);
            return;
        }

        var msg = UiText.Format("RestoreConfirmBody",
            "Restore {0} from backup taken at {1}?\n\n"
            + "Platform: {2}\n"
            + "Files: {3} ({4:N0} bytes)\n"
            + "Target: {5}\n\n"
            + "The slot's current files are moved to a pre-restore snapshot first, "
            + "which the restore list shows.",
            entry.SlotName, SaveBackupService.FormatTimestamp(entry.Timestamp), entry.Platform,
            string.Join(", ", entry.FileNames), entry.TotalBytes, targetSlotDir);
        var ok = await ask(UiText.Get("RestoreConfirmTitle", "Restore from backup?"), msg);
        if (!ok)
        {
            BulkOpStatus = UiText.Get("RestoreCancelled", "Restore cancelled.");
            return;
        }

        string targetSavePath;
        try
        {
            targetSavePath = await Task.Run(() => backupService.Restore(entry, targetSlotDir));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            BulkOpStatus = UiText.Format("RestoreFailed", "Restore failed: {0}", ErrorText.Of(ex));
            return;
        }

        // Reload the freshly-restored save so the UI shows it. If the
        // user already had a save open from the same path, this re-anchors
        // the cached handle to the new bytes.
        try
        {
            await LoadSaveAsync(targetSavePath);
            BulkOpStatus = UiText.Format("RestoreDone", "Restored {0} from {1}.",
                entry.SlotName, SaveBackupService.FormatTimestamp(entry.Timestamp));
        }
        catch (CrimsonSaveException ex)
        {
            BulkOpStatus = UiText.Format("RestoreReloadFailed", "Restored, but reload failed: {0}", ErrorText.Of(ex));
        }
    }
}
