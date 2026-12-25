using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Replacing a <c>u32</c> dynamic array as a whole: the new sequence is what
/// the save holds, whether it is longer, shorter or empty, and a field of any
/// other shape is refused.
/// </summary>
public sealed class DynamicArrayFieldTests
{
    private sealed class Opened : IDisposable
    {
        /// <summary>Open the first top-level field that <paramref name="wanted"/> accepts.</summary>
        public Opened(string path, Func<DecodedFieldRow, bool> wanted)
        {
            Save = new ScratchSave(path);
            foreach (var block in Loader.Load(Save.Path).Blocks)
            {
                if (Loader.LoadBlockDetails(Save.Path, block.Index).Fields.FirstOrDefault(wanted) is { } field)
                {
                    Block = block.Index;
                    Field = field.FieldIndex;
                    return;
                }
            }
            throw new Xunit.Sdk.XunitException($"{Save.Label} has no such top-level field");
        }

        public ScratchSave Save { get; }

        public NativeSaveLoader Loader { get; } = new();

        public int Block { get; }

        public int Field { get; }

        public uint[] Get(NativeSaveLoader loader) => loader.DynamicArrayGetU32Elements(Block, [], Field);

        public void Set(uint[] elements) => Loader.DynamicArraySetU32Elements(Block, [], Field, elements);

        public uint[] AfterReload()
        {
            var (fresh, _) = LiveEdit.WriteAndReload(Loader, Save);
            using var __ = fresh;
            return Get(fresh);
        }

        public void Dispose()
        {
            Loader.Dispose();
            Save.Dispose();
        }
    }

    private const int DynamicArrayKind = 3;

    private static Opened? Open(Func<DecodedFieldRow, bool> wanted) =>
        TestSaves.Newest() is { } path ? new Opened(path, wanted) : null;

    private static Opened? OpenU32Array() =>
        Open(f => f is { Present: true, MetaKind: DynamicArrayKind, MetaSize: 4 });

    [Fact]
    public void NewSequence_ReplacesTheOldOneInItsOwnOrder()
    {
        using var array = OpenU32Array();
        if (array is null) return;
        uint[] wanted = [3, 1, 0xA1B2C3D4, 2];
        Assert.NotEqual(wanted, array.Get(array.Loader));
        Assert.False(array.Loader.HasStructuralEdit);

        array.Set(wanted);

        Assert.True(array.Loader.HasStructuralEdit);
        Assert.Equal(wanted, array.AfterReload());
    }

    [Fact]
    public void EmptySequence_ReadsBackAsEmpty()
    {
        using var array = OpenU32Array();
        if (array is null) return;
        Assert.NotEmpty(array.Get(array.Loader));
        array.Set([]);
        Assert.Empty(array.AfterReload());
    }

    [Fact]
    public void OriginalSequence_SetBackAfterEmptying_RestoresEveryByte()
    {
        using var array = OpenU32Array();
        if (array is null) return;
        var original = WrittenSaveBytes.Of(array.Loader, array.Save);
        var elements = array.Get(array.Loader);

        array.Set([]);
        WrittenSaveBytes.AssertDiffer(original, WrittenSaveBytes.Of(array.Loader, array.Save));
        array.Set(elements);

        WrittenSaveBytes.AssertSame(original, WrittenSaveBytes.Of(array.Loader, array.Save));
    }

    [Fact]
    public void ScalarField_IsRefused()
    {
        using var scalar = Open(f => f is { Present: true, ScalarTag: "u32" });
        AssertRefused(scalar, CrimsonErrorCode.NotScalar);
    }

    [Fact]
    public void ArrayOfAnotherWidth_IsRefused()
    {
        using var array = Open(f => f is { Present: true, MetaKind: DynamicArrayKind } && f.MetaSize != 4);
        AssertRefused(array, CrimsonErrorCode.LengthMismatch);
    }

    private static void AssertRefused(Opened? field, int code)
    {
        if (field is null) return;
        var version = field.Loader.GetMutationVersion();

        Assert.Equal(code, Assert.Throws<CrimsonSaveException>(() => field.Get(field.Loader)).ErrorCode);
        Assert.Equal(code, Assert.Throws<CrimsonSaveException>(() => field.Set([1])).ErrorCode);

        Assert.Equal(version, field.Loader.GetMutationVersion());
        Assert.False(field.Loader.HasStructuralEdit);
    }
}
