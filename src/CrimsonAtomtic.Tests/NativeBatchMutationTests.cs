using System.Buffers.Binary;
using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// The removal and presence batches at the loader: every op reaches the field
/// it addresses, and one refused op leaves nothing of the batch behind.
/// </summary>
public sealed class NativeBatchMutationTests
{
    private static readonly PathStep[] NoPath = [];

    /// <summary>A 64-bit item field most items are saved without.</summary>
    private const string OptionalU64 = "_averagePrice";

    [Fact]
    public void RemoveBatch_OnOneList_EqualsTheSameSingleRemovals()
    {
        if (TestSaves.Newest() is not { } source) return;
        using var save = new ScratchSave(source);
        using var batch = new NativeSaveLoader();
        var bag = Bags(batch, save, batch.Load(save.Path)).First(b => b.Items.Count >= 9);
        var items = Dumps(bag.Items);

        batch.ListRemoveElementsBatch(
        [
            new(bag.Block, bag.ContainerPath, bag.ItemListField, 7),
            new(bag.Block, bag.ContainerPath, bag.ItemListField, 3),
        ]);
        Assert.True(batch.HasStructuralEdit);

        using var single = new NativeSaveLoader();
        single.Load(save.Path);
        single.ListRemoveElement(bag.Block, bag.ContainerPath, bag.ItemListField, 7);
        single.ListRemoveElement(bag.Block, bag.ContainerPath, bag.ItemListField, 3);
        WrittenSaveBytes.AssertSame(WrittenSaveBytes.Of(single, save), WrittenSaveBytes.Of(batch, save));

        using var fresh = LiveEdit.WriteAndReload(batch, save).Loader;
        Assert.Equal(items.Where((_, i) => i is not (3 or 7)),
            List(fresh, save, bag.Block, bag.ContainerPath, bag.ItemListField));
    }

    [Fact]
    public void RemoveBatch_OverPathsOfDifferentLengths_ReachesEachList()
    {
        if (TestSaves.Newest() is not { } source) return;
        using var save = new ScratchSave(source);
        using var batch = new NativeSaveLoader();
        var summary = batch.Load(save.Path);
        var bags = Bags(batch, save, summary);

        // Two steps down (a list inside an item), none, then one step in another bag.
        // The path of an op that borrowed its neighbour's steps leads elsewhere.
        var (socketBag, item, socketField) = bags
            .SelectMany(b => b.Items.Select((it, i) => (Bag: b, Index: i, Field: LiveEdit.FieldOrNull(it, SaveSchemaNames.SocketSaveDataList))))
            .Where(x => x.Field is { Present: true, Elements.Count: > 0 })
            .Select(x => (x.Bag, x.Index, x.Field!.FieldIndex))
            .First();
        var otherBag = bags.First(b => b.ContainerPath[0] != socketBag.ContainerPath[0] && b.Items.Count >= 2);
        var (topBlock, topField) = TopLevelList(batch, save, summary);
        ListRemoveBatchOp[] ops =
        [
            new(socketBag.Block, [.. socketBag.ContainerPath, new PathStep((uint)socketBag.ItemListField, (uint)item)], socketField, 0),
            new(topBlock, NoPath, topField, 1),
            new(otherBag.Block, otherBag.ContainerPath, otherBag.ItemListField, 1),
        ];
        var before = ops.Select(op => List(batch, save, op.BlockIndex, op.Path, op.FieldIndex)).ToList();

        batch.ListRemoveElementsBatch(ops);

        using var single = new NativeSaveLoader();
        single.Load(save.Path);
        foreach (var op in ops)
        {
            single.ListRemoveElement(op.BlockIndex, op.Path, op.FieldIndex, op.ElementIndex);
        }
        WrittenSaveBytes.AssertSame(WrittenSaveBytes.Of(single, save), WrittenSaveBytes.Of(batch, save));

        using var fresh = LiveEdit.WriteAndReload(batch, save).Loader;
        Assert.All(ops.Zip(before), x => Assert.Equal(
            x.Second.Where((_, i) => i != x.First.ElementIndex),
            List(fresh, save, x.First.BlockIndex, x.First.Path, x.First.FieldIndex)));
    }

    [Fact]
    public void RemoveBatch_WithAnIndexPastTheEnd_RemovesNothing()
    {
        if (TestSaves.Newest() is not { } source) return;
        using var save = new ScratchSave(source);
        using var loader = new NativeSaveLoader();
        var bag = Bags(loader, save, loader.Load(save.Path))[0];
        var unedited = WrittenSaveBytes.Of(loader, save);

        var ex = Assert.Throws<CrimsonSaveException>(() => loader.ListRemoveElementsBatch(
        [
            new(bag.Block, bag.ContainerPath, bag.ItemListField, 0),
            new(bag.Block, bag.ContainerPath, bag.ItemListField, bag.Items.Count),
        ]));

        Assert.Equal(CrimsonErrorCode.OutOfRange, ex.ErrorCode);
        Assert.Equal(1, ex.FailedOpIndex);
        Assert.False(loader.HasStructuralEdit);
        WrittenSaveBytes.AssertSame(unedited, WrittenSaveBytes.Of(loader, save));
    }

    [Fact]
    public void PresentBatch_MixingSetAndClear_LeavesEachFieldAsAsked()
    {
        if (TestSaves.Newest() is not { } source) return;
        using var save = new ScratchSave(source);
        using var loader = new NativeSaveLoader();
        var (bag, field, at) = WithoutOptionalU64(loader, save, count: 2);
        var cleared = Enumerable.Range(0, bag.Items.Count).First(i => !at.Contains(i));
        var clearedField = bag.Items[cleared].Fields.Last(f => f.Present && ScalarFieldEditing.IsScalarKind(f.Kind));

        loader.SetScalarFieldsPresentBatch(
        [
            new(bag.Block, ItemPath(bag, at[0]), field.FieldIndex, true, U64(0x0102030405060708)),
            new(bag.Block, ItemPath(bag, cleared), clearedField.FieldIndex, false, []),
            new(bag.Block, ItemPath(bag, at[1]), field.FieldIndex, true, U64(0x1112131415161718)),
        ]);
        Assert.True(loader.HasStructuralEdit);

        using var fresh = LiveEdit.WriteAndReload(loader, save).Loader;
        var container = LiveEdit.Walk(fresh, save.Path, bag.Block, bag.ContainerPath);
        var items = container.Fields[bag.ItemListField].Elements!;
        Assert.Equal(0x0102030405060708, LiveEdit.Scalar(items[at[0]], field.Name));
        Assert.Equal(0x1112131415161718, LiveEdit.Scalar(items[at[1]], field.Name));
        Assert.False(LiveEdit.Field(items[cleared], clearedField.Name).Present);

        var asked = new Dictionary<int, string>
        {
            [at[0]] = field.Name, [at[1]] = field.Name, [cleared] = clearedField.Name,
        };
        Assert.Equal(bag.Items.Count, items.Count);
        for (var i = 0; i < items.Count; i++)
        {
            Assert.Equal(asked.TryGetValue(i, out var name) ? [name] : [],
                LiveEdit.ChangedFields(bag.Items[i], items[i]));
        }
    }

    [Fact]
    public void PresentBatch_WithAListAmongItsFields_ChangesNothing()
    {
        if (TestSaves.Newest() is not { } source) return;
        using var save = new ScratchSave(source);
        using var loader = new NativeSaveLoader();
        var (bag, field, at) = WithoutOptionalU64(loader, save, count: 1);
        var unedited = WrittenSaveBytes.Of(loader, save);

        var ex = Assert.Throws<CrimsonSaveException>(() => loader.SetScalarFieldsPresentBatch(
        [
            new(bag.Block, ItemPath(bag, at[0]), field.FieldIndex, true, U64(1)),
            new(bag.Block, bag.ContainerPath, bag.ItemListField, true, U64(1)),
        ]));

        Assert.Equal(CrimsonErrorCode.NotScalarFieldKind, ex.ErrorCode);
        Assert.Equal(1, ex.FailedOpIndex);
        Assert.False(loader.HasStructuralEdit);
        WrittenSaveBytes.AssertSame(unedited, WrittenSaveBytes.Of(loader, save));
    }

    [Fact]
    public void EmptyBatches_NeedNoSave()
    {
        using var loader = new NativeSaveLoader();
        loader.ListRemoveElementsBatch([]);
        loader.SetScalarFieldsPresentBatch([]);
    }

    [Fact]
    public void Batches_WithNoSaveLoaded_Throw()
    {
        using var loader = new NativeSaveLoader();
        Assert.Throws<InvalidOperationException>(() => loader.ListRemoveElementsBatch([new(0, NoPath, 0, 0)]));
        Assert.Throws<InvalidOperationException>(() =>
            loader.SetScalarFieldsPresentBatch([new(0, NoPath, 0, false, [])]));
    }

    [Fact]
    public void Batches_WithANegativeIndex_AreRefusedBeforeTheNativeCall()
    {
        if (TestSaves.Newest() is not { } source) return;
        using var loader = new NativeSaveLoader();
        loader.Load(source);

        // Cast to the native unsigned type, a negative index would address another entry.
        Assert.All<ListRemoveBatchOp>(
            [new(-1, NoPath, 0, 0), new(0, NoPath, -1, 0), new(0, NoPath, 0, -1)],
            op => Assert.Throws<ArgumentOutOfRangeException>(() => loader.ListRemoveElementsBatch([op])));
        Assert.All<ScalarPresentBatchOp>(
            [new(-1, NoPath, 0, false, []), new(0, NoPath, -1, false, [])],
            op => Assert.Throws<ArgumentOutOfRangeException>(() => loader.SetScalarFieldsPresentBatch([op])));
    }

    private sealed record Bag(int Block, PathStep[] ContainerPath, int ItemListField, IReadOnlyList<BlockDetails> Items);

    private static List<Bag> Bags(NativeSaveLoader loader, ScratchSave save, SaveSummary summary)
    {
        var bags = LiveEdit.InventoryContainers(loader, save.Path, summary.Blocks)
            .Select(c => new Bag(c.Block, c.ContainerPath, c.ItemListField, c.Items))
            .ToList();
        Assert.NotEmpty(bags);
        return bags;
    }

    private static PathStep[] ItemPath(Bag bag, int item) =>
        [.. bag.ContainerPath, new PathStep((uint)bag.ItemListField, (uint)item)];

    /// <summary>
    /// <paramref name="count"/> items of one bag that lack <see cref="OptionalU64"/>,
    /// in a bag that holds at least one item more.
    /// </summary>
    private static (Bag Bag, DecodedFieldRow Field, int[] Items) WithoutOptionalU64(NativeSaveLoader loader, ScratchSave save, int count)
    {
        foreach (var bag in Bags(loader, save, loader.Load(save.Path)).Where(b => b.Items.Count > count))
        {
            var field = LiveEdit.Field(bag.Items[0], OptionalU64);
            var absent = Enumerable.Range(0, bag.Items.Count)
                .Where(i => !bag.Items[i].Fields[field.FieldIndex].Present)
                .Take(count)
                .ToArray();
            if (absent.Length == count)
            {
                return (bag, field, absent);
            }
        }
        throw new Xunit.Sdk.XunitException($"no items without {OptionalU64} in {save.Label}");
    }

    /// <summary>A list of two elements or more that hangs directly off a block, outside the inventory.</summary>
    private static (int Block, int Field) TopLevelList(NativeSaveLoader loader, ScratchSave save, SaveSummary summary)
    {
        foreach (var block in summary.Blocks.Where(b => b.ClassName != SaveSchemaNames.InventorySaveData))
        {
            var list = loader.LoadBlockDetails(save.Path, block.Index).Fields
                .FirstOrDefault(f => f is { Kind: "object_list", Elements.Count: >= 2 });
            if (list is not null)
            {
                return (block.Index, list.FieldIndex);
            }
        }
        throw new Xunit.Sdk.XunitException($"no top-level list in {save.Label}");
    }

    private static List<string> Dumps(IEnumerable<BlockDetails> blocks) => blocks.Select(LiveEdit.Dump).ToList();

    private static List<string> List(NativeSaveLoader loader, ScratchSave save, int block, PathStep[] path, int field) =>
        Dumps(LiveEdit.Walk(loader, save.Path, block, path).Fields[field].Elements ?? []);


    private static byte[] U64(ulong value)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
        return bytes;
    }
}
