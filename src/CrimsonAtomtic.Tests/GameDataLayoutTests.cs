using System.Runtime.InteropServices;
using System.Text;
using CrimsonAtomtic.RustInterop;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Which archive layout an install is taken for, over a made-up manifest: a
/// live install only ever shows the layout of its own version.
/// </summary>
public sealed class GameDataLayoutTests
{
    private const string Pamt = @"X:\game\0008\0.pamt";
    private const string ModernBin = "gamedata/binarystaticinfo__/bin";
    private const string LegacyBin = "gamedata/binary__/client/bin";
    private const string PalocRoot = "gamedata/stringtable/binary__";

    [Fact]
    public void Resolve_OldDirectoryAlone_IsLegacy()
    {
        var layout = GameDataLayout.Resolve(new FakePaz { [LegacyBin] = [] }, Pamt);

        Assert.Equal(LegacyBin, layout.BinDirectory);
        Assert.Equal("skill.pabgb", layout.Body("skill"));
        Assert.Equal("skill.pabgh", layout.Header("skill"));
    }

    [Fact]
    public void Resolve_NewDirectoryAlone_IsModern()
    {
        var layout = GameDataLayout.Resolve(new FakePaz { [ModernBin] = [] }, Pamt);

        Assert.Equal(ModernBin, layout.BinDirectory);
        Assert.Equal("skill.staticinfobody", layout.Body("skill"));
        Assert.Equal("skill.staticinfoheader", layout.Header("skill"));
    }

    [Fact]
    public void Resolve_BothDirectories_PrefersTheNewest() =>
        Assert.Same(GameDataLayout.Modern,
            GameDataLayout.Resolve(new FakePaz { [LegacyBin] = [], [ModernBin] = [] }, Pamt));

    [Theory]
    [InlineData(CrimsonErrorCode.NotFound)]
    [InlineData(CrimsonErrorCode.Io)]
    public void Resolve_MissingManifest_IsModern(int errorCode) =>
        Assert.Same(GameDataLayout.Modern,
            GameDataLayout.Resolve(new FakePaz { ErrorCode = errorCode }, Pamt));

    [Fact]
    public void ResolvePalocFiles_LanguageDirectory_ListsItsPalocFilesSorted()
    {
        var paz = new FakePaz
        {
            [$"{PalocRoot}/eng"] = ["b.paloc", "a.paloc", "x.txt"],
            [PalocRoot] = ["localizationstring_eng.paloc"],
        };

        var found = GameDataLayout.ResolvePalocFiles(paz, Pamt, "eng");

        Assert.NotNull(found);
        Assert.Equal($"{PalocRoot}/eng", found.Value.Directory);
        Assert.Equal(["a.paloc", "b.paloc"], found.Value.Files);
    }

    [Fact]
    public void ResolvePalocFiles_OneBlobPerLanguage_IsThatFile()
    {
        var paz = new FakePaz
        {
            [PalocRoot] = ["localizationstring_kor.paloc", "localizationstring_eng.paloc"],
        };

        var found = GameDataLayout.ResolvePalocFiles(paz, Pamt, "eng");

        Assert.NotNull(found);
        Assert.Equal(PalocRoot, found.Value.Directory);
        Assert.Equal(["localizationstring_eng.paloc"], found.Value.Files);
    }

    [Fact]
    public void ResolvePalocFiles_LanguageNotInTheGroup_IsNull()
    {
        var otherLanguage = new FakePaz
        {
            [PalocRoot] = ["localizationstring_kor.paloc"],
            [$"{PalocRoot}/kor"] = ["a.paloc"],
        };

        Assert.Null(GameDataLayout.ResolvePalocFiles(otherLanguage, Pamt, "eng"));
        Assert.Null(GameDataLayout.ResolvePalocFiles(new FakePaz(), Pamt, "eng"));
    }

    /// <summary>
    /// An archive group with the directories given, each holding the named
    /// files. Any other directory fails with <see cref="ErrorCode"/>.
    /// </summary>
    private sealed class FakePaz : IPazExtractor
    {
        private readonly Dictionary<string, string[]> _directories = new(StringComparer.Ordinal);

        public int ErrorCode { get; init; } = CrimsonErrorCode.NotFound;

        public string[] this[string directory]
        {
            init => _directories[directory] = value;
        }

        public IReadOnlyList<PazFileEntry> ListDir(string pamtPath, string directory) =>
            _directories.TryGetValue(directory, out var names)
                ? names.Select(Entry).ToArray()
                : throw new CrimsonSaveException(ErrorCode, directory);

        public byte[] ExtractFile(string pamtPath, string directory, string fileName) =>
            throw new NotSupportedException();

        public (byte[] Buffer, int Count) ListNpcPortraits(string pamtPath) =>
            throw new NotSupportedException();

        // The record starts with its name buffer, zero-padded, the way crimson-rs fills it.
        private static PazFileEntry Entry(string name)
        {
            var bytes = new byte[Marshal.SizeOf<PazFileEntry>()];
            Encoding.UTF8.GetBytes(name, bytes);
            return MemoryMarshal.Read<PazFileEntry>(bytes);
        }
    }
}
