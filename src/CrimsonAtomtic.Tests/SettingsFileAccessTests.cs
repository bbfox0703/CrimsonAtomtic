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

    /// <summary>The defaults a held file loads as are not the user's settings, so they never replace them.</summary>
    [Fact]
    public async Task Update_WhileTheFileIsHeld_IsWrittenOntoTheFilesOwnSettings()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.True(AppSettingsStore.TrySave(_dir, new AppSettings { UiLanguage = "ja" }));

        Task<bool> write;
        using (Hold())
        {
            Assert.Null(AppSettingsStore.Current(_dir).UiLanguage);
            write = AppSettingsStore.UpdateAsync(_dir, s => s with { FontSize = 18 });
            Assert.Equal(18, AppSettingsStore.Current(_dir).FontSize);
        }

        Assert.True(await write);
        var stored = AppSettingsStore.Load(_dir);
        Assert.Equal(("ja", 18d), (stored.UiLanguage, stored.FontSize));
        Assert.Equal(("ja", 18d), (AppSettingsStore.Current(_dir).UiLanguage, AppSettingsStore.Current(_dir).FontSize));
    }

    [Fact]
    public async Task Update_WhileTheFileStaysHeld_SaysSo_AndIsWrittenAtTheEndOfTheRun()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.True(AppSettingsStore.TrySave(_dir, new AppSettings { UiLanguage = "ja" }));

        using (Hold())
        {
            Assert.False(await AppSettingsStore.UpdateAsync(_dir, s => s with { FontSize = 18 }));
            Assert.False(AppSettingsStore.IsRead(_dir));
        }
        // Nothing asks for the settings between the release and the end of the run.
        AppSettingsStore.Flush(TimeSpan.FromSeconds(10));
        Assert.Equal(("ja", 18d), (AppSettingsStore.Load(_dir).UiLanguage, AppSettingsStore.Load(_dir).FontSize));

        Assert.True(AppSettingsStore.IsRead(_dir));
        Assert.True(await AppSettingsStore.UpdateAsync(_dir, s => s with { SummaryCollapsed = true }));

        var stored = AppSettingsStore.Load(_dir);
        Assert.Equal(("ja", 18d, true), (stored.UiLanguage, stored.FontSize, stored.SummaryCollapsed));
    }

    /// <summary>A scanner lets go of a file within moments, and startup waits that long for it.</summary>
    [Fact]
    public void Current_WaitsForAFileHeldForAMoment()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.True(AppSettingsStore.TrySave(_dir, new AppSettings { UiLanguage = "ja" }));

        // A thread of its own: a timer would wait for a free pool thread.
        var held = Hold();
        var release = new Thread(() =>
        {
            Thread.Sleep(30);
            held.Dispose();
        });
        release.Start();

        Assert.Equal("ja", AppSettingsStore.Current(_dir).UiLanguage);
        release.Join();
    }

    /// <summary>A corrupt file that cannot be renamed aside is still the only copy, so it stays.</summary>
    [Fact]
    public async Task Update_WhileACorruptFileCannotBeRenamed_LeavesIt()
    {
        if (!OperatingSystem.IsWindows()) return;
        const string Corrupt = "{ \"ui_language\": \"ja\", }}";
        await File.WriteAllTextAsync(SettingsPath, Corrupt, TestContext.Current.CancellationToken);

        // Readable, but not to be moved or replaced.
        using (new FileStream(SettingsPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.False(await AppSettingsStore.UpdateAsync(_dir, s => s with { FontSize = 18 }));
        }
        Assert.Equal(Corrupt, await File.ReadAllTextAsync(SettingsPath, TestContext.Current.CancellationToken));

        Assert.True(await AppSettingsStore.UpdateAsync(_dir, s => s with { SummaryCollapsed = true }));

        Assert.Equal(18, AppSettingsStore.Load(_dir).FontSize);
        var aside = Assert.Single(Directory.GetFiles(_dir, "settings.corrupt-*.json"));
        Assert.Equal(Corrupt, await File.ReadAllTextAsync(aside, TestContext.Current.CancellationToken));
    }

    private FileStream Hold() => new(SettingsPath, FileMode.Open, FileAccess.Read, FileShare.None);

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
