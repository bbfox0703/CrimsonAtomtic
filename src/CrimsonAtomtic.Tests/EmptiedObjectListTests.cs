using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Filling an object list again after an edit took its last element. The
/// header of an empty list is all zeros, so nothing in it says where the count
/// goes; the refill has to put it where the game does. A count in the wrong
/// place still reads back through our decoder, so these compare whole files.
/// </summary>
public sealed class EmptiedObjectListTests
{
    private sealed record ListAt(int Block, PathStep[] Path, int Field, int ElementClass);

    private sealed class Opened(ScratchSave save, NativeSaveLoader loader, ListAt list) : IDisposable
    {
        public ScratchSave Save { get; } = save;

        public NativeSaveLoader Loader { get; } = loader;

        public ListAt List { get; } = list;

        public void Remove(int element) =>
            Loader.ListRemoveElement(List.Block, List.Path, List.Field, element);

        public void Transplant(NativeSaveLoader source, int element) =>
            Loader.TransplantListElement(source, List.Block, List.Path, List.Field, element,
                List.Block, List.Path, List.Field, element);

        public IReadOnlyList<BlockDetails> Elements() =>
            LiveEdit.Walk(Loader, Save.Path, List.Block, List.Path).Fields[List.Field].Elements!;

        public byte[] Written() => WrittenSaveBytes.Of(Loader, Save);

        public void Dispose()
        {
            Loader.Dispose();
            Save.Dispose();
        }
    }

    /// <summary>The newest save with a list <paramref name="size"/> accepts; null when there is no save.</summary>
    private static Opened? Open(Func<int, bool> size)
    {
        if (TestSaves.Newest() is not { } path)
        {
            return null;
        }
        var save = new ScratchSave(path);
        var loader = new NativeSaveLoader();
        // Smallest first: every check decodes the block again, and the big ones take seconds.
        foreach (var block in loader.Load(save.Path).Blocks.OrderBy(b => b.DataSize))
        {
            if (Find(loader.LoadBlockDetails(save.Path, block.Index), block.Index, [], size) is { } list)
            {
                return new Opened(save, loader, list);
            }
        }
        loader.Dispose();
        save.Dispose();
        throw new Xunit.Sdk.XunitException($"{TestSaves.Describe(path)} has no object list of the wanted size");
    }

    private static ListAt? Find(BlockDetails block, int index, PathStep[] path, Func<int, bool> size)
    {
        foreach (var field in block.Fields)
        {
            if (field.Kind != "object_list" || field.Elements is not { Count: > 0 } elements)
            {
                continue;
            }
            if (size(elements.Count) && elements.All(FullyDecoded))
            {
                return new ListAt(index, path, field.FieldIndex, elements[0].ClassIndex);
            }
            for (var i = 0; i < elements.Count; i++)
            {
                if (Find(elements[i], index, [.. path, new PathStep((uint)field.FieldIndex, (uint)i)], size) is { } inner)
                {
                    return inner;
                }
            }
        }
        return null;
    }

    private static bool FullyDecoded(BlockDetails block) =>
        block.UndecodedRanges.Count == 0
        && block.Fields.All(f => (f.Child is null || FullyDecoded(f.Child)) && (f.Elements ?? []).All(FullyDecoded));

    private static NativeSaveLoader Unedited(Opened opened)
    {
        var source = new NativeSaveLoader();
        source.Load(opened.Save.Source);
        return source;
    }

    [Fact]
    public void OnlyElement_RemovedAndTransplantedBack_RestoresEveryByte()
    {
        using var opened = Open(n => n == 1);
        if (opened is null) return;
        using var source = Unedited(opened);
        var original = opened.Written();

        opened.Remove(0);
        Assert.Empty(opened.Elements());
        opened.Transplant(source, 0);

        WrittenSaveBytes.AssertSame(original, opened.Written());
    }

    [Fact]
    public void OnlyElement_RemovedAndRebuiltFromItsTemplate_RestoresEveryByte()
    {
        using var opened = Open(n => n == 1);
        if (opened is null) return;
        var (loader, list) = (opened.Loader, opened.List);
        var original = opened.Written();
        var template = loader.ExportElementTemplate(list.Block, list.Path, list.Field, 0);

        opened.Remove(0);
        Assert.Empty(opened.Elements());
        var dropped = loader.ListInsertElementTemplate(list.Block, list.Path, list.Field, 0, template);

        Assert.Equal(0, dropped);
        WrittenSaveBytes.AssertSame(original, opened.Written());
    }

    /// <summary>
    /// An element's own bytes cannot be read back through the loader, so the
    /// raw insert is checked with an empty shell: swapping the only element
    /// for it gives one save whether the list is empty in between or not.
    /// </summary>
    [Fact]
    public void OnlyElement_ReplacedByRawBytes_IsTheSameWhicheverEditComesFirst()
    {
        using var opened = Open(n => n == 1);
        if (opened is null) return;
        var (loader, list) = (opened.Loader, opened.List);
        var shell = loader.MakeEmptyElementBytes(list.ElementClass);
        loader.RunDeferred(() =>
        {
            loader.ListInsertElement(list.Block, list.Path, list.Field, 1, shell);
            opened.Remove(0);
        });
        var neverEmpty = opened.Written();

        loader.Load(opened.Save.Path);
        opened.Remove(0);
        Assert.Empty(opened.Elements());
        loader.ListInsertElement(list.Block, list.Path, list.Field, 0, shell);

        WrittenSaveBytes.AssertSame(neverEmpty, opened.Written());
    }

    [Fact]
    public void TwoElements_RemovedAndTransplantedBack_RestoreEveryByte()
    {
        using var opened = Open(n => n == 2);
        if (opened is null) return;
        using var source = Unedited(opened);
        var original = opened.Written();

        opened.Loader.ListRemoveElementsBatch(
        [
            new(opened.List.Block, opened.List.Path, opened.List.Field, 1),
            new(opened.List.Block, opened.List.Path, opened.List.Field, 0),
        ]);
        Assert.Empty(opened.Elements());
        opened.Transplant(source, 0);
        opened.Transplant(source, 1);

        WrittenSaveBytes.AssertSame(original, opened.Written());
    }

    [Fact]
    public void OnlyElement_RemovedAndTransplantedBackInOneBatch_RestoresEveryByte()
    {
        using var opened = Open(n => n == 1);
        if (opened is null) return;
        using var source = Unedited(opened);
        var original = opened.Written();

        opened.Loader.RunDeferred(() =>
        {
            opened.Remove(0);
            Assert.Empty(opened.Elements());
            opened.Transplant(source, 0);
        });

        Assert.Single(opened.Elements());
        WrittenSaveBytes.AssertSame(original, opened.Written());
    }

    [Fact]
    public void ElementBuiltFromATemplate_IsAStructuralEdit()
    {
        using var opened = Open(n => n == 1);
        if (opened is null) return;
        var (loader, list) = (opened.Loader, opened.List);
        var template = loader.ExportElementTemplate(list.Block, list.Path, list.Field, 0);
        Assert.False(loader.HasStructuralEdit);

        loader.BeginDeferredRedecode();
        loader.ListInsertElementTemplate(list.Block, list.Path, list.Field, 1, template);

        Assert.True(loader.HasStructuralEdit);
    }
}
