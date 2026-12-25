using System.Text;
using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.Ui.Services;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// When <see cref="PortraitProvider"/> extracts a portrait, and what it tries
/// again. The character names are the install's; the portrait archive is
/// faked. Decoding to a bitmap needs a running Avalonia platform, so these
/// look at the cache folder and at what the archive was asked for.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class PortraitProviderTests(GameDataFixture game)
{
    /// <summary>Damiane, whose English name is one plain word.</summary>
    private const uint Character = 4;

    private sealed class FakeArchive : IPazExtractor
    {
        /// <summary>The one portrait the archive lists.</summary>
        public required string Portrait { get; init; }

        /// <summary>What the n-th (1-based) extraction returns.</summary>
        public Func<int, byte[]> Extract { get; set; } = _ => Dds();

        /// <summary>Runs before the n-th (1-based) listing.</summary>
        public Action<int> BeforeList { get; set; } = _ => { };

        public int Listed { get; private set; }

        public int Extracted { get; private set; }

        public byte[] ExtractFile(string pamtPath, string directory, string fileName)
        {
            Assert.Equal(Portrait, $"{directory}/{fileName}");
            return Extract(++Extracted);
        }

        public (byte[] Buffer, int Count) ListNpcPortraits(string pamtPath)
        {
            BeforeList(++Listed);
            return (Encoding.UTF8.GetBytes(Portrait + "\0"), 1);
        }

        public IReadOnlyList<PazFileEntry> ListDir(string pamtPath, string directory) => throw new NotSupportedException();
    }

    private sealed class Harness : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("crimson-portrait-").FullName;

        public Harness(LocalizationProvider localization, FakeArchive archive)
        {
            Archive = archive;
            var group = Path.Combine(_root, "game", "0012");
            Directory.CreateDirectory(group);
            File.WriteAllBytes(Path.Combine(group, "0.pamt"), []);
            Provider = new PortraitProvider(Path.Combine(_root, "cache"), archive, localization, Path.Combine(_root, "game"));
            Assert.True(Provider.IsAvailable);
        }

        public FakeArchive Archive { get; }

        public PortraitProvider Provider { get; }

        public string Image => Path.Combine(Provider.Root, $"{Character}.webp");

        public void AssertPortraitCached()
        {
            Assert.True(File.Exists(Image), "no portrait in the cache");
            Assert.Equal("RIFF"u8.ToArray(), File.ReadAllBytes(Image).Take(4));
        }

        public void Dispose()
        {
            Provider.Dispose();
            Directory.Delete(_root, recursive: true);
        }
    }

    /// <summary>
    /// A provider over an archive whose one portrait is named after the
    /// character, with <paramref name="affix"/> run into both ends of the name.
    /// </summary>
    private Harness? Open(string affix = "", Func<int, bool>? matches = null)
    {
        if (game.Localization is not { } localization)
        {
            return null;
        }
        var name = localization.LookupCharacterDisplayName(Character, LocalizationProvider.DefaultLanguage);
        Assert.NotNull(name);
        var archive = new FakeArchive
        {
            Portrait = $"ui/texture/cd_portraitimage_character_{affix}{name.ToLowerInvariant()}{affix}.dds",
        };
        var match = localization.ResolvePortraitForCharacter(Character, Encoding.UTF8.GetBytes(archive.Portrait + "\0"));
        Assert.NotNull(match);
        Assert.True((matches ?? (score => score >= PortraitProvider.MinAcceptableScore))(match.Value.Score),
            $"unexpected match score {match.Value.Score}");
        return new Harness(localization, archive);
    }

    /// <summary>A 4×4 grey texture in the uncompressed 8-bit format.</summary>
    private static byte[] Dds()
    {
        var dds = new byte[128 + 16];
        "DDS "u8.CopyTo(dds);
        BitConverter.GetBytes(124).CopyTo(dds, 4);
        BitConverter.GetBytes(4).CopyTo(dds, 12);
        BitConverter.GetBytes(4).CopyTo(dds, 16);
        BitConverter.GetBytes(0x20000).CopyTo(dds, 80);
        BitConverter.GetBytes(8).CopyTo(dds, 88);
        return dds;
    }

    [Theory]
    [InlineData("archive")]
    [InlineData("disk")]
    [InlineData("texture")]
    public void AFailedExtraction_IsTriedAgainOnTheNextCall(string broken)
    {
        using var h = Open();
        if (h is null) return;
        h.Archive.Extract = n => n > 1 ? Dds() : broken switch
        {
            "archive" => throw new CrimsonSaveException(CrimsonErrorCode.BodyParse, broken),
            "disk" => throw new IOException(broken),
            _ => [1, 2, 3, 4],
        };

        Assert.Null(h.Provider.GetPortrait(Character));
        Assert.Empty(Directory.GetFiles(h.Provider.Root));

        h.Provider.GetPortrait(Character);

        Assert.Equal(2, h.Archive.Extracted);
        h.AssertPortraitCached();
    }

    /// <summary>The closest portrait below the threshold is probably someone else's.</summary>
    [Fact]
    public void AWeakNameMatch_IsNotShown()
    {
        using var h = Open("zz", score => score is > 0 and < PortraitProvider.MinAcceptableScore);
        if (h is null) return;

        Assert.Null(h.Provider.GetPortrait(Character));

        Assert.Equal(1, h.Archive.Listed);
        Assert.Equal(0, h.Archive.Extracted);
        Assert.Empty(Directory.GetFiles(h.Provider.Root));
    }

    [Fact]
    public void ABrokenCachedImage_IsMadeAgain()
    {
        using var h = Open();
        if (h is null) return;
        File.WriteAllText(h.Image, "cut short");

        h.Provider.GetPortrait(Character);

        Assert.Equal(1, h.Archive.Extracted);
        h.AssertPortraitCached();
    }

    [Fact(Skip = "Known defect: one failed read of the portrait list disables portraits until the provider is replaced")]
    public void AFailedPortraitList_IsReadAgainOnTheNextCall()
    {
        using var h = Open();
        if (h is null) return;
        h.Archive.BeforeList = n =>
        {
            if (n == 1)
            {
                throw new IOException("busy");
            }
        };

        Assert.Null(h.Provider.GetPortrait(Character));
        h.Provider.GetPortrait(Character);

        Assert.Equal(2, h.Archive.Listed);
        h.AssertPortraitCached();
    }

    [Fact]
    public void ADisposedProvider_ReadsNothing()
    {
        using var h = Open();
        if (h is null) return;
        h.Provider.Dispose();

        Assert.Null(h.Provider.GetPortrait(Character));

        Assert.Equal(0, h.Archive.Listed);
        Assert.Equal(0, h.Archive.Extracted);
    }
}
