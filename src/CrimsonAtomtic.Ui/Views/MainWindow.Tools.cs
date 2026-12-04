using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;

namespace CrimsonAtomtic.Ui.Views;

/// <summary>
/// The Tools menu: each handler builds its window's view model and shows it.
/// </summary>
public sealed partial class MainWindow
{
    // Counts the documents opened, so a tool whose scan outlives its document
    // is not shown over the next one.
    private int _documentNo;

    private readonly record struct OpenDocument(
        MainWindowViewModel Vm, string Path, IReadOnlyList<BlockSummary> Blocks, int No);

    /// <summary>The loaded save a tool is about to work on, or null without one.</summary>
    private OpenDocument? CurrentDocument() =>
        DataContext is MainWindowViewModel { LoadedPath: { } path, Summary.Blocks: { } blocks } vm
            ? new OpenDocument(vm, path, blocks, _documentNo)
            : null;

    /// <summary>
    /// Show a tool window over <paramref name="doc"/>; when
    /// <paramref name="wrote"/> says so, its closing marks the save dirty.
    /// </summary>
    private void ShowTool(OpenDocument doc, Window tool, Func<bool>? wrote = null)
    {
        if (doc.No != _documentNo)
        {
            return;
        }
        if (wrote is not null)
        {
            tool.Closed += (_, _) =>
            {
                if (wrote())
                {
                    doc.Vm.MarkDirtyFromExternalEdit();
                }
            };
        }
        tool.Show(this);
    }

    private Task<bool> ConfirmAsync(string title, string message) => ConfirmDialog.ShowAsync(this, title, message);

    private static string Describe(CrimsonSaveException ex) => ErrorText.Of(ex);

    /// <summary>
    /// When the dye list is stale (the save changed since it was scanned),
    /// rescan it instead of acting on a row whose item path may now name a
    /// different item, and tell the user to pick again.
    /// </summary>
    private bool RefreshIfStale(DyeEditorViewModel dyes)
    {
        if (!dyes.IsStale)
        {
            return false;
        }
        dyes.RefreshAsync().SafeFireAndForget();
        _ = ConfirmDialog.ShowAlertAsync(this,
            UiText.Get("DyeListRefreshedTitle", "List refreshed"),
            UiText.Get("DyeListRefreshedBody",
                "The save changed since this list was built, so it has been rebuilt. Pick the item again."));
        return true;
    }

    /// <summary>
    /// Edit Item Dyes. The list opens at once and fills itself from a
    /// background scan; its rows open the slot editor or add a first dye.
    /// </summary>
    private void OnEditItemDyesClick(object? sender, RoutedEventArgs e)
    {
        if (CurrentDocument() is not { } doc)
        {
            return;
        }
        var vm = doc.Vm;
        var dyes = new DyeEditorViewModel(vm.GetSaveLoader(), vm.Localization, vm.Journal, doc.Path);

        dyes.EditRequested += row =>
        {
            if (RefreshIfStale(dyes))
            {
                return;
            }
            DyeSlotEditorViewModel slots;
            try
            {
                slots = new DyeSlotEditorViewModel(vm.GetSaveLoader(), vm.Localization, vm.Journal, doc.Path, row);
            }
            catch (CrimsonSaveException ex)
            {
                _ = ConfirmDialog.ShowAlertAsync(this,
                    UiText.Get("DyeSlotOpenFailedTitle", "Could not open slot editor"), Describe(ex));
                return;
            }
            var child = new DyeSlotEditorWindow { DataContext = slots };
            child.Closed += (_, _) =>
            {
                if (slots.IsDirty)
                {
                    dyes.NotifyChildApplied();
                    dyes.RefreshAsync().SafeFireAndForget();
                }
            };
            ShowTool(doc, child);
        };

        dyes.AddDyeRequested += async row =>
        {
            if (RefreshIfStale(dyes)
                || vm.Localization.LookupDyeSlotNumbers(row.ItemKey) is not { Count: > 0 } slotNumbers)
            {
                return;
            }
            var picker = new DyeSlotPickerViewModel(row.ItemKey, row.ItemName, slotNumbers, vm.Localization);
            // The picker is modal, but another tool may have edited meanwhile.
            if (await DyeSlotPickerWindow.ShowAsync(this, picker) is not int slotNo || RefreshIfStale(dyes))
            {
                return;
            }
            if (await dyes.AddDyeAsync(row, slotNo) is { } failure)
            {
                await ConfirmDialog.ShowAlertAsync(this, failure.Title, failure.Body);
                return;
            }
            vm.MarkDirtyFromExternalEdit();
            await dyes.RefreshAsync();
        };

        ShowTool(doc, new DyeEditorWindow { DataContext = dyes }, () => dyes.IsDirty);
        dyes.RefreshAsync().SafeFireAndForget();
    }

    /// <summary>Vendor Buyback: what each store holds for buying back, with Remove and Jump.</summary>
    private async void OnVendorBuybackClick(object? sender, RoutedEventArgs e)
    {
        if (CurrentDocument() is not { } doc)
        {
            return;
        }
        var vm = doc.Vm;
        // The scan reads every store block; off the UI thread.
        var buyback = await Task.Run(() => VendorBuybackViewModel.TryCreate(
            vm.GetSaveLoader(), vm.Localization, vm.Journal, doc.Path, doc.Blocks));
        if (buyback is null)
        {
            await ConfirmDialog.ShowAlertAsync(this,
                UiText.Get("VendorBuybackNotAvailableTitle", "No buyback entries"),
                UiText.Get("VendorBuybackNotAvailableBody", "No sold items in any store's buyback queue."));
            return;
        }
        var child = new VendorBuybackWindow { DataContext = buyback };
        // The main window's field editor then edits the sold item like any other.
        buyback.JumpToItemRequested += row =>
        {
            child.Close();
            vm.NavigateToVendorBuybackItemAsync(row.BlockIndex, row.StoreElementIdx, row.BuybackElementIdx)
                .SafeFireAndForget();
        };
        ShowTool(doc, child, () => buyback.IsDirty);
    }

    /// <summary>World Map: the save's positions over the basemap picked last time.</summary>
    private async void OnWorldMapClick(object? sender, RoutedEventArgs e)
    {
        if (CurrentDocument() is not { } doc)
        {
            return;
        }
        var map = await WorldMapViewModel.CreateAsync(doc.Vm.GetSaveLoader(), doc.Vm.GetPlatformPaths(), doc.Vm.Localization);
        ShowTool(doc, new WorldMapWindow { DataContext = map });
    }

    /// <summary>Edit Abyss Gates: each gate's state.</summary>
    private async void OnEditAbyssGatesClick(object? sender, RoutedEventArgs e)
    {
        if (CurrentDocument() is not { } doc)
        {
            return;
        }
        var vm = doc.Vm;
        AbyssGatesViewModel gates;
        try
        {
            gates = await AbyssGatesViewModel.CreateAsync(
                vm.GetSaveLoader(), vm.Localization, vm.Journal, doc.Path, doc.Blocks);
        }
        catch (CrimsonSaveException ex)
        {
            await ConfirmDialog.ShowAlertAsync(this,
                UiText.Get("AbyssGatesLoadFailedTitle", "Could not load abyss gates"),
                UiText.Format("AbyssGatesLoadFailedBody", "Failed to scan save: {0} (code {1})",
                    ErrorText.Of(ex), ex.ErrorCode));
            return;
        }
        if (gates.Rows.Count == 0)
        {
            await ConfirmDialog.ShowAlertAsync(this,
                UiText.Get("AbyssGatesNotAvailableTitle", "No abyss gates"),
                UiText.Get("AbyssGatesNotAvailableBody", "Scan returned 0 rows."));
            return;
        }
        ShowTool(doc, new AbyssGatesWindow { DataContext = gates }, () => gates.IsDirty);
    }

    // Unlock Mounts, Knowledge, Known Dyes, the challenges, faction nodes,
    // relations and contributions write through the main view model, which
    // marks the save dirty itself.
    private void OnUnlockMountsClick(object? sender, RoutedEventArgs e)
    {
        if (CurrentDocument() is { } doc)
        {
            ShowTool(doc, new MountUnlockWindow { DataContext = new MountUnlockViewModel(doc.Vm, doc.Vm.Localization) });
        }
    }

    private async void OnEditKnowledgeClick(object? sender, RoutedEventArgs e)
    {
        if (CurrentDocument() is not { } doc)
        {
            return;
        }
        var knowledge = await KnowledgeEditorViewModel.CreateAsync(doc.Vm, doc.Vm.Localization);
        knowledge.ConfirmRequested = ConfirmAsync;
        ShowTool(doc, new KnowledgeEditorWindow { DataContext = knowledge });
    }

    private async void OnKnownDyesClick(object? sender, RoutedEventArgs e)
    {
        if (CurrentDocument() is { } doc)
        {
            var known = await KnownDyesViewModel.CreateAsync(doc.Vm, doc.Vm.Localization);
            ShowTool(doc, new KnownDyesWindow { DataContext = known });
        }
    }

    /// <summary>
    /// Complete Sealed Abyss Artifact Challenges. Opens even when the strict
    /// scan finds none, since the user can widen it there; without any
    /// artifact in the game data the status footer says why instead.
    /// </summary>
    private async void OnCompleteSealedArtifactChallengesClick(object? sender, RoutedEventArgs e)
    {
        if (CurrentDocument() is not { } doc)
        {
            return;
        }
        var challenges = await SealedArtifactChallengeViewModel.CreateAsync(doc.Vm);
        if (!challenges.HasRelevantData)
        {
            doc.Vm.BulkOpStatus = challenges.NoCandidatesSummary;
            return;
        }
        challenges.ConfirmRequested = ConfirmAsync;
        ShowTool(doc, new SealedArtifactChallengeWindow { DataContext = challenges });
    }

    /// <summary>Edit Faction Nodes; a save without any says so in the status footer.</summary>
    private async void OnEditFactionNodesClick(object? sender, RoutedEventArgs e)
    {
        if (CurrentDocument() is not { } doc)
        {
            return;
        }
        var nodes = await FactionNodeEditorViewModel.CreateAsync(doc.Vm);
        if (!nodes.HasNodes)
        {
            doc.Vm.BulkOpStatus = FactionNodeEditorViewModel.NoNodesSummary;
            return;
        }
        nodes.ConfirmRequested = ConfirmAsync;
        ShowTool(doc, new FactionNodeEditorWindow { DataContext = nodes });
    }

    /// <summary>Edit Faction Relations; a save without factions says so in the status footer.</summary>
    private async void OnEditFactionRelationsClick(object? sender, RoutedEventArgs e)
    {
        if (CurrentDocument() is not { } doc)
        {
            return;
        }
        var relations = await FactionRelationEditorViewModel.CreateAsync(doc.Vm);
        if (!relations.HasFactions)
        {
            doc.Vm.BulkOpStatus = FactionRelationEditorViewModel.NoFactionsSummary;
            return;
        }
        relations.ConfirmRequested = ConfirmAsync;
        ShowTool(doc, new FactionRelationEditorWindow { DataContext = relations });
    }

    /// <summary>Edit Contributions; without iteminfo there is no catalog, and the status footer says so.</summary>
    private async void OnEditContributionsClick(object? sender, RoutedEventArgs e)
    {
        if (CurrentDocument() is not { } doc)
        {
            return;
        }
        var contributions = await ContributionEditorViewModel.CreateAsync(doc.Vm);
        if (!contributions.HasCatalog)
        {
            doc.Vm.BulkOpStatus = ContributionEditorViewModel.NoCatalogSummary;
            return;
        }
        contributions.ConfirmRequested = ConfirmAsync;
        ShowTool(doc, new ContributionEditorWindow { DataContext = contributions });
    }

    /// <summary>Reset Divorced NPCs; a save without one to reset says so in the status footer.</summary>
    private async void OnResetDivorcedClick(object? sender, RoutedEventArgs e)
    {
        if (CurrentDocument() is not { } doc)
        {
            return;
        }
        var divorced = await DivorceResetViewModel.CreateAsync(doc.Vm);
        if (!divorced.HasRows)
        {
            doc.Vm.BulkOpStatus = divorced.EmptySummary;
            return;
        }
        divorced.ConfirmRequested = ConfirmAsync;
        ShowTool(doc, new DivorceResetWindow { DataContext = divorced });
    }

    /// <summary>Find Items: a search across every bag. Go jumps the main window and leaves the list open.</summary>
    private void OnFindItemsClick(object? sender, RoutedEventArgs e)
    {
        if (CurrentDocument() is not { } doc)
        {
            return;
        }
        var find = new FindItemsViewModel(doc.Vm.GetSaveLoader(), doc.Vm.Localization);
        find.GotoRequested += row => ComeForwardAfter(doc.Vm.NavigateToInventoryItemAsync(row.Record)).SafeFireAndForget();
        ShowTool(doc, new FindItemsWindow { DataContext = find });
    }

    /// <summary>Bring the main window in front of a still-open picker once it has navigated.</summary>
    private async Task ComeForwardAfter(Task navigation)
    {
        await navigation;
        Activate();
    }

    /// <summary>Browse Characters / NPCs; needs game data, not a save.</summary>
    private void OnBrowseCharactersClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel { Localization: { CharacterCount: > 0 } localization })
        {
            new CharacterPickerWindow { DataContext = new CharacterPickerViewModel(localization) }.Show(this);
        }
    }

    /// <summary>
    /// Browse Character References. Jump goes to the owning top-level block:
    /// the flat listing carries no path below it.
    /// </summary>
    private void OnBrowseCharacterRefsClick(object? sender, RoutedEventArgs e)
    {
        if (CurrentDocument() is not { } doc)
        {
            return;
        }
        var refs = new CharacterRefsBrowserViewModel(doc.Vm.GetSaveLoader(), doc.Vm.Localization, doc.Blocks);
        var child = new CharacterRefsBrowserWindow { DataContext = refs };
        refs.JumpToBlockRequested += block =>
        {
            child.Close();
            doc.Vm.NavigateToTopLevelBlockAsync(block).SafeFireAndForget();
        };
        ShowTool(doc, child);
    }

    /// <summary>
    /// The edit panel's "Pick character…": fills the selected field's text,
    /// which Apply then commits.
    /// </summary>
    private async void OnPickCharacterClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel { SelectedField: { } field } vm
            || vm.Localization.CharacterCount == 0)
        {
            return;
        }
        var dlg = new CharacterPickerWindow
        {
            DataContext = new CharacterPickerViewModel(vm.Localization, isPickMode: true),
        };
        if (await dlg.ShowDialog<uint?>(this) is { } key)
        {
            field.RawText = key.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// "Pick item…": the item picker as a dialog whose row button closes it
    /// with that item's key, written to the textbox for the user to Apply.
    /// </summary>
    private async void OnPickItemClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel { SelectedField: { } field } vm
            || vm.Localization.ItemCount == 0)
        {
            return;
        }
        var picker = ItemPickerViewModel.ForField(vm.Localization, vm.IsSelectedFieldSocketGem);
        var dlg = new ItemPickerWindow { DataContext = picker };
        picker.AddItemRequested += key => dlg.Close(key);
        if (await dlg.ShowDialog<uint?>(this) is { } key)
        {
            field.RawText = key.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    private void OnBrowseItemsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
        {
            OpenAddItemPicker(vm);
        }
    }

    /// <summary>A row's "Add Item…": that row becomes the item to clone from.</summary>
    private void OnAddItemFromRowClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
        {
            return;
        }
        if (sender is Control { DataContext: ElementRowViewModel row })
        {
            vm.SelectedElement = row;
        }
        OpenAddItemPicker(vm);
    }

    /// <summary>
    /// The Add Item picker. Its "from X" bar follows the main window's
    /// selection while it stays open. Without items in the game data there is
    /// nothing to pick, and the status footer already says why.
    /// </summary>
    private void OpenAddItemPicker(MainWindowViewModel vm)
    {
        if (vm.Localization.ItemCount == 0)
        {
            return;
        }
        var picker = new ItemPickerViewModel(vm.Localization)
        {
            ShowTopActionBar = true,
            CanAddToTarget = vm.CanAddItemToCurrentList,
            SourceName = vm.AddItemSourceName,
        };
        picker.AddItemRequested += itemKey => vm.AddItemToCurrentListAsync(itemKey).SafeFireAndForget();
        picker.GotoItemRequested += itemKey => ComeForwardAfter(vm.NavigateToItemByKeyAsync(itemKey)).SafeFireAndForget();

        PropertyChangedEventHandler follow = (_, args) =>
        {
            if (args.PropertyName == nameof(MainWindowViewModel.CanAddItemToCurrentList))
            {
                picker.CanAddToTarget = vm.CanAddItemToCurrentList;
            }
            else if (args.PropertyName == nameof(MainWindowViewModel.AddItemSourceName))
            {
                picker.SourceName = vm.AddItemSourceName;
            }
        };
        vm.PropertyChanged += follow;

        var child = new ItemPickerWindow { DataContext = picker };
        child.Closed += (_, _) => vm.PropertyChanged -= follow;
        child.Show(this);
    }

    /// <summary>Rename Mercenary; a save without a mercenary clan is told so.</summary>
    private async void OnRenameMercenaryClick(object? sender, RoutedEventArgs e)
    {
        if (CurrentDocument() is not { } doc)
        {
            return;
        }
        var vm = doc.Vm;
        var rename = RenameMercenaryViewModel.TryCreate(
            vm.GetSaveLoader(), vm.Localization, vm.Journal, doc.Path, doc.Blocks);
        if (rename is null)
        {
            await ConfirmDialog.ShowAlertAsync(this,
                UiText.Get("RenameMercenaryNotAvailableTitle", "No mercenaries to rename"),
                UiText.Get("RenameMercenaryNotAvailableBody", "MercenaryClanSaveData not found in this save."));
            return;
        }
        ShowTool(doc, new RenameMercenaryWindow { DataContext = rename }, () => rename.IsDirty);
    }

    /// <summary>Edit Item Sockets; Change Gem opens a gem-only item picker over it.</summary>
    private async void OnEditItemSocketsClick(object? sender, RoutedEventArgs e)
    {
        if (CurrentDocument() is not { } doc)
        {
            return;
        }
        var vm = doc.Vm;
        SocketEditorViewModel? sockets;
        try
        {
            var customSets = vm.LoadCustomGemSets();
            sockets = await Task.Run(() => SocketEditorViewModel.TryCreate(
                vm.GetSaveLoader(), vm.Localization, vm.Journal, doc.Path, customSets));
        }
        catch (CrimsonSaveException ex)
        {
            await ConfirmDialog.ShowAlertAsync(this,
                UiText.Get("OpenSaveFailedTitle", "Could not open save"),
                UiText.Format("OpenSaveFailedBody",
                    "Failed to load the save file: {0}. The file may be corrupt, locked by the running game, or from an unsupported version.",
                    ErrorText.Of(ex)));
            return;
        }
        if (sockets is null)
        {
            await ConfirmDialog.ShowAlertAsync(this,
                UiText.Get("SocketEditorNotAvailableTitle", "No filled sockets"),
                UiText.Get("SocketEditorNotAvailableBody", "No sockets to edit."));
            return;
        }
        var child = new SocketEditorWindow { DataContext = sockets };
        sockets.ChangeGemRequested += row => OpenGemPicker(child, sockets, row);
        ShowTool(doc, child, () => sockets.IsDirty);
    }

    private static void OpenGemPicker(SocketEditorWindow owner, SocketEditorViewModel sockets, SocketRow row)
    {
        var localization = sockets.Localization ?? throw new InvalidOperationException("localization not attached");
        var gems = new ItemPickerViewModel(localization, key => localization.IsGem(key) == true)
        {
            ActionButtonLabel = UiText.Get("GemPickerPick", "Pick"),
            ActionButtonTooltip = UiText.Get("GemPickerPickTip", "Apply this gem to the selected socket."),
        };
        var picker = new ItemPickerWindow { DataContext = gems };
        gems.AddItemRequested += gemKey =>
        {
            picker.Close();
            sockets.ApplyGemPickAsync(row, gemKey).SafeFireAndForget();
        };
        picker.Show(owner);
    }
}
