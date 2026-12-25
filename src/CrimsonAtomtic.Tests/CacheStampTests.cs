using CrimsonAtomtic.Ui.Services;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// The stamp that ties a folder of cached images to a game build: files are
/// named by key only, so after an update an old image looks like a current one.
/// </summary>
public sealed class CacheStampTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("crimson-cache-stamp-").FullName;

    public CacheStampTests()
    {
        File.WriteAllBytes(Image, [1]);
        File.WriteAllText(Notes, "mine");
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Image => Path.Combine(_dir, "1.webp");

    private string Notes => Path.Combine(_dir, "notes.txt");

    [Fact]
    public void ACacheIsCurrentOnlyForTheGameItWasFilledFrom()
    {
        var stamp = CacheStamp.For("2.07.03");
        Assert.False(CacheStamp.IsCurrent(_dir, stamp));

        CacheStamp.Write(_dir, stamp);

        Assert.True(CacheStamp.IsCurrent(_dir, stamp));
        Assert.False(CacheStamp.IsCurrent(_dir, CacheStamp.For("2.07.04")));
    }

    /// <summary>With no version to compare, a cache that may be fine is not thrown away.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void AnUnknownGameVersion_LeavesTheCacheAsItIs(string? version)
    {
        var stamp = CacheStamp.For(version);
        Assert.Null(stamp);
        Assert.True(CacheStamp.IsCurrent(_dir, stamp));

        CacheStamp.ClearIfStale(_dir, stamp);
        CacheStamp.Write(_dir, stamp);

        Assert.True(File.Exists(Image));
        Assert.False(File.Exists(Path.Combine(_dir, CacheStamp.FileName)));
    }

    [Fact]
    public void ClearIfStale_RemovesTheImagesOfAnotherBuild_AndStampsTheNewOne()
    {
        CacheStamp.Write(_dir, CacheStamp.For("2.07.03"));
        var installed = CacheStamp.For("2.07.04");

        CacheStamp.ClearIfStale(_dir, installed);

        Assert.False(File.Exists(Image));
        Assert.Equal("mine", File.ReadAllText(Notes));
        Assert.True(CacheStamp.IsCurrent(_dir, installed));
    }

    [Fact]
    public void ClearIfStale_KeepsACurrentCache()
    {
        var installed = CacheStamp.For("2.07.04");
        CacheStamp.Write(_dir, installed);

        CacheStamp.ClearIfStale(_dir, installed);

        Assert.True(File.Exists(Image));
    }
}
