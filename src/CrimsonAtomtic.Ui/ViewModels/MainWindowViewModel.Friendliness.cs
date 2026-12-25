using CommunityToolkit.Mvvm.Input;
using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.Ui.Services;

namespace CrimsonAtomtic.Ui.ViewModels;

/// <summary>
/// Tools → Raise Animal / NPC Friendliness: ask, then hand the loaded save
/// to <see cref="FriendlinessService"/> and do the view-model bookkeeping.
/// </summary>
public sealed partial class MainWindowViewModel
{
    private FriendlinessService? Friendliness() =>
        _loadedPath is null || Summary is not { Blocks: { } blocks }
            ? null
            : new FriendlinessService(loader, _loadedPath, blocks, localization.LookupCharacterInternalName);

    [RelayCommand(CanExecute = nameof(HasSave))]
    private Task RaiseAnimalFriendlinessAsync() => RaiseFriendlinessAsync(FriendlinessGroup.Animals);

    [RelayCommand(CanExecute = nameof(HasSave))]
    private Task RaiseNpcFriendlinessAsync() => RaiseFriendlinessAsync(FriendlinessGroup.Npcs);

    /// <summary>
    /// Count what <paramref name="group"/> would change, ask, then raise it.
    /// Nothing is written without the game data, which tells an animal from
    /// a person.
    /// </summary>
    internal async Task RaiseFriendlinessAsync(FriendlinessGroup group)
    {
        BulkOpStatus = null;
        var document = _documentNumber;
        if (ConfirmRequested is not { } ask || Friendliness() is not { } service)
        {
            return;
        }
        if (localization.CharacterCount == 0)
        {
            BulkOpStatus = UiText.Get("FriendlinessNoCharacterInfo",
                "Nothing to do: characterinfo is not loaded (no game install configured), so animals and NPCs cannot be told apart.");
            return;
        }
        var groupName = group == FriendlinessGroup.Animals
            ? UiText.Get("FriendlinessGroupAnimals", "animal")
            : UiText.Get("FriendlinessGroupNpcs", "NPC");
        FriendlinessScan scan;
        try
        {
            scan = await Task.Run(() => service.Scan(group));
        }
        catch (CrimsonSaveException ex)
        {
            BulkOpStatus = UiText.Format("FriendlinessFailed", "Raising friendliness failed: {0}", ErrorText.Of(ex));
            return;
        }
        if (scan.Below.Count == 0)
        {
            BulkOpStatus = UiText.Format("FriendlinessNothingToDo",
                "Nothing to do: all {0} {1} friendliness value(s) are already {2} or more.",
                scan.AtOrAbove, groupName, FriendlinessService.Target);
            return;
        }
        var title = group == FriendlinessGroup.Animals
            ? UiText.Get("FriendlinessConfirmTitleAnimals", "Raise animal friendliness?")
            : UiText.Get("FriendlinessConfirmTitleNpcs", "Raise NPC friendliness?");
        var body = UiText.Format("FriendlinessConfirmBody",
            "Set {0} {1} friendliness value(s) below {2} to {2}?\n\n"
            + "{3} already {2} or more are left alone. {4} character(s) the game data does not name are skipped.\n\n"
            + "Written to the file on the next File → Save.",
            scan.Below.Count, groupName, FriendlinessService.Target, scan.AtOrAbove, scan.Unnamed);
        if (!await ask(title, body))
        {
            BulkOpStatus = UiText.Get("DialogCancelled", "Cancelled.");
            return;
        }

        // The question left the other windows usable, so the service scans
        // again under the gate and writes what it finds then.
        using var writeGate = await WriteGate.EnterAsync().ConfigureAwait(true);
        if (document != _documentNumber)
        {
            RefuseForAnotherSave();
            return;
        }
        int raised;
        try
        {
            raised = await Task.Run(() => service.Raise(group)).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is CrimsonSaveException or InvalidOperationException)
        {
            BulkOpStatus = UiText.Format("FriendlinessFailed", "Raising friendliness failed: {0}", ErrorText.Of(ex));
            return;
        }
        if (raised == 0)
        {
            return;
        }
        RefreshSelectedBlockSilently();
        IsDirty = true;
        Journal.Log(UiText.Get("JournalCatFriendliness", "Friendliness"),
            UiText.Format("JournalFriendlinessRaised", "Raised {0} {1} friendliness value(s) to {2}",
                raised, groupName, FriendlinessService.Target));
        OnPropertyChanged(nameof(WindowTitle));
        BulkOpStatus = UiText.Format("FriendlinessDone", "Done: raised {0} {1} friendliness value(s) to {2}.",
            raised, groupName, FriendlinessService.Target);
    }
}
