using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Moving a mercenary between two saves. The element's bytes are copied as
/// they are, so both saves have to define its classes alike: across a patch
/// that changed <c>MercenarySaveData</c> the values would shift, and the call
/// refuses before it writes anything.
/// </summary>
public sealed class TransplantListElementTests
{
    private const string NewShape = "crimsonatomtic/2.07.03/1-main";
    private const string NewShapeOther = "crimsonatomtic/2.07.03/2-second";
    private const string OldShape = "crimsonatomtic/1.12/1-main";

    private sealed class Side : IDisposable
    {
        public Side(string path)
        {
            Save = new ScratchSave(path);
            var blocks = Loader.Load(Save.Path).Blocks;
            Block = blocks.Single(b => b.ClassName == "MercenaryClanSaveData").Index;
            Field = LiveEdit.Field(Loader.LoadBlockDetails(Save.Path, Block), "_mercenaryDataList").FieldIndex;
        }

        public ScratchSave Save { get; }

        public NativeSaveLoader Loader { get; } = new();

        public int Block { get; }

        public int Field { get; }

        public IReadOnlyList<BlockDetails> Mercenaries() =>
            Loader.LoadBlockDetails(Save.Path, Block).Fields[Field].Elements!;

        public void Dispose()
        {
            Loader.Dispose();
            Save.Dispose();
        }
    }

    private static (Side Target, Side Source)? Open(string target, string source) =>
        TestSaves.Fixture(target) is { } t && TestSaves.Fixture(source) is { } s ? (new Side(t), new Side(s)) : null;

    private static void Transplant(Side target, Side source, int insertAt) =>
        target.Loader.TransplantListElement(source.Loader, target.Block, [], target.Field, insertAt,
            source.Block, [], source.Field, 0);

    private static List<string> Definition(BlockDetails block) =>
        block.Fields.Select(f => $"{f.Name}:{f.TypeName}:{f.MetaKind}:{f.MetaSize}").ToList();

    [Fact]
    public void ElementOfAnotherPatch_IsRefusedAndNothingChanges()
    {
        if (Open(NewShape, OldShape) is not var (target, source)) return;
        using var _ = target;
        using var __ = source;
        Assert.NotEqual(Definition(target.Mercenaries()[0]), Definition(source.Mercenaries()[0]));
        var version = target.Loader.GetMutationVersion();
        var before = WrittenSaveBytes.Of(target.Loader, target.Save);

        var ex = Assert.Throws<CrimsonSaveException>(() => Transplant(target, source, 0));

        Assert.Equal(CrimsonErrorCode.MutationInvalid, ex.ErrorCode);
        Assert.Equal(version, target.Loader.GetMutationVersion());
        Assert.False(target.Loader.HasStructuralEdit);
        WrittenSaveBytes.AssertSame(before, WrittenSaveBytes.Of(target.Loader, target.Save));
    }

    /// <summary>The refusal comes from the call, not from the commit, which would undo the batch's other edits.</summary>
    [Fact]
    public void ElementOfAnotherPatch_InsideABatch_CostsTheBatchNothing()
    {
        if (Open(NewShape, OldShape) is not var (target, source)) return;
        using var _ = target;
        using var __ = source;
        var path = new[] { new PathStep((uint)target.Field, 0) };
        var number = LiveEdit.Field(target.Mercenaries()[0], "_mercenaryNo");
        var edited = LiveEdit.Scalar(number) + 1_000_000;
        var count = target.Mercenaries().Count;

        target.Loader.BeginDeferredRedecode();
        target.Loader.SetScalarField(target.Block, path, number.FieldIndex, LiveEdit.EncodeLike(number, edited));
        var ex = Assert.Throws<CrimsonSaveException>(() => Transplant(target, source, 0));
        Assert.Equal(CrimsonErrorCode.MutationInvalid, ex.ErrorCode);
        Assert.True(target.Loader.IsDeferredRedecodeOpen());
        target.Loader.EndDeferredRedecode();

        var (fresh, _) = LiveEdit.WriteAndReload(target.Loader, target.Save);
        using var ___ = fresh;
        var after = fresh.LoadBlockDetails(target.Save.Path, target.Block).Fields[target.Field].Elements!;
        Assert.Equal(count, after.Count);
        Assert.Equal(edited, LiveEdit.Scalar(after[0], "_mercenaryNo"));
    }

    [Fact]
    public void ElementOfTheSamePatch_ArrivesWhole()
    {
        if (Open(NewShape, NewShapeOther) is not var (target, source)) return;
        using var _ = target;
        using var __ = source;
        var before = target.Mercenaries().Select(LiveEdit.Dump).ToList();
        var moved = LiveEdit.Dump(source.Mercenaries()[0]);

        Transplant(target, source, 1);

        Assert.True(target.Loader.HasStructuralEdit);
        Assert.False(source.Loader.HasStructuralEdit);
        var (fresh, _) = LiveEdit.WriteAndReload(target.Loader, target.Save);
        using var ___ = fresh;
        var after = fresh.LoadBlockDetails(target.Save.Path, target.Block).Fields[target.Field].Elements!;
        before.Insert(1, moved);
        Assert.Equal(before, after.Select(LiveEdit.Dump));
    }

    [Fact]
    public void SourceOfAnotherLoaderType_IsRefused()
    {
        using var target = new NativeSaveLoader();
        using var native = new NativeSaveLoader();
        Assert.Throws<ArgumentException>("source", () => target.TransplantListElement(
            new FaultInjectingLoader(native), 0, [], 0, 0, 0, [], 0, 0));
    }

    [Fact]
    public void SourceWithoutASave_IsRefused()
    {
        if (TestSaves.Newest() is not { } path) return;
        using var target = new NativeSaveLoader();
        target.Load(path);
        using var source = new NativeSaveLoader();
        Assert.Throws<InvalidOperationException>(() => target.TransplantListElement(source, 0, [], 0, 0, 0, [], 0, 0));
        Assert.Equal(0UL, target.GetMutationVersion());
    }
}
