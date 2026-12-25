using System.Text;
using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Tools → Rename Mercenary: the name that lands in the save, and the names
/// it refuses. Without game data the window only lacks the character names,
/// so these need a test save and no install.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class RenameMercenaryTests
{
    private sealed class Harness : IDisposable
    {
        private readonly NativeSaveLoader _native = new();
        private readonly LocalizationProvider _localization = new(new NativePazExtractor());

        public Harness(string live)
        {
            Save = new ScratchSave(live);
            Loader = new FaultInjectingLoader(_native);
            Blocks = Loader.Load(Save.Path).Blocks;
            Window = Open(Loader, Journal);
        }

        public ScratchSave Save { get; }

        public FaultInjectingLoader Loader { get; }

        public IReadOnlyList<BlockSummary> Blocks { get; }

        public ChangeJournal Journal { get; } = new();

        public RenameMercenaryViewModel Window { get; }

        public RenameMercenaryViewModel Open(ISaveLoader loader, ChangeJournal journal) =>
            RenameMercenaryViewModel.TryCreate(loader, _localization, journal, Save.Path, Blocks)
            ?? throw new Xunit.Sdk.XunitException("the test save has no mercenary to rename");

        public IReadOnlyList<BlockDetails> Mercenaries(ISaveLoader loader) => List(loader).Elements!;

        public byte[] StoredName(ISaveLoader loader, MercenaryRow row) =>
            loader.GetInlineBytesField(Block, [new PathStep((uint)List(loader).FieldIndex, (uint)row.Index)],
                LiveEdit.Field(Mercenaries(loader)[row.Index], SaveSchemaNames.MercenaryName).FieldIndex);

        private int Block => Blocks.First(b => b.ClassName == SaveSchemaNames.MercenaryClanSaveData).Index;

        private DecodedFieldRow List(ISaveLoader loader) =>
            LiveEdit.Field(loader.LoadBlockDetails(Save.Path, Block), SaveSchemaNames.MercenaryDataList);

        public void Dispose()
        {
            _localization.Dispose();
            _native.Dispose();
            Save.Dispose();
        }
    }

    private static Harness? Open() =>
        File.Exists("crimson_rs.dll") && TestSaves.Newest() is { } live ? new Harness(live) : null;

    private static MercenaryRow Unnamed(Harness h)
    {
        var row = h.Window.Mercenaries.First(m => m.OriginalName.Length == 0);
        Assert.False(LiveEdit.Field(h.Mercenaries(h.Loader)[row.Index], SaveSchemaNames.MercenaryName).Present);
        return row;
    }

    private static async Task AssertRefused(Harness h, MercenaryRow row)
    {
        var version = h.Loader.GetEditVersion();

        await h.Window.ApplyRenameAsync(row);

        Assert.NotNull(row.LastError);
        Assert.Null(row.AppliedName);
        Assert.Equal(version, h.Loader.GetEditVersion());
        Assert.False(h.Window.IsDirty);
        Assert.Equal(0, h.Journal.Count);
    }

    [Fact]
    public async Task AFirstName_IsWrittenAsUtf8_AndNothingElseChanges()
    {
        using var h = Open();
        if (h is null) return;
        var row = Unnamed(h);
        var before = h.Mercenaries(h.Loader);
        row.NewName = "黒星";

        await h.Window.ApplyRenameAsync(row);

        Assert.Null(row.LastError);
        Assert.True(h.Window.IsDirty);
        Assert.Equal(1, h.Journal.Count);
        var (fresh, _) = LiveEdit.WriteAndReload(h.Loader, h.Save);
        using var __ = fresh;
        Assert.Equal(Encoding.UTF8.GetBytes("黒星"), h.StoredName(fresh, row));
        var after = h.Mercenaries(fresh);
        Assert.Equal([SaveSchemaNames.MercenaryName], LiveEdit.ChangedFields(before[row.Index], after[row.Index]));
        Assert.Equal(before.Where((_, i) => i != row.Index).Select(LiveEdit.Dump),
            after.Where((_, i) => i != row.Index).Select(LiveEdit.Dump));
        var reopened = h.Open(fresh, new ChangeJournal()).Mercenaries[row.Index];
        Assert.Equal("黒星", reopened.NewName);
        Assert.Equal("黒星", reopened.OriginalName);
    }

    [Fact]
    public async Task ARenameBackToTheStoredName_IsWrittenToo()
    {
        using var h = Open();
        if (h is null) return;
        var row = h.Window.Mercenaries.First(m => m.OriginalName.Length > 0);
        var original = row.OriginalName;
        row.NewName = original + "2";
        await h.Window.ApplyRenameAsync(row);
        Assert.Equal(original + "2", Encoding.UTF8.GetString(h.StoredName(h.Loader, row)));

        row.NewName = original;
        await h.Window.ApplyRenameAsync(row);

        Assert.Equal(original, Encoding.UTF8.GetString(h.StoredName(h.Loader, row)));
        Assert.Equal(2, h.Journal.Count);
    }

    [Fact]
    public async Task TheStoredName_IsNotWrittenAgain()
    {
        using var h = Open();
        if (h is null) return;
        var version = h.Loader.GetEditVersion();

        await h.Window.ApplyRenameAsync(h.Window.Mercenaries.First(m => m.OriginalName.Length > 0));

        Assert.Equal(version, h.Loader.GetEditVersion());
        Assert.False(h.Window.IsDirty);
        Assert.Equal(0, h.Journal.Count);
    }

    /// <summary>The game stores "no custom name" as an absent field, never as an empty one.</summary>
    [Fact]
    public async Task ClearingAName_IsRefused()
    {
        using var h = Open();
        if (h is null) return;
        var row = h.Window.Mercenaries.First(m => m.OriginalName.Length > 0);
        row.NewName = string.Empty;

        await AssertRefused(h, row);
    }

    /// <summary>The limit counts UTF-8 bytes, which is what the save stores.</summary>
    [Theory]
    [InlineData("a", 65)]
    [InlineData("黒", 22)]
    public async Task ANameOver64Bytes_IsRefused(string character, int count)
    {
        using var h = Open();
        if (h is null) return;
        var row = Unnamed(h);
        row.NewName = string.Concat(Enumerable.Repeat(character, count));

        await AssertRefused(h, row);
    }

    [Fact]
    public async Task ANameOf64Bytes_IsWritten()
    {
        using var h = Open();
        if (h is null) return;
        var row = Unnamed(h);
        row.NewName = string.Concat(Enumerable.Repeat("黒", 21)) + "a";
        Assert.Equal(64, Encoding.UTF8.GetByteCount(row.NewName));

        await h.Window.ApplyRenameAsync(row);

        Assert.Null(row.LastError);
        Assert.Equal(row.NewName, Encoding.UTF8.GetString(h.StoredName(h.Loader, row)));
    }

    [Fact]
    public async Task ARenameThatFails_SaysSoAndClaimsNoChange()
    {
        using var h = Open();
        if (h is null) return;
        var row = Unnamed(h);
        row.NewName = "Blackstar";
        h.Loader.Fail = c => c.Op == nameof(ISaveLoader.SetInlineBytesField);

        await AssertRefused(h, row);

        Assert.Equal(1, h.Loader.Injected);
        Assert.Contains(h.Loader.ErrorCodeName, row.LastError, StringComparison.Ordinal);
    }

    [Fact]
    public void ASaveWithoutMercenaries_OpensNoWindow()
    {
        using var loader = new NativeSaveLoader();
        using var localization = new LocalizationProvider(new NativePazExtractor());

        Assert.Null(RenameMercenaryViewModel.TryCreate(loader, localization, new ChangeJournal(), "save.save", []));
    }
}
