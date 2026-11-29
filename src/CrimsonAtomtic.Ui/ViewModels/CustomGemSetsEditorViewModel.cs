using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CrimsonAtomtic.Core;
using CrimsonAtomtic.Ui.Services;

namespace CrimsonAtomtic.Ui.ViewModels;

/// <summary>
/// VM for the standalone "Edit Custom Gem Sets" dialog launched
/// from the Sockets editor toolbar (and Tools menu). Three editable
/// rows persisted to <see cref="AppSettings.CustomGemSets"/>.
/// </summary>
/// <remarks>
/// Each row is one custom set with a label + 5 ItemKey text boxes.
/// Empty / non-numeric ItemKey entries are dropped at Save (so a
/// row with 2 keys + 3 blanks saves as a 2-key set). A row with all
/// keys blank saves as an undefined slot (the Sockets editor's
/// dropdown skips those).
/// </remarks>
public sealed partial class CustomGemSetsEditorViewModel : ObservableObject
{
    public const int SlotCount = 3;
    public const int MaxGemsPerSet = 5;

    private readonly IPlatformPaths _paths;

    public ObservableCollection<CustomGemSetEditorRow> Rows { get; } = new();

    [ObservableProperty]
    private string? _statusMessage;

    /// <summary>
    /// True when the user clicked Save and the persistence succeeded.
    /// The Sockets editor reads this on close to decide whether to
    /// emit a status hint.
    /// </summary>
    public bool Saved { get; private set; }

    public CustomGemSetsEditorViewModel(IPlatformPaths paths, IReadOnlyList<CustomGemSet>? existing,
        Func<uint, bool?>? isGem = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _paths = paths;
        _isGem = isGem;
        // Seed each of the 3 fixed slots, padding existing with empty
        // entries when the user has fewer than SlotCount stored.
        for (var i = 0; i < SlotCount; i++)
        {
            var src = (existing is { } e && i < e.Count) ? e[i] : null;
            Rows.Add(CustomGemSetEditorRow.From(src, i));
        }
        StatusMessage = UiText.Get("GemSetsHeaderPositions",
            "Up to 3 custom sets, each with up to 5 gems; the n-th cell goes into socket n. An empty cell "
            + "leaves that socket as it is.");
    }

    // Tells a gem from any other item; null when iteminfo is not loaded.
    private readonly Func<uint, bool?>? _isGem;

    [RelayCommand]
    private void Save()
    {
        // Build the persisted shape: drop empty / non-numeric cells.
        var built = new List<CustomGemSet>(SlotCount);
        foreach (var row in Rows)
        {
            var keys = new List<uint>(MaxGemsPerSet);
            foreach (var cell in row.Cells)
            {
                var text = cell.KeyText?.Trim();
                if (string.IsNullOrEmpty(text))
                {
                    keys.Add(0);
                    continue;
                }
                if (!uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var k))
                {
                    StatusMessage = UiText.Format("GemSetsInvalidKey",
                        "Set {0}: \"{1}\" isn't a valid ItemKey (decimal u32). Save aborted.",
                        row.Index + 1, text);
                    return;
                }
                if (k != 0 && _isGem?.Invoke(k) == false)
                {
                    StatusMessage = UiText.Format("GemSetsNotAGem",
                        "Set {0}: {1} is not a gem; a socket only holds gems. Save aborted.",
                        row.Index + 1, k);
                    return;
                }
                keys.Add(k);
            }
            // Keep each key in its socket's position; an empty cell is 0
            // ("leave this socket"), and trailing ones carry nothing.
            while (keys.Count > 0 && keys[^1] == 0)
            {
                keys.RemoveAt(keys.Count - 1);
            }
            built.Add(new CustomGemSet
            {
                Label = string.IsNullOrWhiteSpace(row.Label) ? UiText.Format("CustomSetName", "Custom Set {0}", row.Index + 1) : row.Label,
                GemKeys = keys.ToArray(),
            });
        }
        // Persist via the existing AppSettingsStore.
        var existing = AppSettingsStore.Load(_paths.LocalAppDataDirectory);
        var updated = existing with { CustomGemSets = built.ToArray() };
        if (!AppSettingsStore.TrySave(_paths.LocalAppDataDirectory, updated))
        {
            StatusMessage = UiText.Get("GemSetsSaveFailed",
                "Save failed (couldn't write settings.json). Custom sets not persisted.");
            return;
        }
        Saved = true;
        StatusMessage = UiText.Format("GemSetsSaved",
            "Saved {0} custom set definition(s). They are in the Apply Set list now.",
            built.Count);
    }

    /// <summary>
    /// Reload from disk — discards in-progress edits + resets to the
    /// most-recently-persisted state.
    /// </summary>
    public IReadOnlyList<CustomGemSet> GetCurrentlyPersistedSets()
    {
        var settings = AppSettingsStore.Load(_paths.LocalAppDataDirectory);
        return settings.CustomGemSets ?? Array.Empty<CustomGemSet>();
    }
}

/// <summary>
/// One editable custom-set row. Label + 5 cells; each cell is an
/// editable ItemKey decimal string. Save serialises to
/// <see cref="CustomGemSet"/>.
/// </summary>
public sealed partial class CustomGemSetEditorRow : ObservableObject
{
    public int Index { get; }
    public ObservableCollection<CustomGemSetEditorCell> Cells { get; } = new();

    [ObservableProperty]
    private string _label;

    private CustomGemSetEditorRow(int index, string label)
    {
        Index = index;
        _label = label;
    }

    public static CustomGemSetEditorRow From(CustomGemSet? source, int index)
    {
        var label = source?.Label ?? UiText.Format("CustomSetName", "Custom Set {0}", index + 1);
        var row = new CustomGemSetEditorRow(index, label);
        for (var i = 0; i < CustomGemSetsEditorViewModel.MaxGemsPerSet; i++)
        {
            var key = (source?.GemKeys is { } keys && i < keys.Length) ? keys[i] : 0u;
            row.Cells.Add(new CustomGemSetEditorCell
            {
                Index = i,
                KeyText = key == 0
                    ? string.Empty
                    : key.ToString(CultureInfo.InvariantCulture),
            });
        }
        return row;
    }
}

/// <summary>One cell in the per-set 5-column ItemKey grid.</summary>
public sealed partial class CustomGemSetEditorCell : ObservableObject
{
    public int Index { get; init; }
    [ObservableProperty]
    private string? _keyText;
}
