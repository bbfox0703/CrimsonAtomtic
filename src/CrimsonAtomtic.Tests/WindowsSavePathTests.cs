using CrimsonAtomtic.Core;
using CrimsonAtomtic.Ui.Platform;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Which launcher <see cref="WindowsPlatformPaths"/> says a save path belongs
/// to. Backups are filed by the answer, so a wrong one mixes the slots of two
/// launchers that share a user id. Only the path is looked at; no file or
/// folder has to exist.
/// </summary>
public sealed class WindowsSavePathTests
{
    private static readonly string LocalAppData =
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    private static SavePlatform Classify(params string[] parts) =>
        new WindowsPlatformPaths().ClassifySavePath(Path.Combine([LocalAppData, .. parts]));

    [Theory]
    [InlineData("CD", SavePlatform.Steam)]
    [InlineData("CD_Epic", SavePlatform.Epic)]
    [InlineData("CD_GamePass", SavePlatform.GamePass)]
    public void EachLaunchersFolder_IsThatLauncher(string folder, SavePlatform platform) =>
        Assert.Equal(platform, Classify("Pearl Abyss", folder, "save", "1", "slot0", "save.save"));

    /// <summary>Every launcher's folder starts with Steam's name, so the whole name has to match.</summary>
    [Theory]
    [InlineData("Pearl Abyss", "CD_Other")]
    [InlineData("Pearl Abyss", "CDX")]
    [InlineData("Pearl Abyss Backup", "CD")]
    [InlineData("Elsewhere", "CD")]
    public void AFolderThatOnlyLooksLikeOne_IsUnknown(string parent, string folder) =>
        Assert.Equal(SavePlatform.Unknown, Classify(parent, folder, "save", "1", "slot0", "save.save"));

    [Fact]
    public void CaseAndSlashes_DoNotMatter()
    {
        if (!OperatingSystem.IsWindows()) return;
        var path = Path.Combine(LocalAppData, "Pearl Abyss", "CD_Epic", "save", "1", "slot0", "save.save");
        var paths = new WindowsPlatformPaths();

        Assert.Equal(SavePlatform.Epic, paths.ClassifySavePath(path.ToUpperInvariant()));
        Assert.Equal(SavePlatform.Epic, paths.ClassifySavePath(path.ToLowerInvariant()));
        Assert.Equal(SavePlatform.Epic, paths.ClassifySavePath(path.Replace('\\', '/')));
    }

    [Fact]
    public void ARelativeStep_IsResolvedBeforeTheFolderIsRead()
    {
        Assert.Equal(SavePlatform.Epic, Classify("Pearl Abyss", "CD", "..", "CD_Epic", "save", "1", "slot0", "save.save"));
        Assert.Equal(SavePlatform.Unknown, Classify("Pearl Abyss", "CD", "..", "..", "save.save"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("bad\0path")]
    public void WhatIsNoPath_IsUnknown(string path) =>
        Assert.Equal(SavePlatform.Unknown, new WindowsPlatformPaths().ClassifySavePath(path));
}
