using CrimsonAtomtic.Core;
using CrimsonAtomtic.Ui.Services;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// What a backup leaves on disk when it cannot be finished, when it follows
/// another within the same second, and when only the companion lobby file
/// differs from the newest one. A wrong answer here costs the user the copy
/// they expect to restore.
/// </summary>
public sealed class BackupWriteTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("crimson-backup-write-").FullName;
    private readonly SaveBackupService _service;
    private readonly string _slot;

    public BackupWriteTests()
    {
        _service = new SaveBackupService(new ScratchPlatformPaths(Path.Combine(_root, "appdata")));
        _slot = Path.Combine(_root, "game", "user1", "slot0");
        Directory.CreateDirectory(_slot);
        File.WriteAllBytes(SavePath, [1, 1, 1]);
        File.WriteAllBytes(LobbyPath, [9, 9]);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string SavePath => Path.Combine(_slot, SaveBackupService.SaveFileName);

    private string LobbyPath => Path.Combine(_slot, SaveBackupService.LobbyFileName);

    private static byte[] Backed(BackupEntry entry, string name) =>
        File.ReadAllBytes(Path.Combine(entry.BackupDirectory, name));

    private BackupEntry BackUp()
    {
        var outcome = _service.BackupBeforeWrite(SavePath);
        Assert.Equal(BackupOutcomeKind.Ok, outcome.Kind);
        return outcome.Entry!;
    }

    /// <summary>
    /// A half-copied folder would be offered for restore and would count as
    /// the newest backup, so a failure in the middle removes it.
    /// </summary>
    [Fact]
    public void AFailureAfterTheFirstFile_IsReportedAndLeavesOnlyTheEarlierBackup()
    {
        // Only Windows enforces the share mode that makes the second copy fail.
        if (!OperatingSystem.IsWindows()) return;
        var first = BackUp();
        File.WriteAllBytes(SavePath, [2, 2, 2]);

        BackupOutcome outcome;
        using (new FileStream(LobbyPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            outcome = _service.BackupBeforeWrite(SavePath);
        }

        Assert.Equal(BackupOutcomeKind.Failed, outcome.Kind);
        Assert.Null(outcome.Entry);
        Assert.Equal([first.BackupDirectory], Directory.GetDirectories(Path.GetDirectoryName(first.BackupDirectory)!));
        Assert.Equal([1, 1, 1], Backed(first, SaveBackupService.SaveFileName));
        Assert.Equal([9, 9], Backed(first, SaveBackupService.LobbyFileName));
    }

    /// <summary>Folder names have a resolution of one second; two quick Saves still get one each.</summary>
    [Fact]
    public void BackupsInImmediateSuccession_EachKeepTheirOwnFolderAndBytes()
    {
        var entries = new List<BackupEntry>();
        for (byte n = 1; n <= 3; n++)
        {
            File.WriteAllBytes(SavePath, [n]);
            entries.Add(BackUp());
        }

        Assert.Equal(3, entries.Select(e => e.BackupDirectory).Distinct().Count());
        Assert.Equal([[1], [2], [3]], entries.Select(e => Backed(e, SaveBackupService.SaveFileName)));
        // The restore list orders by the time in the name, so it has to follow the order written.
        Assert.Equal(entries.Select(e => e.BackupDirectory).Reverse(),
            _service.ListBackups().Select(e => e.BackupDirectory));
    }

    [Fact]
    public void AChangeInTheLobbyFileAlone_IsBackedUp()
    {
        BackUp();
        File.WriteAllBytes(LobbyPath, [8, 8]);

        var second = BackUp();

        Assert.Equal([8, 8], Backed(second, SaveBackupService.LobbyFileName));
        Assert.Equal(2, _service.ListBackups().Count);
    }

    /// <summary>A slot without a lobby file is another state than the same save with one.</summary>
    [Fact]
    public void ALobbyFileThatIsGone_MakesADifferentBackup()
    {
        BackUp();
        File.Delete(LobbyPath);

        Assert.Equal([SaveBackupService.SaveFileName], BackUp().FileNames);
    }

    /// <summary>
    /// Folders of the layout without a launcher level are the user's to
    /// delete, however many there are for the slot being backed up.
    /// </summary>
    [Fact]
    public void Retention_LeavesTheLegacyLayoutAlone()
    {
        var legacy = Enumerable.Range(1, SaveBackupService.MaxVersionsPerSlot + 1)
            .Select(day => Path.Combine(_service.BackupRoot, "user1", "slot0", $"2020-01-{day:00}_03-04-05"))
            .ToList();
        foreach (var dir in legacy)
        {
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, SaveBackupService.SaveFileName), [7]);
        }

        // Enough new backups that the slot's own retention has something to delete.
        for (byte n = 0; n <= SaveBackupService.MaxVersionsPerSlot; n++)
        {
            File.WriteAllBytes(SavePath, [n]);
            BackUp();
        }

        var listed = _service.ListBackups();
        Assert.Equal(SaveBackupService.MaxVersionsPerSlot, listed.Count(e => e.Platform == SavePlatform.Unknown));
        Assert.Equal(legacy, listed.Where(e => e.Platform == SavePlatform.Steam).Select(e => e.BackupDirectory).Reverse());
    }
}
