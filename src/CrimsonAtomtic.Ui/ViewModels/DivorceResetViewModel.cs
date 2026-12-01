using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CrimsonAtomtic.Ui.Services;

namespace CrimsonAtomtic.Ui.ViewModels;

/// <summary>
/// VM for Tools → Reset Divorced NPCs. One row per NPC and hero that read
/// Divorced; the ticked ones go back to no relationship through
/// <see cref="MainWindowViewModel.ResetDivorcedAsync"/>.
/// </summary>
public sealed partial class DivorceResetViewModel : ObservableObject
{
    /// <summary>Kliff, the hero whose reset was tried in the game.</summary>
    private const uint TriedHeroKey = 1;

    private readonly MainWindowViewModel _main;
    private int _withheld;

    // The mutation version the rows were scanned at.
    private ulong _scannedAt;

    /// <summary>Wired by the window code-behind to a yes/no confirm dialog.</summary>
    public Func<string, string, Task<bool>>? ConfirmRequested { get; set; }

    public ObservableCollection<DivorcedRow> Rows { get; } = [];

    [ObservableProperty]
    private string? _statusMessage;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ResetSelectedCommand))]
    private bool _isBusy;

    /// <summary>True when there is a divorce to reset.</summary>
    public bool HasRows => Rows.Count > 0;

    /// <summary>Why there is nothing to list.</summary>
    public string EmptySummary => _withheld == 0
        ? UiText.Get("MaritalNone", "No divorced NPC in this save.")
        : UiText.Format("MaritalNoneOffered",
            "{0} divorced NPC(s) in this save cannot be reset here: a witch, or a character the game data does not list as marriageable.",
            _withheld);

    private DivorceResetViewModel(MainWindowViewModel main) => _main = main;

    public static async Task<DivorceResetViewModel> CreateAsync(MainWindowViewModel main)
    {
        ArgumentNullException.ThrowIfNull(main);
        var vm = new DivorceResetViewModel(main);
        await vm.RescanAsync().ConfigureAwait(true);
        vm.StatusMessage = vm.HasRows
            ? UiText.Format("MaritalHeaderStatus", "{0} divorced relationship(s). Tick the ones to reset.", vm.Rows.Count)
            : vm.EmptySummary;
        return vm;
    }

    private async Task RescanAsync()
    {
        _scannedAt = _main.CurrentMutationVersion();
        var scan = await Task.Run(_main.ScanDivorced).ConfigureAwait(true);
        _withheld = scan.Withheld;
        Rows.Clear();
        foreach (var e in scan.Resettable)
        {
            Rows.Add(new DivorcedRow(e, Name(e.NpcKey), Name(e.HeroKey), tried: e.HeroKey == TriedHeroKey));
        }
    }

    private string Name(uint characterKey)
    {
        var name = _main.Localization.ResolveByFieldTypeName("CharacterKey", characterKey);
        return string.IsNullOrEmpty(name) ? characterKey.ToString(CultureInfo.InvariantCulture) : name;
    }

    private bool CanAct => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task ResetSelected()
    {
        var picked = Rows.Where(r => r.IsChecked).ToList();
        if (picked.Count == 0)
        {
            StatusMessage = UiText.Get("MaritalNoneTicked", "Nothing is ticked.");
            return;
        }
        if (ConfirmRequested is { } ask
            && !await ask(UiText.Get("MaritalConfirmTitle", "Reset divorced NPCs?"),
                UiText.Format("MaritalConfirmBody",
                    "Put {0} divorced relationship(s) back to no relationship, so the NPC can be courted again?\n\n{1}\n\nReversible by reloading the save without writing.",
                    picked.Count, string.Join('\n', picked.Select(r => $"{r.NpcName} — {r.HeroName}")))).ConfigureAwait(true))
        {
            StatusMessage = UiText.Get("DialogCancelled", "Cancelled.");
            return;
        }

        // An entry is addressed by block and element index from the scan.
        // Checked once no other write can come between.
        using var writeGate = await WriteGate.EnterAsync().ConfigureAwait(true);
        if (_main.CurrentMutationVersion() != _scannedAt)
        {
            await RescanAsync().ConfigureAwait(true);
            StatusMessage = UiText.Get("SaStale",
                "The save changed since this list was built, so it has been rebuilt. Check the ticks and run again.");
            return;
        }

        IsBusy = true;
        try
        {
            var error = await _main.ResetDivorcedAsync(picked.Select(r => r.Entry).ToList()).ConfigureAwait(true);
            await RescanAsync().ConfigureAwait(true);
            StatusMessage = error is null
                ? UiText.Format("MaritalDone", "Done: reset {0} relationship(s). Saved to the file on File → Save.", picked.Count)
                : UiText.Format("MaritalFailed", "Nothing was changed: {0}", ErrorText.Of(error));
        }
        finally
        {
            IsBusy = false;
        }
    }
}

/// <summary>One divorced NPC and hero, and its tick.</summary>
public sealed partial class DivorcedRow : ObservableObject
{
    internal DivorcedRow(DivorcedEntry entry, string npcName, string heroName, bool tried)
    {
        Entry = entry;
        NpcName = npcName;
        HeroName = heroName;
        TriedText = tried
            ? UiText.Get("MaritalTried", "Tried in game")
            : UiText.Get("MaritalNotTried", "Not tried in game");
    }

    internal DivorcedEntry Entry { get; }

    public string NpcName { get; }

    public string KeyText => Entry.NpcKey.ToString(CultureInfo.InvariantCulture);

    public string HeroName { get; }

    /// <summary>★ while the save still has the NPC travelling with the hero, which the reset ends.</summary>
    public string PartyText => Entry.IsParty ? "★" : string.Empty;

    /// <summary>Whether a reset for this hero was tried in the game.</summary>
    public string TriedText { get; }

    [ObservableProperty]
    private bool _isChecked;
}
