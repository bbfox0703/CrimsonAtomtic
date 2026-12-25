using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// One row of an element list: which field names it, whether it has an item
/// icon, and whether it offers "Fill stack(s)".
/// </summary>
public sealed class ElementRowTests
{
    private static DecodedFieldRow Scalar(string name, string typeName, uint value, string tag = "u32") => new(
        FieldIndex: 0, Name: name, TypeName: typeName, MetaKind: 0, MetaSize: 4, MetaAux: 0,
        Present: true, Kind: "fixed_prefix", Value: $"{value} <{tag}>", Start: 0, End: 0, Note: "",
        Child: null, Elements: null, ScalarTag: tag);

    private static DecodedFieldRow Nested(string name, BlockDetails? child, params BlockDetails[] elements) => new(
        FieldIndex: 0, Name: name, TypeName: "x", MetaKind: 0, MetaSize: 0, MetaAux: 0,
        Present: true, Kind: child is null ? "object_list" : "object_locator", Value: "", Start: 0, End: 0, Note: "",
        Child: child, Elements: child is null ? elements : null);

    private static BlockDetails Block(string className, params DecodedFieldRow[] fields) =>
        new(0, className, 0, 0, "", "", fields, []);

    private static BlockDetails Item(uint key) => Block(SaveSchemaNames.ItemSaveData,
        Scalar(SaveSchemaNames.ItemKey, "ItemKey", key), Scalar(SaveSchemaNames.StackCount, "u64", 5, "u64"));

    private static void AssertNamedByItsKey(string typeName)
    {
        Assert.True(LocalizationProvider.CanResolveTypeName(typeName));

        // The game stores some of these keys in two bytes and some in four.
        foreach (var tag in new[] { "u16", "u32" })
        {
            var row = new ElementRowViewModel(
                Block("x", Scalar("_level", "u32", 3), Scalar("_key", typeName, 1234, tag)), null);

            Assert.Equal("1234", row.KeyText);
        }
    }

    [Theory]
    [InlineData("ItemKey")]
    [InlineData("FactionKey")]
    [InlineData("CharacterKey")]
    [InlineData("GimmickInfoKey")]
    [InlineData("LevelGimmickSceneObjectInfoKey")]
    [InlineData("InventoryKey")]
    [InlineData("MissionKey")]
    [InlineData("QuestKey")]
    [InlineData("StageKey")]
    [InlineData("KnowledgeKey")]
    [InlineData("QuestGaugeKey")]
    [InlineData("SkillKey")]
    [InlineData("SubLevelKey")]
    public void AKeyWithAName_FillsTheKeyColumn(string typeName) => AssertNamedByItsKey(typeName);

    /// <summary>Every key type the provider can name names a list row too.</summary>
    [Theory]
    [InlineData("DyeColorGroupInfoKey")]
    [InlineData("StoreKey")]
    [InlineData("StringInfoKey")]
    [InlineData("HouseKey")]
    [InlineData("RoyalSupplyKey")]
    [InlineData("CraftToolKey")]
    [InlineData("CraftToolGroupKey")]
    [InlineData("TriggerRegionKey")]
    [InlineData("GamePlayVariableKey")]
    [InlineData("GlobalGameEventInfoKey")]
    [InlineData("GlobalGameEventGroupKey")]
    [InlineData("GameAdviceInfoKey")]
    [InlineData("GameAdviceGroupKey")]
    [InlineData("ReserveSlotKey")]
    [InlineData("RegionKey")]
    [InlineData("ItemGroupKey")]
    [InlineData("FactionNodeKey")]
    [InlineData("FactionRelationGroupKey")]
    public void AKeyFromAGameTable_FillsTheKeyColumn(string typeName) => AssertNamedByItsKey(typeName);

    /// <summary>A shop's stock row names its shop first; what the user looks for is the item.</summary>
    [Fact]
    public void AnItemKey_NamesTheRowBeforeATableKey()
    {
        var beside = new ElementRowViewModel(
            Block("x", Scalar("_storeKey", "StoreKey", 5), Scalar(SaveSchemaNames.ItemKey, "ItemKey", 77)), null);
        var below = new ElementRowViewModel(
            Block("x", Scalar("_storeKey", "StoreKey", 5), Nested("_item", Item(77))), null);

        Assert.Equal(("77", 77u), (beside.KeyText, beside.IconItemKey));
        Assert.Equal(("77", 77u), (below.KeyText, below.IconItemKey));
    }

    /// <summary>0 refers to nothing, so a later key that does name something is shown.</summary>
    [Fact]
    public void ATableKeyOfZero_GivesWayToTheNextOne()
    {
        var row = new ElementRowViewModel(Block("x",
            Scalar("_specialNameKey", "StringInfoKey", 0), Scalar("_slotKey", "ReserveSlotKey", 9)), null);

        Assert.Equal("9", row.KeyText);
    }

    /// <summary>A shop holds a list of items, so the key that names it does not take its fill button away.</summary>
    [Fact]
    public void AListOfItemsNamedByATableKey_StillFillsItsItems()
    {
        var row = new ElementRowViewModel(Block("StoreDataSaveData",
            Scalar("_storeKey", "StoreKey", 5), Nested("_soldItemDataList", null, Item(77))), null);

        Assert.Equal("5", row.KeyText);
        Assert.True(row.IsContainerFillCandidate);
    }

    [Fact]
    public void ARowWithoutAKey_StaysBlank()
    {
        var row = new ElementRowViewModel(Block("x", Scalar("_level", "u32", 3)), null);

        Assert.Equal(string.Empty, row.KeyText);
        Assert.Equal(string.Empty, row.ResolvedName);
        Assert.Equal(0u, row.IconItemKey);
    }

    /// <summary>An equipment slot wraps its item one level down; the row shows that item.</summary>
    [Fact]
    public void AKeyInsideALocatorChild_NamesTheRow()
    {
        var row = new ElementRowViewModel(
            Block("EquipSlotElementSaveData", Scalar("_slot", "u32", 3), Nested("_item", Item(77))), null);

        Assert.Equal("77", row.KeyText);
        Assert.Equal(77u, row.IconItemKey);
    }

    /// <summary>Icons are filed by item key; another key of the same value would show a stranger's icon.</summary>
    [Fact]
    public void OnlyAnItemKey_HasAnIcon()
    {
        Assert.Equal(77u, new ElementRowViewModel(Item(77), null).IconItemKey);
        Assert.Equal(0u, new ElementRowViewModel(
            Block("x", Scalar("_characterKey", "CharacterKey", 77)), null).IconItemKey);
    }

    [Fact]
    public void AnItemWithAStackCount_FillsItself()
    {
        var row = new ElementRowViewModel(Item(77), null);

        Assert.True(row.IsSingleFillCandidate);
        Assert.False(row.IsContainerFillCandidate);
    }

    [Fact]
    public void ABagOfItems_FillsItsItems()
    {
        var row = new ElementRowViewModel(Block("InventoryElementSaveData",
            Scalar("_inventoryKey", "InventoryKey", 2, "u16"), Nested(SaveSchemaNames.ItemList, null, Item(77))), null);

        Assert.False(row.IsSingleFillCandidate);
        Assert.True(row.IsContainerFillCandidate);
    }

    /// <summary>A mercenary owns items but is no container, so nothing offers to fill them in bulk.</summary>
    [Fact]
    public void ACharacterWithItems_OffersNoFill()
    {
        var row = new ElementRowViewModel(Block("MercenarySaveData",
            Scalar("_characterKey", "CharacterKey", 5), Nested(SaveSchemaNames.ItemList, null, Item(77))), null);

        Assert.False(row.IsBulkFillCandidate);
    }
}
