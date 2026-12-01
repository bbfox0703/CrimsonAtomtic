using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// A cloned item must not repeat the template's slot or item number, and a
/// template it cannot be made from is refused before anything is written.
/// </summary>
public sealed class ItemCloneTests
{
    private static DecodedFieldRow Scalar(int index, string name, string value, string tag, bool present = true) => new(
        FieldIndex: index, Name: name, TypeName: tag, MetaKind: 0, MetaSize: 8, MetaAux: 0, Present: present,
        Kind: present ? "fixed_prefix" : "absent", Value: present ? $"{value} <{tag}>" : "(absent)",
        Start: 0, End: 0, Note: "", Child: null, Elements: null, ScalarTag: tag);

    private static BlockDetails Item(string slot, string itemNo, bool hasStack = true) => new(
        0, "ItemSaveData", 0, 0, "", "",
        [
            Scalar(0, "_itemKey", "100", "u32"),
            Scalar(1, "_stackCount", "1", "u64", hasStack),
            Scalar(2, "_slotNo", slot, "u16"),
            Scalar(3, "_itemNo", itemNo, "u64"),
        ], []);

    private static BlockDetails Block(params BlockDetails[] items) => new(
        0, "InventorySaveData", 0, 0, "", "",
        [Scalar(0, "_itemNo", "900", "u64") with { Elements = items }], []);

    [Fact]
    public void Plan_TakesTheNextSlotOfTheListAndItemNoOfTheBlock()
    {
        BlockDetails[] items = [Item("4", "10"), Item("7", "20")];
        var clone = new ItemClone(Block(items), 0, [], 0, items, source: 0, itemKey: 5, count: 1);
        Assert.Equal(8UL, clone.SlotNo);
        Assert.Equal(901UL, clone.ItemNo);
    }

    [Fact]
    public void Plan_TemplateWithoutAStackField_IsRefused()
    {
        BlockDetails[] items = [Item("4", "10", hasStack: false)];
        var ex = Assert.Throws<InvalidOperationException>(
            () => new ItemClone(Block(items), 0, [], 0, items, 0, 5, 1));
        Assert.Contains("_stackCount", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Plan_NoSlotNumberLeft_IsRefused()
    {
        BlockDetails[] items = [Item("65535", "10")];
        Assert.Throws<InvalidOperationException>(() => new ItemClone(Block(items), 0, [], 0, items, 0, 5, 1));
    }

    [Fact]
    public void Write_LiveSave_AddsAUniqueItemThatSurvivesReload()
    {
        var path = TestSaves.Newest();
        if (path is null) return;
        using var loader = new NativeSaveLoader();
        var summary = loader.Load(path);
        var block = summary.Blocks.First(b => b.ClassName == "InventorySaveData");
        var details = loader.LoadBlockDetails(path, block.Index);
        var lists = SaveFieldValues.Field(details, "_inventorylist")!;
        var bag = -1;
        DecodedFieldRow itemList = null!;
        for (var i = 0; i < lists.Elements!.Count && bag < 0; i++)
        {
            if (SaveFieldValues.Field(lists.Elements[i], "_itemList") is { Elements.Count: > 1 } list)
            {
                bag = i;
                itemList = list;
            }
        }
        if (bag < 0) return;

        const uint key = 2200;
        var clone = new ItemClone(details, block.Index,
            [new PathStep((uint)lists.FieldIndex, (uint)bag)], itemList.FieldIndex, itemList.Elements!, 0, key, 1);
        clone.Write(loader);
        Assert.Equal(string.Empty, clone.MarkNew(loader));

        var outPath = Path.Combine(Path.GetTempPath(), $"cd_item_clone_{Guid.NewGuid():N}.save");
        try
        {
            loader.WriteToFile(outPath);
            using var reloaded = new NativeSaveLoader();
            Assert.True(reloaded.Load(outPath).HmacOk);
            var items = SaveFieldValues.Field(
                SaveFieldValues.Field(reloaded.LoadBlockDetails(outPath, block.Index), "_inventorylist")!.Elements![bag],
                "_itemList")!.Elements!;
            Assert.Equal(itemList.Elements!.Count + 1, items.Count);
            ulong? Value(BlockDetails e, string name) =>
                SaveFieldValues.Field(e, name) is { } f ? SaveFieldValues.TryU64(f) : null;
            Assert.Equal(key, Value(items[0], "_itemKey"));
            Assert.Equal(1UL, Value(items[0], "_stackCount"));
            Assert.Single(items, e => Value(e, "_itemNo") == clone.ItemNo);
            Assert.Single(items, e => Value(e, "_slotNo") == clone.SlotNo);
            Assert.True(SaveFieldValues.TryFlag(SaveFieldValues.Field(items[0], "_isNewMark")!));
        }
        finally
        {
            if (File.Exists(outPath)) File.Delete(outPath);
        }
    }
}
