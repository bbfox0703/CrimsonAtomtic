using System.Globalization;
using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// What Save As asks before it writes: a save that failed its integrity
/// check is only re-signed when the user agrees, and an existing target whose
/// backup fails is only overwritten when the user agrees. Also Save As onto
/// the open file, which has to behave like Save.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class SaveAsGateTests(GameDataFixture game)
{
    private static readonly DateTime Written = new(2025, 3, 4, 5, 6, 7, DateTimeKind.Utc);

    /// <summary>Where the save header keeps its HMAC.</summary>
    private const int HmacOffset = 0x2A;

    private sealed class Session(ScratchSave save, NativeSaveLoader loader, MainWindowViewModel vm) : IDisposable
    {
        public ScratchSave Save { get; } = save;

        public NativeSaveLoader Loader { get; } = loader;

        public MainWindowViewModel Vm { get; } = vm;

        /// <summary>A path in another slot folder, where a backup would be taken.</summary>
        public string OtherSlot()
        {
            var dir = Path.Combine(Save.Directory, "user", "slot1");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, SaveBackupService.SaveFileName);
        }

        public List<string> AnswerConfirmations(bool answer)
        {
            var asked = new List<string>();
            Vm.ConfirmRequested = (title, _) =>
            {
                asked.Add(title);
                return Task.FromResult(answer);
            };
            return asked;
        }

        /// <summary>Raise an item's stack count, by the same steps as the user.</summary>
        public async Task<(InventoryItemRecord Item, ulong Count)> EditAsync()
        {
            var item = Loader.ListInventoryItems(out _).First(r => r.StackCount > 0);
            await Vm.NavigateToInventoryItemAsync(item);
            var row = Vm.VisibleFields.First(f => f.Name == SaveSchemaNames.StackCount);
            var count = item.StackCount + 1;
            row.RawText = count.ToString(CultureInfo.InvariantCulture);
            await Vm.CommitFieldEditCommand.ExecuteAsync(row);
            Assert.Null(row.EditError);
            Assert.True(Vm.HasUnsavedChanges);
            return (item, count);
        }

        public static ulong StackOnDisk(string path, InventoryItemRecord item)
        {
            using var fresh = new NativeSaveLoader();
            Assert.True(fresh.Load(path).HmacOk);
            return fresh.ListInventoryItems(out _).Single(r => r.BlockIndex == item.BlockIndex
                && r.InventoryElementIndex == item.InventoryElementIndex
                && r.ItemElementIndex == item.ItemElementIndex).StackCount;
        }

        public void Dispose()
        {
            Loader.Dispose();
            Save.Dispose();
        }
    }

    private async Task<Session?> OpenAsync(bool brokenSignature = false)
    {
        if (game.Localization is not { } localization || TestSaves.Newest() is not { } source)
        {
            return null;
        }
        var save = new ScratchSave(source);
        if (brokenSignature)
        {
            BreakSignature(save.Path);
        }
        File.SetLastWriteTimeUtc(save.Path, Written);
        var loader = new NativeSaveLoader();
        var vm = await LiveEdit.OpenMainAsync(loader, localization, save);
        Assert.Equal(!brokenSignature, vm.Summary!.HmacOk);
        return new Session(save, loader, vm);
    }

    /// <summary>Change the stored HMAC alone; the save's data stays intact and readable.</summary>
    private static void BreakSignature(string path)
    {
        var bytes = File.ReadAllBytes(path);
        bytes[HmacOffset] ^= 0x01;
        File.WriteAllBytes(path, bytes);
    }

    /// <summary>With nobody to ask, the answer is no: a headless host may not re-sign.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnUnverifiedSave_IsNotWrittenWithoutAYes(bool someoneToAsk)
    {
        using var s = await OpenAsync(brokenSignature: true);
        if (s is null) return;
        await s.EditAsync();
        var original = await File.ReadAllBytesAsync(s.Save.Path);
        var target = s.OtherSlot();
        var asked = someoneToAsk ? s.AnswerConfirmations(false) : null;
        var replaced = 0;
        s.Vm.DocumentReplaced += () => replaced++;

        await s.Vm.SaveAsCommand.ExecuteAsync(target);

        if (asked is not null)
        {
            Assert.Single(asked);
        }
        Assert.False(File.Exists(target));
        Assert.Equal(0, replaced);
        Assert.Equal(s.Save.Path, s.Vm.LoadedPath);
        Assert.True(s.Vm.HasUnsavedChanges);
        Assert.Equal(original, await File.ReadAllBytesAsync(s.Save.Path));
    }

    /// <summary>The new file verifies, so the document that moved to it has nothing left to ask about.</summary>
    [Fact]
    public async Task AnUnverifiedSave_IsReSignedOnAYes_AndTheNextSaveAsksNothing()
    {
        using var s = await OpenAsync(brokenSignature: true);
        if (s is null) return;
        var (item, count) = await s.EditAsync();
        var target = s.OtherSlot();
        var asked = s.AnswerConfirmations(true);

        await s.Vm.SaveAsCommand.ExecuteAsync(target);

        Assert.Single(asked);
        Assert.Equal(count, Session.StackOnDisk(target, item));
        Assert.True(s.Vm.Summary!.HmacOk);
        Assert.Equal(target, s.Vm.LoadedPath);

        asked.Clear();
        var (_, again) = await s.EditAsync();
        await s.Vm.SaveCommand.ExecuteAsync(null);
        Assert.Empty(asked);
        Assert.Equal(again, Session.StackOnDisk(target, item));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ATargetWhoseBackupFails_IsOverwrittenOnlyOnAYes(bool writeAnyway)
    {
        using var s = await OpenAsync();
        if (s is null) return;
        var target = s.OtherSlot();
        File.Copy(s.Save.Path, target);
        var displaced = await File.ReadAllBytesAsync(target);
        var (item, count) = await s.EditAsync();
        // A file where the backup tree belongs: no folder can be made in it.
        await File.WriteAllTextAsync(s.Vm.BackupService.BackupRoot, string.Empty);
        var asked = s.AnswerConfirmations(writeAnyway);
        var replaced = 0;
        s.Vm.DocumentReplaced += () => replaced++;

        await s.Vm.SaveAsCommand.ExecuteAsync(target);

        Assert.Single(asked);
        Assert.Equal(writeAnyway ? 1 : 0, replaced);
        Assert.Equal(writeAnyway ? target : s.Save.Path, s.Vm.LoadedPath);
        Assert.Equal(!writeAnyway, s.Vm.HasUnsavedChanges);
        if (writeAnyway)
        {
            Assert.Equal(count, Session.StackOnDisk(target, item));
        }
        else
        {
            Assert.Equal(displaced, await File.ReadAllBytesAsync(target));
        }
    }

    [Fact]
    public async Task OntoTheOpenFile_WritesBacksUpAndKeepsTheWriteTime()
    {
        using var s = await OpenAsync();
        if (s is null) return;
        var original = await File.ReadAllBytesAsync(s.Save.Path);
        var (item, count) = await s.EditAsync();

        await s.Vm.SaveAsCommand.ExecuteAsync(s.Save.Path);

        Assert.Equal(count, Session.StackOnDisk(s.Save.Path, item));
        Assert.Equal(Written, File.GetLastWriteTimeUtc(s.Save.Path));
        Assert.Equal(s.Save.Path, s.Vm.LoadedPath);
        Assert.False(s.Vm.HasUnsavedChanges);
        var backup = Assert.Single(s.Vm.BackupService.ListBackups());
        Assert.Equal(original, await File.ReadAllBytesAsync(
            Path.Combine(backup.BackupDirectory, SaveBackupService.SaveFileName)));
    }
}
