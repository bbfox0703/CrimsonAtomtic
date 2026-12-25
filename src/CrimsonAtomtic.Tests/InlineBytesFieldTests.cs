using System.Text;
using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// The length-prefixed byte fields, on the one players edit: a mercenary's
/// name. A name of another length moves everything stored after it, so the
/// tests also look at the data around the field.
/// </summary>
public sealed class InlineBytesFieldTests
{
    private const string NameField = "_mercenaryName";

    /// <summary>One, two, three and four byte UTF-8 sequences: bytes and characters differ in number.</summary>
    private static readonly byte[] LongName = Encoding.UTF8.GetBytes("Kliff é 灰鬃 カイト 𠮷 of the Greymanes, long");

    private sealed class Mercenary : IDisposable
    {
        private readonly int _block;
        private readonly int _list;
        private readonly int _element;

        /// <summary>Open the first mercenary whose name is present, or absent.</summary>
        public Mercenary(string path, bool named)
        {
            Save = new ScratchSave(path);
            var blocks = Loader.Load(Save.Path).Blocks;
            _block = blocks.Single(b => b.ClassName == "MercenaryClanSaveData").Index;
            var list = LiveEdit.Field(Loader.LoadBlockDetails(Save.Path, _block), "_mercenaryDataList");
            _list = list.FieldIndex;
            _element = list.Elements!.ToList().FindIndex(m => LiveEdit.Field(m, NameField).Present == named);
            Assert.True(_element >= 0, $"{Save.Label} has no mercenary with the name {(named ? "present" : "absent")}");
            LastBlock = blocks.Count - 1;
        }

        public ScratchSave Save { get; }

        public NativeSaveLoader Loader { get; } = new();

        public int LastBlock { get; }

        private PathStep[] Path => [new((uint)_list, (uint)_element)];

        public IReadOnlyList<BlockDetails> All(NativeSaveLoader loader) =>
            loader.LoadBlockDetails(Save.Path, _block).Fields[_list].Elements!;

        public BlockDetails Details(NativeSaveLoader loader) => All(loader)[_element];

        public List<string> Others(NativeSaveLoader loader) =>
            All(loader).Where((_, i) => i != _element).Select(LiveEdit.Dump).ToList();

        public int Field(string name) => LiveEdit.Field(Details(Loader), name).FieldIndex;

        public byte[] Get(NativeSaveLoader loader, string field = NameField) =>
            loader.GetInlineBytesField(_block, Path, Field(field));

        public void Set(byte[] bytes, string field = NameField) =>
            Loader.SetInlineBytesField(_block, Path, Field(field), bytes);

        public void Dispose()
        {
            Loader.Dispose();
            Save.Dispose();
        }
    }

    private static Mercenary? Open(bool named) => TestSaves.Newest() is { } path ? new Mercenary(path, named) : null;

    [Fact]
    public void LongerName_SurvivesTheRoundTripAndTouchesNothingElse()
    {
        using var merc = Open(named: true);
        if (merc is null) return;
        var before = merc.Details(merc.Loader);
        var others = merc.Others(merc.Loader);
        var last = LiveEdit.Dump(merc.Loader.LoadBlockDetails(merc.Save.Path, merc.LastBlock));
        Assert.True(LongName.Length > merc.Get(merc.Loader).Length);
        Assert.False(merc.Loader.HasStructuralEdit);

        merc.Set(LongName);

        Assert.True(merc.Loader.HasStructuralEdit);
        var (fresh, _) = LiveEdit.WriteAndReload(merc.Loader, merc.Save);
        using var __ = fresh;
        Assert.Equal(LongName, merc.Get(fresh));
        Assert.Equal([NameField], LiveEdit.ChangedFields(before, merc.Details(fresh)));
        Assert.Equal(others, merc.Others(fresh));
        // Stored after every mercenary, so the longer name moved it.
        Assert.Equal(last, LiveEdit.Dump(fresh.LoadBlockDetails(merc.Save.Path, merc.LastBlock)));
    }

    [Fact]
    public void AbsentName_ReadsAsEmptyAndBecomesPresentWhenSet()
    {
        using var merc = Open(named: false);
        if (merc is null) return;
        Assert.Empty(merc.Get(merc.Loader));

        merc.Set(LongName);

        var (fresh, _) = LiveEdit.WriteAndReload(merc.Loader, merc.Save);
        using var __ = fresh;
        Assert.True(LiveEdit.Field(merc.Details(fresh), NameField).Present);
        Assert.Equal(LongName, merc.Get(fresh));
    }

    [Fact]
    public void EmptyName_StaysPresent()
    {
        using var merc = Open(named: true);
        if (merc is null) return;
        Assert.NotEmpty(merc.Get(merc.Loader));

        merc.Set([]);

        var (fresh, _) = LiveEdit.WriteAndReload(merc.Loader, merc.Save);
        using var __ = fresh;
        Assert.True(LiveEdit.Field(merc.Details(fresh), NameField).Present);
        Assert.Empty(merc.Get(fresh));
    }

    [Fact]
    public void OriginalName_SetBackAfterALongerOne_RestoresEveryByte()
    {
        using var merc = Open(named: true);
        if (merc is null) return;
        var original = WrittenSaveBytes.Of(merc.Loader, merc.Save);
        var name = merc.Get(merc.Loader);

        merc.Set(LongName);
        WrittenSaveBytes.AssertDiffer(original, WrittenSaveBytes.Of(merc.Loader, merc.Save));
        merc.Set(name);

        WrittenSaveBytes.AssertSame(original, WrittenSaveBytes.Of(merc.Loader, merc.Save));
    }

    [Fact]
    public void ScalarField_IsRefusedByBothCalls()
    {
        using var merc = Open(named: true);
        if (merc is null) return;
        const string scalar = "_mercenaryNo";
        Assert.True(LiveEdit.Field(merc.Details(merc.Loader), scalar).Present);
        var version = merc.Loader.GetMutationVersion();

        Assert.Equal(CrimsonErrorCode.NotInlineBytes,
            Assert.Throws<CrimsonSaveException>(() => merc.Get(merc.Loader, scalar)).ErrorCode);
        Assert.Equal(CrimsonErrorCode.NotInlineBytes,
            Assert.Throws<CrimsonSaveException>(() => merc.Set([1, 2, 3, 4], scalar)).ErrorCode);

        Assert.Equal(version, merc.Loader.GetMutationVersion());
        Assert.False(merc.Loader.HasStructuralEdit);
    }
}
