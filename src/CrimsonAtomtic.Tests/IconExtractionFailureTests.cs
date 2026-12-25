using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.Ui.Services;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// What an icon run does when an item goes wrong, is already there, or is cut
/// short (<see cref="IconExtractionService"/>). The item tables are the
/// install's; the archives are faked, so a run costs no decryption.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class IconExtractionFailureTests(GameDataFixture game)
{
    private static readonly byte[] NotADds = [1, 2, 3, 4];

    private sealed class Harness : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("crimson-icon-failure-").FullName;

        public Harness(LocalizationProvider localization)
        {
            Localization = localization;
            GameRoot = Path.Combine(_root, "game");
            Cache = Path.Combine(_root, "cache");
            Directory.CreateDirectory(Cache);
            BasePamt = AddArchive(GameRoot);
        }

        public LocalizationProvider Localization { get; }

        public string GameRoot { get; }

        public string Cache { get; }

        public string BasePamt { get; }

        public FakeArchive Archive { get; } = new();

        public static string AddArchive(string installRoot)
        {
            var pamt = Path.Combine(installRoot, "0012", "0.pamt");
            Directory.CreateDirectory(Path.GetDirectoryName(pamt)!);
            File.WriteAllBytes(pamt, []);
            return pamt;
        }

        /// <summary>
        /// Items in run order whose icons no other item uses, with the texture
        /// each asks for first.
        /// </summary>
        public List<(uint Key, string Texture)> Items(bool dlc = false)
        {
            var items = LiveEdit.ItemKeys(Localization)
                .Select(k => (Key: k, Textures: Localization.GetItemIconPathHashes(k)
                    .Select(Localization.ResolveStringInfoHash).OfType<string>().Where(n => n.Length > 0)
                    .Select(n => n.ToLowerInvariant() + ".dds").Distinct().ToList()))
                .ToList();
            var uses = items.SelectMany(i => i.Textures).CountBy(t => t).ToDictionary(p => p.Key, p => p.Value);
            return items.Where(i => i.Textures.Count > 0 && i.Textures.All(t => uses[t] == 1)
                                    && Localization.ItemDlcName(i.Key) is not null == dlc)
                .Select(i => (i.Key, i.Textures[0])).ToList();
        }

        public string Image(uint key) => Path.Combine(Cache, $"{key}.webp");

        public Task<IconExtractionResult> RunAsync(bool overwrite = false, CancellationToken token = default) =>
            IconExtractionService.RunAsync(Localization, Archive, GameRoot, Cache, overwrite, cancellationToken: token);

        public void Dispose() => Directory.Delete(_root, recursive: true);
    }

    /// <summary>Archives that hold what <see cref="Read"/> returns; null is a file that is not there.</summary>
    private sealed class FakeArchive : IPazExtractor
    {
        public Func<string, string, byte[]?> Read { get; set; } = (_, _) => null;

        public List<(string Pamt, string Texture)> Asked { get; } = [];

        public byte[] ExtractFile(string pamtPath, string directory, string fileName)
        {
            Asked.Add((pamtPath, fileName));
            return Read(pamtPath, fileName) ?? throw new CrimsonSaveException(CrimsonErrorCode.NotFound, fileName);
        }

        public (byte[] Buffer, int Count) ListNpcPortraits(string pamtPath) => throw new NotSupportedException();

        public IReadOnlyList<PazFileEntry> ListDir(string pamtPath, string directory) => throw new NotSupportedException();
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

    private static void AssertIsWebp(string path) =>
        Assert.Equal("RIFF"u8.ToArray(), File.ReadAllBytes(path).Take(4));

    private Harness? Open() => game.Localization is { } localization ? new Harness(localization) : null;

    [Fact]
    public async Task ATextureThatDoesNotDecode_IsReportedAndTheRunGoesOn()
    {
        using var h = Open();
        if (h is null) return;
        var items = h.Items();
        var (bad, good) = (items[0], items[1]);
        h.Archive.Read = (_, name) => name == bad.Texture ? NotADds : name == good.Texture ? Dds() : null;

        var result = await h.RunAsync();

        Assert.Equal((1, 1), (result.Failed, result.Written));
        Assert.Contains($"itemKey={bad.Key} ", Assert.Single(result.FailureSamples), StringComparison.Ordinal);
        AssertIsWebp(h.Image(good.Key));
        Assert.Equal([h.Image(good.Key)], Directory.GetFiles(h.Cache));
    }

    /// <summary>
    /// A refill deletes the image of an item that has no icon now. An icon
    /// that could not be read is not one that is gone.
    /// </summary>
    [Theory]
    [InlineData("archive")]
    [InlineData("disk")]
    [InlineData("texture")]
    public async Task Refill_OfAnIconThatCannotBeRead_KeepsTheOldImage(string broken)
    {
        using var h = Open();
        if (h is null) return;
        var item = h.Items()[0];
        await File.WriteAllTextAsync(h.Image(item.Key), "old");
        h.Archive.Read = (_, name) => name != item.Texture ? null : broken switch
        {
            "archive" => throw new CrimsonSaveException(CrimsonErrorCode.BodyParse, name),
            "disk" => throw new IOException(name),
            _ => NotADds,
        };

        var result = await h.RunAsync(overwrite: true);

        Assert.Equal(1, result.Failed);
        Assert.Contains($"itemKey={item.Key} ", Assert.Single(result.FailureSamples), StringComparison.Ordinal);
        Assert.Equal("old", await File.ReadAllTextAsync(h.Image(item.Key)));
    }

    [Fact]
    public async Task TopUp_LeavesTheImagesThatAreThereAndAddsTheMissing()
    {
        using var h = Open();
        if (h is null) return;
        var items = h.Items();
        var (cached, missing) = (items[0], items[1]);
        await File.WriteAllTextAsync(h.Image(cached.Key), "old");
        h.Archive.Read = (_, name) => name == cached.Texture || name == missing.Texture ? Dds() : null;

        var result = await h.RunAsync(overwrite: false);

        Assert.Equal((1, 1, 0), (result.SkippedAlreadyCached, result.Written, result.Failed));
        Assert.Equal("old", await File.ReadAllTextAsync(h.Image(cached.Key)));
        AssertIsWebp(h.Image(missing.Key));
    }

    [Fact]
    public async Task Cancel_KeepsWhatIsWrittenAndLeavesNoPartialFile()
    {
        using var h = Open();
        if (h is null) return;
        var items = h.Items();
        var (first, second) = (items[0], items[1]);
        using var cancel = new CancellationTokenSource();
        h.Archive.Read = (_, name) =>
        {
            if (name == second.Texture)
            {
                cancel.Cancel();
            }
            return name == first.Texture || name == second.Texture ? Dds() : null;
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => h.RunAsync(token: cancel.Token));

        Assert.Equal([h.Image(first.Key)], Directory.GetFiles(h.Cache));
        AssertIsWebp(h.Image(first.Key));
    }

    /// <summary>A folder in the image's place makes the last step, the rename, fail.</summary>
    [Fact]
    public async Task AnImageThatCannotBeWritten_IsReportedAndLeavesNoTemporaryFile()
    {
        using var h = Open();
        if (h is null) return;
        var item = h.Items()[0];
        Directory.CreateDirectory(h.Image(item.Key));
        h.Archive.Read = (_, name) => name == item.Texture ? Dds() : null;

        var result = await h.RunAsync();

        Assert.Equal((1, 0), (result.Failed, result.Written));
        Assert.Contains($"itemKey={item.Key} ", Assert.Single(result.FailureSamples), StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(h.Cache));
    }

    [Fact]
    public async Task ManyFailures_AreAllCountedAndTenAreNamed()
    {
        using var h = Open();
        if (h is null) return;
        var bad = h.Items().Take(12).Select(i => i.Texture).ToHashSet();
        Assert.Equal(12, bad.Count);
        h.Archive.Read = (_, name) => bad.Contains(name) ? NotADds : null;

        var result = await h.RunAsync();

        Assert.Equal(12, result.Failed);
        Assert.Equal(10, result.FailureSamples.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADlcItem_IsLookedUpInItsDlcFirstAndThenInTheBaseGame(bool inDlc)
    {
        using var h = Open();
        if (h is null) return;
        var dlcItems = h.Items(dlc: true);
        if (dlcItems.Count == 0) return; // The DLC is not installed.
        var item = dlcItems[0];
        var dlcPamt = Harness.AddArchive(Path.Combine(
            h.GameRoot, GameDataLayout.DlcDirectory, h.Localization.ItemDlcName(item.Key)!));
        var holder = inDlc ? dlcPamt : h.BasePamt;
        h.Archive.Read = (pamt, name) => name == item.Texture && pamt == holder ? Dds() : null;

        var result = await h.RunAsync();

        Assert.Equal((1, 0), (result.Written, result.Failed));
        AssertIsWebp(h.Image(item.Key));
        string[] order = inDlc ? [dlcPamt] : [dlcPamt, h.BasePamt];
        Assert.Equal(order, h.Archive.Asked.Where(a => a.Texture == item.Texture).Select(a => a.Pamt));
    }
}
