using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// <see cref="ISaveLoader.HasStructuralEdit"/> across a deferred batch whose
/// multi-op call fails part-way. The save dialog warns about length-changing
/// edits by this flag, so it has to say what the committed tree holds: set
/// when an op that ran before the failure is kept, back to its earlier value
/// when the batch is rolled back.
/// </summary>
public sealed class StructuralFlagInBatchTests
{
    private sealed class Opened : IDisposable
    {
        public Opened(string path)
        {
            Save = new ScratchSave(path);
            Blocks = Loader.Load(Save.Path).Blocks;
            foreach (var block in Blocks)
            {
                if (Details(block.Index).Fields.FirstOrDefault(f => !f.Present && f.ScalarTag is not null) is { } absent)
                {
                    Block = block.Index;
                    Absent = absent;
                    return;
                }
            }
            throw new Xunit.Sdk.XunitException($"{Save.Label} has no absent scalar field in a top-level block");
        }

        public ScratchSave Save { get; }

        public NativeSaveLoader Loader { get; } = new();

        public IReadOnlyList<BlockSummary> Blocks { get; }

        public int Block { get; }

        /// <summary>A scalar field <see cref="Block"/> does not hold.</summary>
        public DecodedFieldRow Absent { get; }

        public BlockDetails Details(int block) => Loader.LoadBlockDetails(Save.Path, block);

        /// <summary>Make the absent field present, then fail on a value one byte too long for it.</summary>
        public void PresentThenFail()
        {
            var ex = Assert.Throws<CrimsonSaveException>(() => Loader.SetScalarFieldsPresentBatch(
            [
                new(Block, [], Absent.FieldIndex, true, new byte[Absent.MetaSize]),
                new(Block, [], Absent.FieldIndex, true, new byte[Absent.MetaSize + 1]),
            ]));
            Assert.Equal(CrimsonErrorCode.LengthMismatch, ex.ErrorCode);
            Assert.Equal(1, ex.FailedOpIndex);
            throw ex;
        }

        public bool PresentInTheWrittenSave()
        {
            var (fresh, _) = LiveEdit.WriteAndReload(Loader, Save);
            using var __ = fresh;
            return fresh.LoadBlockDetails(Save.Path, Block).Fields[Absent.FieldIndex].Present;
        }

        public void Dispose()
        {
            Loader.Dispose();
            Save.Dispose();
        }
    }

    private static Opened? Open() => TestSaves.Newest() is { } path ? new Opened(path) : null;

    private static void Swallow(Action write)
    {
        try
        {
            write();
        }
        catch (CrimsonSaveException)
        {
            // A body that catches and returns commits what ran before the failure.
        }
    }

    [Fact]
    public void SwallowedFailure_CommitsTheOpsBeforeIt()
    {
        using var opened = Open();
        if (opened is null) return;
        opened.Loader.RunDeferred(() => Swallow(opened.PresentThenFail));
        Assert.True(opened.PresentInTheWrittenSave());
    }

    [Fact]
    public void SwallowedPresenceFailure_IsAStructuralEdit()
    {
        using var opened = Open();
        if (opened is null) return;
        opened.Loader.RunDeferred(() => Swallow(opened.PresentThenFail));
        Assert.True(opened.Details(opened.Block).Fields[opened.Absent.FieldIndex].Present);
        Assert.True(opened.Loader.HasStructuralEdit, "a field became present, but HasStructuralEdit is false");
    }

    [Fact]
    public void SwallowedRemoveFailure_IsAStructuralEdit()
    {
        using var opened = Open();
        if (opened is null) return;
        var (block, list) = opened.Blocks
            .SelectMany(b => opened.Details(b.Index).Fields.Select(f => (b.Index, Field: f)))
            .First(x => x.Field.Kind == "object_list" && x.Field.Elements is { Count: > 1 });
        var count = list.Elements!.Count;

        opened.Loader.RunDeferred(() => Swallow(() => opened.Loader.ListRemoveElementsBatch(
        [
            new(block, [], list.FieldIndex, count - 1),
            new(block, [], list.FieldIndex, count - 1),
        ])));

        Assert.Equal(count - 1, opened.Details(block).Fields[list.FieldIndex].Elements!.Count);
        Assert.True(opened.Loader.HasStructuralEdit, "an element was removed, but HasStructuralEdit is false");
    }

    /// <summary>Outside a batch the failed call is undone whole, so there is nothing to warn about.</summary>
    [Fact]
    public void FailureOutsideABatch_IsNoStructuralEdit()
    {
        using var opened = Open();
        if (opened is null) return;
        Swallow(opened.PresentThenFail);
        Assert.False(opened.Details(opened.Block).Fields[opened.Absent.FieldIndex].Present);
        Assert.False(opened.Loader.HasStructuralEdit);
    }

    [Fact]
    public void RolledBackBatch_LeavesNoStructuralEdit()
    {
        using var opened = Open();
        if (opened is null) return;
        var before = WrittenSaveBytes.Of(opened.Loader, opened.Save);

        Assert.Throws<CrimsonSaveException>(() => opened.Loader.RunDeferred(() =>
        {
            opened.Loader.SetScalarFieldPresent(opened.Block, [], opened.Absent.FieldIndex, true,
                new byte[opened.Absent.MetaSize]);
            Assert.True(opened.Loader.HasStructuralEdit);
            opened.PresentThenFail();
        }));

        Assert.False(opened.Loader.HasStructuralEdit);
        WrittenSaveBytes.AssertSame(before, WrittenSaveBytes.Of(opened.Loader, opened.Save));
    }

    [Fact]
    public void RolledBackBatch_KeepsAnEarlierStructuralEdit()
    {
        using var opened = Open();
        if (opened is null) return;
        opened.Loader.SetScalarFieldPresent(opened.Block, [], opened.Absent.FieldIndex, true,
            new byte[opened.Absent.MetaSize]);

        Assert.Throws<CrimsonSaveException>(() => opened.Loader.RunDeferred(opened.PresentThenFail));

        Assert.True(opened.Loader.HasStructuralEdit);
        Assert.True(opened.PresentInTheWrittenSave());
    }

    /// <summary>
    /// A rolled-back batch is nothing to save, but a read made inside it must
    /// not match a later one, so the two counters part here.
    /// </summary>
    [Fact]
    public void RolledBackBatch_MovesTheMutationVersionOnly()
    {
        using var opened = Open();
        if (opened is null) return;
        var edits = opened.Loader.GetEditVersion();
        var mutations = opened.Loader.GetMutationVersion();

        Assert.Throws<CrimsonSaveException>(() => opened.Loader.RunDeferred(opened.PresentThenFail));

        Assert.Equal(edits, opened.Loader.GetEditVersion());
        Assert.True(opened.Loader.GetMutationVersion() > mutations);
    }
}
