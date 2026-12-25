using CrimsonAtomtic.Core;
using CrimsonAtomtic.Ui.Services;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// <see cref="SaveBackupService.Restore"/> either puts the whole backup in
/// place or leaves the slot as it was, and what it replaced can itself be
/// restored.
/// </summary>
public sealed class RestoreRollbackTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("crimson-restore-test-").FullName;
    private readonly string _slot;
    private readonly string _save;
    private readonly string _lobby;
    private readonly SaveBackupService _service;

    public RestoreRollbackTests()
    {
        _slot = Path.Combine(_root, "game", "102190433", "slot0");
        Directory.CreateDirectory(_slot);
        _save = Path.Combine(_slot, SaveBackupService.SaveFileName);
        _lobby = Path.Combine(_slot, SaveBackupService.LobbyFileName);
        _service = new SaveBackupService(new ScratchPlatformPaths(Path.Combine(_root, "appdata")));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>A backup of 0x11 / 0x12, with the slot moved on to 0x22 / 0x33 since.</summary>
    private BackupEntry BackupThenPlayOn()
    {
        File.WriteAllBytes(_save, [0x11]);
        File.WriteAllBytes(_lobby, [0x12]);
        var entry = _service.BackupBeforeWrite(_save).Entry!;
        Assert.Equal(["save.save", "lobby.save"], entry.FileNames);
        File.WriteAllBytes(_save, [0x22]);
        File.WriteAllBytes(_lobby, [0x33]);
        return entry;
    }

    private void AssertSlotUntouched()
    {
        Assert.Equal([0x22], File.ReadAllBytes(_save));
        Assert.Equal([0x33], File.ReadAllBytes(_lobby));
        Assert.Equal(["lobby.save", "save.save"], Directory.GetFiles(_slot).Select(Path.GetFileName).Order());
        Assert.DoesNotContain(_service.ListBackups(), e => e.IsPreRestore);
    }

    /// <summary>
    /// The second file missing is the case that could mix the pair: the first
    /// one is already in place when the copy fails.
    /// </summary>
    [Theory]
    [InlineData(SaveBackupService.SaveFileName)]
    [InlineData(SaveBackupService.LobbyFileName)]
    public void ABackupWithAFileMissing_LeavesTheSlotAsItWas(string missing)
    {
        var entry = BackupThenPlayOn();
        File.Delete(Path.Combine(entry.BackupDirectory, missing));

        Assert.ThrowsAny<IOException>(() => _service.Restore(entry, _slot));

        AssertSlotUntouched();
    }

    /// <summary>With nothing to put back over it, a file already restored has to be deleted.</summary>
    [Fact]
    public void AFailedRestoreIntoAnEmptySlot_LeavesItEmpty()
    {
        var entry = BackupThenPlayOn();
        File.Delete(_save);
        File.Delete(_lobby);
        File.Delete(Path.Combine(entry.BackupDirectory, SaveBackupService.LobbyFileName));

        Assert.ThrowsAny<IOException>(() => _service.Restore(entry, _slot));

        Assert.Empty(Directory.GetFiles(_slot));
    }

    /// <summary>The save is moved out before the lobby turns out to be held, as it is while the game runs.</summary>
    [Fact]
    public void ASlotFileHeldByAnotherProcess_LeavesTheSlotAsItWas()
    {
        // Only Windows refuses to move a file another handle holds open.
        if (!OperatingSystem.IsWindows()) return;
        var entry = BackupThenPlayOn();

        using (new FileStream(_lobby, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => _service.Restore(entry, _slot));
        }

        AssertSlotUntouched();
    }

    [Fact]
    public void ARestoreCanBeUndoneFromItsOwnSnapshot()
    {
        var entry = BackupThenPlayOn();
        _service.Restore(entry, _slot);
        Assert.Equal([0x11], File.ReadAllBytes(_save));
        var pre = Assert.Single(_service.ListBackups(), e => e.IsPreRestore);

        // The snapshot records where it came from, so it needs no launcher root.
        _service.Restore(pre, SaveBackupService.RestoreDirectory(pre, platformSaveRoot: null)!);

        Assert.Equal([0x22], File.ReadAllBytes(_save));
        Assert.Equal([0x33], File.ReadAllBytes(_lobby));
        var second = Assert.Single(_service.ListBackups(),
            e => e.IsPreRestore && e.BackupDirectory != pre.BackupDirectory);
        Assert.Equal([0x11], File.ReadAllBytes(Path.Combine(second.BackupDirectory, "save.save")));
        Assert.Equal([0x12], File.ReadAllBytes(Path.Combine(second.BackupDirectory, "lobby.save")));
        // The snapshot is copied from, not used up.
        Assert.Equal([0x22], File.ReadAllBytes(Path.Combine(pre.BackupDirectory, "save.save")));
    }

    [Fact]
    public void ASaveUnderItsOwnName_IsTheOneReturned()
    {
        var edited = Path.Combine(_slot, "save.edited.save");
        File.WriteAllBytes(edited, [0x11]);
        File.WriteAllBytes(_lobby, [0x12]);
        _service.BackupBeforeWrite(edited);
        File.WriteAllBytes(edited, [0x22]);

        var restored = _service.Restore(Assert.Single(_service.ListBackups()), _slot);

        Assert.Equal(edited, restored);
        Assert.Equal([0x11], File.ReadAllBytes(edited));
    }

    [Fact]
    public void AFullHistory_LosesNothingToARestore()
    {
        for (var i = 0; i < SaveBackupService.MaxVersionsPerSlot; i++)
        {
            File.WriteAllBytes(_save, [(byte)i]);
            Assert.True(_service.BackupBeforeWrite(_save).IsSuccess);
        }
        var history = _service.ListBackups();
        Assert.Equal(SaveBackupService.MaxVersionsPerSlot, history.Count);

        _service.Restore(history[^1], _slot);

        var after = _service.ListBackups();
        Assert.Single(after, e => e.IsPreRestore);
        Assert.Equal(history.Select(e => e.BackupDirectory),
            after.Where(e => !e.IsPreRestore).Select(e => e.BackupDirectory));
        Assert.All(history, e => Assert.True(File.Exists(Path.Combine(e.BackupDirectory, "save.save"))));
    }
}
