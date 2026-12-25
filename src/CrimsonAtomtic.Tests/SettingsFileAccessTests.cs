using CrimsonAtomtic.Ui.Services;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// The settings file when it cannot be read or written: that is no reason to
/// treat it as corrupt or to lose a change for the rest of the run. And a
/// change to one setting keeps the others that are on disk.
/// </summary>
public sealed class SettingsFileAccessTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("crimson-settings-access-").FullName;

    public void Dispose()
    {
        // A failed test can leave a write under way, which would make the folder again.
        AppSettingsStore.Flush(TimeSpan.FromSeconds(10));
        Directory.Delete(_dir, recursive: true);
    }

    private string SettingsPath => Path.Combine(_dir, AppSettingsStore.FileName);

    /// <summary>A file another process holds is good settings JSON, so it is not renamed aside.</summary>
    [Fact]
    public void Load_AFileHeldByAnotherProcess_GivesDefaultsAndLeavesTheFile()
    {
        // Only Windows enforces the share mode that makes the read fail.
        if (!OperatingSystem.IsWindows()) return;
        Assert.True(AppSettingsStore.TrySave(_dir, new AppSettings { UiLanguage = "ja" }));

        // Renaming stays allowed, so an attempt to move the file aside would succeed.
        using (new FileStream(SettingsPath, FileMode.Open, FileAccess.Read, FileShare.Delete))
        {
            Assert.Null(AppSettingsStore.Load(_dir).UiLanguage);
        }

        Assert.Equal([SettingsPath], Directory.GetFiles(_dir));
        Assert.Equal("ja", AppSettingsStore.Load(_dir).UiLanguage);
    }

    [Fact]
    public async Task Update_ThatCannotBeWritten_SaysSo_KeepsTheChange_AndDoesNotBlockTheNext()
    {
        // A file where the settings folder belongs.
        var blocked = Path.Combine(_dir, "blocked");
        await File.WriteAllTextAsync(blocked, string.Empty, TestContext.Current.CancellationToken);
        var good = Path.Combine(_dir, "good");

        var failed = AppSettingsStore.UpdateAsync(blocked, s => s with { FontSize = 18 });
        var next = AppSettingsStore.UpdateAsync(good, s => s with { FontSize = 16 });

        Assert.False(await failed);
        Assert.Equal(18, AppSettingsStore.Current(blocked).FontSize);
        Assert.True(await next);
        Assert.Equal(16, AppSettingsStore.Load(good).FontSize);
    }

    [Fact]
    public async Task Update_OfOneSetting_KeepsWhatTheFileAlreadyHolds()
    {
        Assert.True(AppSettingsStore.TrySave(_dir, new AppSettings
        {
            CustomGemSets = [new CustomGemSet { Label = "Mine", GemKeys = [11, 22] }],
            GameInstallRoot = @"D:\Games\Crimson Desert",
            DisclaimerAcceptedVersion = 3,
        }));

        Assert.True(await AppSettingsStore.UpdateAsync(_dir, s => s with { FontSize = 18 }));

        var stored = AppSettingsStore.Load(_dir);
        Assert.Equal(18, stored.FontSize);
        Assert.Equal(@"D:\Games\Crimson Desert", stored.GameInstallRoot);
        Assert.Equal(3, stored.DisclaimerAcceptedVersion);
        var gems = Assert.Single(stored.CustomGemSets!);
        Assert.Equal("Mine", gems.Label);
        Assert.Equal([11u, 22u], gems.GemKeys);
    }
}
