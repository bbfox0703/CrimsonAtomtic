using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// The edit panel's value dropdown: which fields get one, and how it and the
/// textbox follow each other.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class FieldValueChoicesTests(GameDataFixture game)
{
    private static DecodedFieldRow Row(string name, string typeName, string tag, string? value) => new(
        FieldIndex: 1, Name: name, TypeName: typeName, MetaKind: 0, MetaSize: 1, MetaAux: 0,
        Present: value is not null, Kind: value is null ? "absent" : "fixed_prefix",
        Value: value is null ? "(absent)" : $"{value} <{tag}>", Start: 0, End: 0, Note: "",
        Child: null, Elements: null, ScalarTag: tag);

    private static DecodedFieldRow MaritalState(string? value) =>
        Row(SaveSchemaNames.MaritalState, SaveSchemaNames.NpcMaritalStateType, "u8", value);

    private static BlockDetails Block(string className, params DecodedFieldRow[] fields) =>
        new(0, className, 0, 0, "", "", fields, []);

    private static FieldValueChoiceSet? For(string root, string enclosing, DecodedFieldRow row) =>
        FieldValueChoices.For(root, Block(enclosing, row), row);

    private static FieldRowViewModel Vm(DecodedFieldRow row, string root = SaveSchemaNames.FieldNpcSaveData,
        string enclosing = "FieldNPCMaritialStateSaveData") =>
        new(row, [], null, For(root, enclosing, row));

    [Fact]
    public void MaritalState_ListsTheFourStates_SingleAsAbsent()
    {
        var set = For(SaveSchemaNames.FieldNpcSaveData, "x", MaritalState("2"))!;
        Assert.True(set.NamesValue);
        Assert.Equal([null, "1", "2", "3"], set.Items.Select(c => c.RawValue));
    }

    [Fact]
    public void Exp_IsAffinityOnlyInsideAnNpc()
    {
        var exp = Row(SaveSchemaNames.Exp, "TExperience", "u64", "10");
        var npc = For(SaveSchemaNames.FieldNpcSaveData, SaveSchemaNames.ExperienceLevelSaveData, exp);
        Assert.Equal([null, "20", "50", "100"], npc!.Items.Select(c => c.RawValue));
        Assert.Null(For("MercenaryClanSaveData", SaveSchemaNames.ExperienceLevelSaveData, exp));
        Assert.Null(For(SaveSchemaNames.FieldNpcSaveData, SaveSchemaNames.FieldNpcSaveData, exp));
    }

    [Fact]
    public void Bool_ListsUnsetTrueAndFalse_AndAnIntegerNone()
    {
        var party = For("x", "y", Row(SaveSchemaNames.IsParty, "bool", "bool", null));
        Assert.Equal([null, "true", "false"], party!.Items.Select(c => c.RawValue));
        Assert.False(party.ConfirmUnset);
        Assert.Null(For("x", "y", Row("_count", "u32", "u32", "5")));
    }

    [Fact]
    public void EnchantLevel_ListsUnsetThenOneToTen()
    {
        var set = For(SaveSchemaNames.InventorySaveData, SaveSchemaNames.ItemSaveData,
            Row("_enchantLevel", SaveSchemaNames.EnchantLevelType, "u16", "4"))!;
        Assert.Equal([null, .. Enumerable.Range(1, 10).Select(n => n.ToString(System.Globalization.CultureInfo.InvariantCulture))],
            set.Items.Select(c => c.RawValue));
    }

    [Fact]
    public void ValidSocketCount_StopsAtTheItemsOwnMaximum()
    {
        var valid = Row(SaveSchemaNames.ValidSocketCount, "TSocketSlotNo", "u8", "2");
        var item = Block(SaveSchemaNames.ItemSaveData, valid, Row(SaveSchemaNames.MaxSocketCount, "TSocketSlotNo", "u8", "3"));
        Assert.Equal([null, "1", "2", "3"], FieldValueChoices.For("x", item, valid)!.Items.Select(c => c.RawValue));
        Assert.Equal(1 + FieldValueChoices.SocketCountMax,
            FieldValueChoices.For("x", Block(SaveSchemaNames.ItemSaveData, valid), valid)!.Items.Count);
        Assert.Null(For("x", "y", Row(SaveSchemaNames.MaxSocketCount, "TSocketSlotNo", "u8", "5")));
    }

    [Fact]
    public void Endurance_OffersTheMaximumAndUnbreakable()
    {
        var gem = Row("_currentEndurance", SaveSchemaNames.EnduranceType, "u16", "95");
        var socket = For(SaveSchemaNames.InventorySaveData, SaveSchemaNames.ItemSocketSaveData, gem)!;
        Assert.Equal([null, "100", "65535"], socket.Items.Select(c => c.RawValue));
        Assert.True(socket.ConfirmUnset);

        var sharpness = For("x", SaveSchemaNames.ItemSaveData, Row(SaveSchemaNames.Sharpness, SaveSchemaNames.EnduranceType, "u16", null))!;
        Assert.Equal([null, "100", "65535"], sharpness.Items.Select(c => c.RawValue));
        Assert.False(sharpness.ConfirmUnset);

        var endurance = Vm(Row(SaveSchemaNames.Endurance, SaveSchemaNames.EnduranceType, "u16", "65535"),
            SaveSchemaNames.InventorySaveData, SaveSchemaNames.ItemSaveData);
        Assert.Equal([null, "65535"], endurance.Choices.Select(c => c.RawValue));
        Assert.Equal("65535 — unbreakable", endurance.ResolvedName);
    }

    /// <summary>An item's own endurance tops out at the item table's maximum for it.</summary>
    [Fact]
    public void Endurance_OfAnItemReadsItsMaximumFromTheItemTable_Live()
    {
        if (game.Localization is not { } localization) return;
        var key = LiveEdit.ItemKeys(localization).First(k => localization.LookupItemInfoSummary(k) is { MaxEndurance: > 0 and < 65535 });
        var max = localization.LookupItemInfoSummary(key)!.Value.MaxEndurance;
        var endurance = Row(SaveSchemaNames.Endurance, SaveSchemaNames.EnduranceType, "u16", "1");
        var item = Block(SaveSchemaNames.ItemSaveData, endurance, Row(SaveSchemaNames.ItemKey, "ItemKey", "u32",
            key.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        var set = FieldValueChoices.For(SaveSchemaNames.InventorySaveData, item, endurance, localization)!;
        Assert.Equal([null, max.ToString(System.Globalization.CultureInfo.InvariantCulture), "65535"],
            set.Items.Select(c => c.RawValue));
    }

    [Fact]
    public void InventoryKey_NamesTheContainers_AndUnsettingItAsksFirst()
    {
        var vm = Vm(Row(SaveSchemaNames.InventoryKey, SaveSchemaNames.InventoryKeyType, "u16", "2"),
            SaveSchemaNames.InventorySaveData, "InventoryElementSaveData");
        Assert.True(vm.ConfirmUnset);
        Assert.Null(vm.Choices[0].RawValue);
        Assert.Equal("2 — Backpack", vm.SelectedChoice!.Label);
        Assert.Equal(LocalizationProvider.InventoryContainers.Count + 1, vm.Choices.Count);
    }

    [Fact]
    public void PickingAChoice_FillsTheTextbox_AndTypingSelectsTheMatch()
    {
        var vm = Vm(MaritalState(null));
        Assert.Null(vm.SelectedChoice!.RawValue);
        Assert.False(vm.WantsAbsent);

        vm.SelectedChoice = vm.Choices[2];
        Assert.Equal("2", vm.RawText);
        Assert.True(vm.IsDirtyEdit);

        vm.RawText = "3";
        Assert.Same(vm.Choices[3], vm.SelectedChoice);
        vm.RawText = "7";
        Assert.Null(vm.SelectedChoice);
    }

    [Fact]
    public void Married_NamesItsState_AndPickingSingleAsksForAbsent()
    {
        var vm = Vm(MaritalState("2"));
        Assert.Same(vm.Choices[2], vm.SelectedChoice);
        Assert.Equal(vm.Choices[2].Label, vm.ResolvedName);

        vm.SelectedChoice = vm.Choices[0];
        Assert.Equal(string.Empty, vm.RawText);
        Assert.True(vm.WantsAbsent);

        vm.ApplyCommittedValue(MaritalState(null));
        Assert.False(vm.IsDirtyEdit);
        Assert.False(vm.WantsAbsent);
        Assert.Equal(vm.Choices[0].Label, vm.ResolvedName);
    }

    /// <summary>
    /// On a real item, by the user's steps: enchant 10 and locked, then both
    /// unset, which leaves them absent and asks nothing.
    /// </summary>
    [Fact]
    public async Task ItemFields_SetAndUnsetFromTheDropdown_Live()
    {
        if (game.Localization is not { } localization || TestSaves.Newest() is not { } live) return;
        using var save = new ScratchSave(live);
        using var native = new NativeSaveLoader();
        var vm = await LiveEdit.OpenMainAsync(native, localization, save);
        vm.ConfirmRequested = (title, _) => throw new InvalidOperationException($"unexpected prompt: {title}");
        var item = native.ListInventoryItems(out _).First(r => r.StackCount == 1
            && !LiveEdit.Field(ItemOf(native, r), "_enchantLevel").Present
            && !LiveEdit.Field(ItemOf(native, r), "_isLocked").Present);
        await vm.NavigateToInventoryItemAsync(item);

        await PickAsync("_enchantLevel", "10");
        await PickAsync("_isLocked", "true");
        var (fresh, _) = LiveEdit.WriteAndReload(native, save);
        using (fresh)
        {
            var written = ItemOf(fresh, item);
            Assert.Equal(10, LiveEdit.Scalar(written, "_enchantLevel"));
            Assert.Equal(1, LiveEdit.Scalar(written, "_isLocked"));
        }

        await PickAsync("_enchantLevel", null);
        await PickAsync("_isLocked", null);
        var (again, _) = LiveEdit.WriteAndReload(native, save);
        using (again)
        {
            var written = ItemOf(again, item);
            Assert.False(LiveEdit.Field(written, "_enchantLevel").Present);
            Assert.False(LiveEdit.Field(written, "_isLocked").Present);
        }

        async Task PickAsync(string field, string? raw)
        {
            var row = vm.VisibleFields.Single(f => f.Name == field);
            row.SelectedChoice = row.Choices.Single(c => c.RawValue == raw);
            await vm.CommitFieldEditCommand.ExecuteAsync(row);
            Assert.Null(row.EditError);
            Assert.False(row.IsDirtyEdit);
        }

        BlockDetails ItemOf(NativeSaveLoader loader, InventoryItemRecord r) =>
            LiveEdit.Field(LiveEdit.Field(loader.LoadBlockDetails(save.Path, (int)r.BlockIndex), SaveSchemaNames.InventoryList)
                .Elements![(int)r.InventoryElementIndex], SaveSchemaNames.ItemList).Elements![(int)r.ItemElementIndex];
    }

    /// <summary>
    /// "Pick item…" lists every item the game data has, the DLC's marked, and
    /// only gems for a socket.
    /// </summary>
    [Fact]
    public void ItemPicker_ForAField_ListsBaseAndDlcItems_AndGemsForASocket_Live()
    {
        if (game.Localization is not { } localization || localization.ItemCount == 0) return;
        var all = ItemPickerViewModel.ForField(localization, gemsOnly: false);
        Assert.Equal(localization.ItemCount, all.TotalItems);
        all.SearchText = "dlc_";
        var dlcOnly = LiveEdit.ItemKeys(localization).Count(k => localization.ItemDlcName(k) is not null);
        Assert.Equal(dlcOnly > 0, all.Results.Count > 0);
        Assert.All(all.Results, r => Assert.NotNull(r.DlcName));

        var gems = ItemPickerViewModel.ForField(localization, gemsOnly: true);
        Assert.InRange(gems.TotalItems, 1, all.TotalItems - 1);
    }

    /// <summary>The edit panel offers "Pick item…" on an item's key, and gems on a socket's.</summary>
    [Fact]
    public async Task PickItem_ShowsForAnItemKey_AndNarrowsToGemsInASocket_Live()
    {
        if (game.Localization is not { } localization || TestSaves.Newest() is not { } live) return;
        using var save = new ScratchSave(live);
        using var native = new NativeSaveLoader();
        var vm = await LiveEdit.OpenMainAsync(native, localization, save);
        var item = native.ListInventoryItems(out _).First(r => LiveEdit.FieldOrNull(ItemOf(r), SaveSchemaNames.SocketSaveDataList)
            is { Elements: { Count: > 0 } sockets } && sockets.Any(s => LiveEdit.Field(s, SaveSchemaNames.ItemKey).Present));
        await vm.NavigateToInventoryItemAsync(item);

        vm.SelectedField = vm.VisibleFields.Single(f => f.Name == SaveSchemaNames.StackCount);
        Assert.False(vm.IsSelectedFieldItemKey);
        vm.SelectedField = vm.VisibleFields.Single(f => f.Name == SaveSchemaNames.TransferredItemKey);
        Assert.True(vm.IsSelectedFieldItemKey);
        Assert.False(vm.IsSelectedFieldSocketGem);

        var socketList = vm.CurrentBlock!.Fields.Single(f => f.Name == SaveSchemaNames.SocketSaveDataList);
        vm.DrillIntoFieldCommand.Execute(socketList);
        vm.DrillIntoElementCommand.Execute(socketList.Elements!.First(s => LiveEdit.Field(s, SaveSchemaNames.ItemKey).Present));
        vm.SelectedField = vm.VisibleFields.Single(f => f.Name == SaveSchemaNames.ItemKey);
        Assert.True(vm.IsSelectedFieldSocketGem);

        BlockDetails ItemOf(InventoryItemRecord r) =>
            LiveEdit.Field(LiveEdit.Field(native.LoadBlockDetails(save.Path, (int)r.BlockIndex), SaveSchemaNames.InventoryList)
                .Elements![(int)r.InventoryElementIndex], SaveSchemaNames.ItemList).Elements![(int)r.ItemElementIndex];
    }

    [Fact]
    public void ARowWithoutChoices_KeepsThePlainTextbox()
    {
        var vm = new FieldRowViewModel(Row("_count", "u32", "u32", "5"), []);
        Assert.False(vm.HasChoices);
        vm.RawText = "6";
        Assert.Null(vm.SelectedChoice);
        Assert.Equal(string.Empty, vm.ResolvedName);
    }
}
