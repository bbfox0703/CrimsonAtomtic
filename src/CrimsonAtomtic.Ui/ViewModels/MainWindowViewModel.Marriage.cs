using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.Ui.Services;

namespace CrimsonAtomtic.Ui.ViewModels;

/// <summary>
/// Tools → Reset Divorced NPCs: thin wrappers that hand the loaded save to
/// <see cref="MaritalStateService"/> and do the view-model bookkeeping.
/// </summary>
public sealed partial class MainWindowViewModel
{
    private MaritalStateService? MaritalStates() =>
        _loadedPath is null || Summary is not { Blocks: { } blocks }
            ? null
            : new MaritalStateService(loader, _loadedPath, blocks, Localization.IsMarriageable);

    /// <summary>Every divorced entry of the save. Pure read.</summary>
    internal DivorcedScan ScanDivorced() => MaritalStates()?.Scan() ?? new DivorcedScan([], 0);

    /// <summary>
    /// Reset <paramref name="entries"/> on a background thread, then refresh
    /// and journal. Returns what stopped it, or null.
    /// </summary>
    internal async Task<Exception?> ResetDivorcedAsync(IReadOnlyList<DivorcedEntry> entries)
    {
        using var writeGate = await WriteGate.EnterAsync().ConfigureAwait(true);
        if (MaritalStates() is not { } service || entries.Count == 0)
        {
            return null;
        }
        try
        {
            await Task.Run(() => service.Reset(entries)).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is CrimsonSaveException or InvalidOperationException)
        {
            return ex;
        }
        RefreshSelectedBlockSilently();
        IsDirty = true;
        Journal.Log(UiText.Get("JournalCatMarriage", "Marriage"),
            UiText.Format("JournalDivorceReset", "Reset {0} divorced NPC relationship(s)", entries.Count));
        OnPropertyChanged(nameof(WindowTitle));
        return null;
    }
}
