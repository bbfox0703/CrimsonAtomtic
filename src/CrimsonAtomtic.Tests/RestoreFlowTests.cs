using CrimsonAtomtic.Core;
using CrimsonAtomtic.Ui.Services;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Restoring from the main window: into the folder of the backup's own
/// launcher and never into the open save's for want of a better one, and with
/// the open document kept when the restore does not come off.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class RestoreFlowTests(GameDataFixture game)
{
    private const string User = "102190433";
    private const string Slot = "slot3";

    /// <summary>
    /// A backup folder holding a copy of the open save, whose write time it
    /// keeps, with no record of where it came from.
    /// </summary>
    private static BackupEntry BackupWithoutSource(MainWindowSession s, SavePlatform platform)
    {
        var dir = Path.Combine(s.Vm.BackupService.BackupRoot, platform.ToString(), User, Slot, "2026-01-02_03-04-05Z");
        Directory.CreateDirectory(dir);
        File.Copy(s.Save.Path, Path.Combine(dir, SaveBackupService.SaveFileName));
        var entry = Assert.Single(s.Vm.BackupService.ListBackups());
        Assert.Equal(platform, entry.Platform);
        Assert.Null(entry.SourcePath);
        return entry;
    }

    /// <summary>Edit and save, so the slot's first state is in a backup that records its folder.</summary>
    private static async Task<BackupEntry> BackupBySavingAsync(MainWindowSession s)
    {
        await s.RaiseAStackAsync();
        await s.Vm.SaveCommand.ExecuteAsync(null);
        return Assert.Single(s.Vm.BackupService.ListBackups());
    }

    [Theory]
    [InlineData(SavePlatform.Unknown)]
    [InlineData(SavePlatform.Epic)]
    public async Task ABackupWithNoKnownFolder_IsRefusedWithoutAsking(SavePlatform platform)
    {
        // A Steam root is there, so a lookup that ignored the launcher would find one.
        using var s = await MainWindowSession.OpenAsync(game, save => new LauncherPaths(save.AppData,
            (SavePlatform.Steam, Path.Combine(save.Directory, "steam"))));
        if (s is null) return;
        var entry = BackupWithoutSource(s, platform);
        var before = await File.ReadAllBytesAsync(s.Save.Path);
        s.Answer(true);

        await s.Vm.RestoreFromBackupAsync(entry);

        Assert.Empty(s.Asked);
        Assert.False(string.IsNullOrEmpty(s.Vm.BulkOpStatus));
        Assert.Equal(before, await File.ReadAllBytesAsync(s.Save.Path));
        Assert.False(Directory.Exists(Path.Combine(s.Save.Directory, "steam")));
        Assert.DoesNotContain(s.Vm.BackupService.ListBackups(), e => e.IsPreRestore);
        Assert.Equal(s.Save.Path, s.Vm.LoadedPath);
    }

    [Fact]
    public async Task AnotherLaunchersBackup_GoesToThatLaunchersSlot()
    {
        using var s = await MainWindowSession.OpenAsync(game, save => new LauncherPaths(save.AppData,
            (SavePlatform.Steam, save.Directory), (SavePlatform.Epic, Path.Combine(save.AppData, "epic"))));
        if (s is null) return;
        var entry = BackupWithoutSource(s, SavePlatform.Epic);
        var before = await File.ReadAllBytesAsync(s.Save.Path);
        s.Answer(true);

        await s.Vm.RestoreFromBackupAsync(entry);

        var target = Path.Combine(s.Save.AppData, "epic", User, Slot, SaveBackupService.SaveFileName);
        Assert.Single(s.Asked);
        Assert.Equal(target, s.Vm.LoadedPath);
        Assert.Equal(before, await File.ReadAllBytesAsync(target));
        Assert.Equal(before, await File.ReadAllBytesAsync(s.Save.Path));
        s.AssertNothingEdited();
    }

    [Fact]
    public async Task WithNobodyToAsk_RestoresNothing()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var entry = await BackupBySavingAsync(s);
        var before = await File.ReadAllBytesAsync(s.Save.Path);
        s.Vm.ConfirmRequested = null;
        s.Vm.BulkOpStatus = null;

        await s.Vm.RestoreFromBackupAsync(entry);

        Assert.False(string.IsNullOrEmpty(s.Vm.BulkOpStatus));
        Assert.Equal(before, await File.ReadAllBytesAsync(s.Save.Path));
        Assert.DoesNotContain(s.Vm.BackupService.ListBackups(), e => e.IsPreRestore);
    }

    /// <summary>The save it replaced stays recoverable, and the open document with its edits stays usable.</summary>
    [Fact]
    public async Task ADamagedBackup_ReportsTheFailedReloadAndKeepsTheOpenDocument()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var entry = await BackupBySavingAsync(s);
        var good = await File.ReadAllBytesAsync(s.Save.Path);
        await File.WriteAllBytesAsync(Path.Combine(entry.BackupDirectory, SaveBackupService.SaveFileName), [1, 2, 3, 4]);
        var (item, count) = await s.RaiseAStackAsync();
        s.Answer(true);
        s.Vm.BulkOpStatus = null;

        await s.Vm.RestoreFromBackupAsync(entry);

        Assert.False(string.IsNullOrEmpty(s.Vm.BulkOpStatus));
        var pre = Assert.Single(s.Vm.BackupService.ListBackups(), e => e.IsPreRestore);
        Assert.Equal(good, await File.ReadAllBytesAsync(Path.Combine(pre.BackupDirectory, SaveBackupService.SaveFileName)));
        Assert.Equal(s.Save.Path, s.Vm.LoadedPath);
        Assert.False(s.Vm.IsBusy);
        Assert.True(s.Vm.HasUnsavedChanges);

        // The edits can still be written over the damaged file.
        s.Answer(true);
        await s.Vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal((long)count, MainWindowSession.StackOnDisk(s.Save.Path, item));
    }

    [Fact]
    public async Task ABackupWhoseFileIsGone_ReportsItAndChangesNothing()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var entry = await BackupBySavingAsync(s);
        var before = await File.ReadAllBytesAsync(s.Save.Path);
        await s.RaiseAStackAsync();
        File.Delete(Path.Combine(entry.BackupDirectory, SaveBackupService.SaveFileName));
        var replaced = 0;
        s.Vm.DocumentReplaced += () => replaced++;
        s.Answer(true);
        s.Vm.BulkOpStatus = null;

        await s.Vm.RestoreFromBackupAsync(entry);

        Assert.False(string.IsNullOrEmpty(s.Vm.BulkOpStatus));
        Assert.Equal(before, await File.ReadAllBytesAsync(s.Save.Path));
        Assert.Equal(0, replaced);
        Assert.True(s.Vm.HasUnsavedChanges);
    }

    /// <summary>Steam Cloud and the game's slot list go by the write time, so a restored save has its own back.</summary>
    [Fact]
    public async Task ARestoredSave_HasTheWriteTimeItWasBackedUpWith()
    {
        using var s = await MainWindowSession.OpenAsync(game);
        if (s is null) return;
        var entry = await BackupBySavingAsync(s);
        // The game played on since.
        File.SetLastWriteTimeUtc(s.Save.Path, MainWindowSession.Written.AddDays(1));
        s.Answer(true);

        await s.Vm.RestoreFromBackupAsync(entry);

        Assert.Equal(MainWindowSession.Written, File.GetLastWriteTimeUtc(s.Save.Path));
    }

    /// <summary>Platform paths with the save roots a test gives them; settings stay in the scratch folder.</summary>
    private sealed class LauncherPaths(string appDataDir, params (SavePlatform Platform, string Root)[] roots) : IPlatformPaths
    {
        public string LocalAppDataDirectory { get; } = appDataDir;

        public string LogDirectory => Path.Combine(LocalAppDataDirectory, "Logs");

        public IReadOnlyList<DiscoveredSaveRoot> DiscoverSaveRoots() =>
            roots.Select(r => new DiscoveredSaveRoot(r.Platform, r.Root, null)).ToList();

        public SavePlatform ClassifySavePath(string savePath) => SavePlatform.Unknown;

        public string? GameInstallRoot => null;

        public string FallbackSaveRoot => LocalAppDataDirectory;

        public bool LooksLikeGameInstall(string installRoot) => false;
    }
}
