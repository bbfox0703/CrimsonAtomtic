using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// The document's life in <see cref="MainWindowViewModel"/>: open, edit, Save,
/// Save As, restore, and everything that has to leave the edits in memory and
/// marked unsaved. Runs on a scratch copy of a live save whose folder stands
/// in for a game slot.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class SaveLifecycleTests(GameDataFixture game)
{
    private static readonly DateTime Written = new(2025, 3, 4, 5, 6, 7, DateTimeKind.Utc);

    private sealed class Harness(ScratchSave save, NativeSaveLoader native, FaultInjectingLoader loader,
        MainWindowViewModel vm) : IDisposable
    {
        public ScratchSave Save { get; } = save;

        public FaultInjectingLoader Loader { get; } = loader;

        public MainWindowViewModel Vm { get; } = vm;

        public List<string> Asked { get; } = [];

        public void AnswerConfirmations(Func<string, bool> answer) => Vm.ConfirmRequested = (title, _) =>
        {
            Asked.Add(title);
            return Task.FromResult(answer(title));
        };

        /// <summary>Set an inventory item's stack count, by the same steps as the user.</summary>
        public async Task<(InventoryItemRecord Item, ulong Count)> EditAsync(ulong add = 1)
        {
            var item = Loader.ListInventoryItems(out _).First(r => r.StackCount > 0);
            await Vm.NavigateToInventoryItemAsync(item);
            var row = Vm.VisibleFields.First(f => f.Name == SaveSchemaNames.StackCount);
            var count = item.StackCount + add;
            row.RawText = count.ToString(System.Globalization.CultureInfo.InvariantCulture);
            await Vm.CommitFieldEditCommand.ExecuteAsync(row);
            Assert.Null(row.EditError);
            return (item, count);
        }

        /// <summary>The stack count the file at <paramref name="path"/> holds for <paramref name="item"/>.</summary>
        public static ulong StackOnDisk(string path, InventoryItemRecord item)
        {
            using var fresh = new NativeSaveLoader();
            Assert.True(fresh.Load(path).HmacOk);
            return fresh.ListInventoryItems(out _).Single(r => r.BlockIndex == item.BlockIndex
                && r.InventoryElementIndex == item.InventoryElementIndex
                && r.ItemElementIndex == item.ItemElementIndex).StackCount;
        }

        public void AssertUnsaved(int journal = 1)
        {
            Assert.True(Vm.IsDirty);
            Assert.True(Vm.HasUnsavedChanges);
            Assert.Equal(journal, Vm.Journal.Count);
            Assert.True(Vm.SaveCommand.CanExecute(null));
            Assert.StartsWith("*", Vm.WindowTitle, StringComparison.Ordinal);
        }

        public void AssertClean()
        {
            Assert.False(Vm.IsDirty);
            Assert.False(Vm.HasUnsavedChanges);
            Assert.Equal(0, Vm.Journal.Count);
            Assert.False(Vm.SaveCommand.CanExecute(null));
            Assert.DoesNotContain("*", Vm.WindowTitle, StringComparison.Ordinal);
        }

        public string[] Backups() => Directory.Exists(Vm.BackupService.BackupRoot)
            ? Directory.GetFiles(Vm.BackupService.BackupRoot, "*.save", SearchOption.AllDirectories)
            : [];

        public void Dispose()
        {
            native.Dispose();
            Save.Dispose();
        }
    }

    private async Task<Harness?> OpenAsync(Action<ScratchSave>? prepare = null)
    {
        if (game.Localization is not { } localization || LiveSaves.Newest() is not { } live)
        {
            return null;
        }
        var save = new ScratchSave(live);
        prepare?.Invoke(save);
        File.SetLastWriteTimeUtc(save.Path, Written);
        var native = new NativeSaveLoader();
        var loader = new FaultInjectingLoader(native);
        return new Harness(save, native, loader, await LiveEdit.OpenMainAsync(loader, localization, save));
    }

    // ── Open and edit ───────────────────────────────────────────────

    [Fact]
    public async Task Open_IsCleanAndAnEditMakesItUnsaved()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        Assert.True(h.Vm.HasSave);
        Assert.Equal(h.Save.Path, h.Vm.LoadedPath);
        Assert.NotEmpty(h.Vm.VisibleBlocks);
        h.AssertClean();

        await h.EditAsync();

        h.AssertUnsaved();
    }

    /// <summary>An edit made through the loader by a tool window counts without it saying so.</summary>
    [Fact]
    public async Task AnEditOutsideTheMainWindow_IsUnsavedToo()
    {
        using var h = await OpenAsync();
        if (h is null) return;

        LiveEdit.TouchElsewhere(h.Loader, h.Save.Path);

        Assert.True(h.Vm.HasUnsavedChanges);
        Assert.True(h.Vm.SaveCommand.CanExecute(null));
    }

    /// <summary>
    /// A mutation that landed is unsaved even when the block cannot be read
    /// back to show it.
    /// </summary>
    [Fact]
    public async Task AnEditWhoseReReadFails_IsStillUnsaved()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var item = h.Loader.ListInventoryItems(out _).First(r => r.StackCount > 0);
        await h.Vm.NavigateToInventoryItemAsync(item);
        var row = h.Vm.VisibleFields.First(f => f.Name == SaveSchemaNames.StackCount);
        row.RawText = (item.StackCount + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        h.Loader.Fail = c => c.Op == nameof(ISaveLoader.LoadBlockDetails);

        await h.Vm.CommitFieldEditCommand.ExecuteAsync(row);

        Assert.True(h.Loader.Injected > 0);
        h.AssertUnsaved();
        Assert.NotNull(h.Vm.DetailsError);
    }

    /// <summary>
    /// Tool windows hold indices of the old document: opening another one
    /// announces it, and the edits of the old one are gone. Asking first is
    /// the caller's job, off <see cref="MainWindowViewModel.HasUnsavedChanges"/>.
    /// </summary>
    [Fact]
    public async Task OpeningAnotherSave_ReplacesTheDocument()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var (item, _) = await h.EditAsync();
        Assert.True(h.Vm.HasUnsavedChanges);
        var other = Path.Combine(h.Save.SlotDirectory, "other.save");
        File.Copy(h.Save.Path, other);
        var replaced = 0;
        h.Vm.DocumentReplaced += () => replaced++;

        await h.Vm.LoadSaveCommand.ExecuteAsync(other);

        Assert.Equal(1, replaced);
        Assert.Equal(other, h.Vm.LoadedPath);
        Assert.Null(h.Vm.SelectedBlock);
        Assert.False(h.Vm.CanGoBack);
        h.AssertClean();
        Assert.Equal(item.StackCount, Harness.StackOnDisk(h.Save.Path, item));
    }

    [Fact]
    public async Task OpeningAFileThatIsNotASave_KeepsTheOpenDocumentAndItsEdits()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var (item, count) = await h.EditAsync();
        var bad = Path.Combine(h.Save.SlotDirectory, "bad.save");
        File.WriteAllBytes(bad, [1, 2, 3, 4]);
        var replaced = 0;
        h.Vm.DocumentReplaced += () => replaced++;

        await Assert.ThrowsAsync<CrimsonSaveException>(() => h.Vm.LoadSaveCommand.ExecuteAsync(bad));

        Assert.Equal(0, replaced);
        Assert.Equal(h.Save.Path, h.Vm.LoadedPath);
        Assert.False(h.Vm.IsBusy);
        h.AssertUnsaved();
        await h.Vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(count, Harness.StackOnDisk(h.Save.Path, item));
    }

    // ── Save ────────────────────────────────────────────────────────

    /// <summary>
    /// Save writes the edit, keeps the file's own write time (Steam Cloud and
    /// the game's slot list order by it), backs up what it replaced and leaves
    /// the document clean.
    /// </summary>
    [Fact]
    public async Task Save_WritesTheEditKeepsTheWriteTimeAndBacksUp()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var original = await File.ReadAllBytesAsync(h.Save.Path);
        var (item, count) = await h.EditAsync();

        await h.Vm.SaveCommand.ExecuteAsync(null);

        h.AssertClean();
        Assert.Equal(count, Harness.StackOnDisk(h.Save.Path, item));
        Assert.Equal(Written, File.GetLastWriteTimeUtc(h.Save.Path));
        Assert.Equal(original, await File.ReadAllBytesAsync(Assert.Single(h.Backups())));

        // The editor's own write is not taken for someone else's next time.
        var (_, again) = await h.EditAsync(add: 2);
        await h.Vm.SaveCommand.ExecuteAsync(null);
        Assert.Empty(h.Asked);
        h.AssertClean();
        Assert.Equal(again, Harness.StackOnDisk(h.Save.Path, item));
        Assert.Equal(Written, File.GetLastWriteTimeUtc(h.Save.Path));
    }

    [Fact]
    public async Task Save_OfAFileHeldByAnotherProcess_ReportsItAndStaysUnsaved()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var (item, count) = await h.EditAsync();
        var alerts = new List<string>();
        h.Vm.AlertRequested = (title, _) => { alerts.Add(title); return Task.CompletedTask; };

        using (new FileStream(h.Save.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await h.Vm.SaveCommand.ExecuteAsync(null);
        }

        Assert.Single(alerts);
        h.AssertUnsaved();
        Assert.Equal(item.StackCount, Harness.StackOnDisk(h.Save.Path, item));

        // Nothing was lost: the retry writes the edit.
        await h.Vm.SaveCommand.ExecuteAsync(null);
        h.AssertClean();
        Assert.Equal(count, Harness.StackOnDisk(h.Save.Path, item));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Save_OverAFileThatChangedSinceItWasOpened_AsksFirst(bool overwrite)
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var (item, count) = await h.EditAsync();
        File.SetLastWriteTimeUtc(h.Save.Path, Written.AddHours(1));
        h.AnswerConfirmations(_ => overwrite);

        await h.Vm.SaveCommand.ExecuteAsync(null);

        Assert.Single(h.Asked);
        Assert.Equal(overwrite ? count : item.StackCount, Harness.StackOnDisk(h.Save.Path, item));
        if (overwrite)
        {
            h.AssertClean();
        }
        else
        {
            h.AssertUnsaved();
            Assert.Equal(Written.AddHours(1), File.GetLastWriteTimeUtc(h.Save.Path));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Save_WhoseBackupFails_AsksFirst(bool writeAnyway)
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var (item, count) = await h.EditAsync();
        // A file where the backup tree belongs: no folder can be made in it.
        await File.WriteAllTextAsync(h.Vm.BackupService.BackupRoot, string.Empty);
        h.AnswerConfirmations(_ => writeAnyway);

        await h.Vm.SaveCommand.ExecuteAsync(null);

        Assert.Single(h.Asked);
        Assert.Equal(writeAnyway ? count : item.StackCount, Harness.StackOnDisk(h.Save.Path, item));
        Assert.Equal(!writeAnyway, h.Vm.HasUnsavedChanges);
    }

    [Fact]
    public async Task Save_WithNobodyToAsk_DoesNotOverwriteAChangedFile()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var (item, _) = await h.EditAsync();
        File.SetLastWriteTimeUtc(h.Save.Path, Written.AddHours(1));

        await h.Vm.SaveCommand.ExecuteAsync(null);

        h.AssertUnsaved();
        Assert.Equal(item.StackCount, Harness.StackOnDisk(h.Save.Path, item));
    }

    /// <summary>
    /// A length-changing edit is confirmed before the first write and not
    /// again for the same document; declining writes nothing.
    /// </summary>
    [Fact]
    public async Task Save_OfAStructuralEdit_WarnsOncePerDocument()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var original = await File.ReadAllBytesAsync(h.Save.Path);
        async Task Structural()
        {
            var item = h.Loader.ListInventoryItems(out _)[0];
            await h.Vm.NavigateToInventoryItemAsync(item);
            h.Vm.NavigateToDepthCommand.Execute(3);
            await h.Vm.RemoveElementCommand.ExecuteAsync(h.Vm.VisibleElements[0]);
        }
        h.AnswerConfirmations(_ => true);
        await Structural();
        h.AssertUnsaved();

        h.Asked.Clear();
        h.AnswerConfirmations(_ => false);
        await h.Vm.SaveCommand.ExecuteAsync(null);
        Assert.Single(h.Asked);
        h.AssertUnsaved();
        Assert.Equal(original, await File.ReadAllBytesAsync(h.Save.Path));

        h.Asked.Clear();
        h.AnswerConfirmations(_ => true);
        await h.Vm.SaveCommand.ExecuteAsync(null);
        Assert.Single(h.Asked);
        h.AssertClean();

        await Structural();
        h.Asked.Clear();
        await h.Vm.SaveCommand.ExecuteAsync(null);
        Assert.Empty(h.Asked);
        h.AssertClean();
    }

    /// <summary>
    /// A save whose signature does not verify may be damaged, and writing it
    /// re-signs it, so that is asked first.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Save_OfAnUnverifiedSave_AsksBeforeReSigningIt(bool resign)
    {
        using var h = await OpenAsync(BreakSignature);
        if (h is null) return;
        Assert.False(h.Vm.Summary!.HmacOk);
        var original = await File.ReadAllBytesAsync(h.Save.Path);
        var (item, count) = await h.EditAsync();
        h.AnswerConfirmations(_ => resign);

        await h.Vm.SaveCommand.ExecuteAsync(null);

        Assert.Single(h.Asked);
        if (resign)
        {
            Assert.Equal(count, Harness.StackOnDisk(h.Save.Path, item));
            h.AssertClean();
        }
        else
        {
            Assert.Equal(original, await File.ReadAllBytesAsync(h.Save.Path));
            h.AssertUnsaved();
        }
    }

    /// <summary>Flip a byte of the header until the loader still reads the file but not its HMAC.</summary>
    private static void BreakSignature(ScratchSave save)
    {
        var bytes = File.ReadAllBytes(save.Path);
        for (var i = 8; i < Math.Min(128, bytes.Length); i++)
        {
            bytes[i] ^= 0x01;
            File.WriteAllBytes(save.Path, bytes);
            using var probe = new NativeSaveLoader();
            try
            {
                if (!probe.Load(save.Path).HmacOk)
                {
                    return;
                }
            }
            catch (CrimsonSaveException)
            {
                // Not a byte of the signature.
            }
            bytes[i] ^= 0x01;
        }
        Assert.Fail("no header byte breaks the signature alone");
    }

    // ── Save As ─────────────────────────────────────────────────────

    [Fact]
    public async Task SaveAs_MovesTheDocumentToTheNewFile()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var original = await File.ReadAllBytesAsync(h.Save.Path);
        var (item, count) = await h.EditAsync();
        var target = Path.Combine(h.Save.Directory, "user", "slot1", "save.save");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var replaced = 0;
        h.Vm.DocumentReplaced += () => replaced++;

        await h.Vm.SaveAsCommand.ExecuteAsync(target);

        Assert.Equal(1, replaced);
        Assert.Equal(target, h.Vm.LoadedPath);
        h.AssertClean();
        Assert.Equal(original, await File.ReadAllBytesAsync(h.Save.Path));
        Assert.Equal(count, Harness.StackOnDisk(target, item));
        Assert.Equal(Written, File.GetLastWriteTimeUtc(target));

        // The next Save goes to the new file and keeps its time.
        var (_, again) = await h.EditAsync(add: 3);
        await h.Vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(again, Harness.StackOnDisk(target, item));
        Assert.Equal(Written, File.GetLastWriteTimeUtc(target));
        Assert.Equal(original, await File.ReadAllBytesAsync(h.Save.Path));
    }

    [Fact]
    public async Task SaveAs_OverAnExistingSave_BacksItUp()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        await h.EditAsync();
        var target = Path.Combine(h.Save.Directory, "user", "slot1", "save.save");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(h.Save.Path, target);
        var displaced = await File.ReadAllBytesAsync(target);

        await h.Vm.SaveAsCommand.ExecuteAsync(target);

        Assert.Equal(displaced, await File.ReadAllBytesAsync(Assert.Single(h.Backups())));
    }

    [Fact]
    public async Task SaveAs_ThatCannotWrite_KeepsTheOpenDocumentAndItsEdits()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var (item, count) = await h.EditAsync();
        var replaced = 0;
        h.Vm.DocumentReplaced += () => replaced++;

        await h.Vm.SaveAsCommand.ExecuteAsync(Path.Combine(h.Save.Directory, "no such folder", "save.save"));

        Assert.Equal(0, replaced);
        Assert.Equal(h.Save.Path, h.Vm.LoadedPath);
        h.AssertUnsaved();
        await h.Vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(count, Harness.StackOnDisk(h.Save.Path, item));
    }

    /// <summary>The write succeeded but the file could not be reopened: the document stays where it was.</summary>
    [Fact]
    public async Task SaveAs_ThatCannotReopenTheFile_SaysSoAndKeepsTheDocument()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        await h.EditAsync();
        var target = Path.Combine(h.Save.Directory, "copy.save");
        var alerts = 0;
        h.Vm.AlertRequested = (_, _) => { alerts++; return Task.CompletedTask; };
        h.Loader.Fail = c => c.Op == nameof(ISaveLoader.Load);

        await h.Vm.SaveAsCommand.ExecuteAsync(target);

        Assert.Equal(1, alerts);
        Assert.True(File.Exists(target));
        Assert.Equal(h.Save.Path, h.Vm.LoadedPath);
        h.AssertUnsaved();
    }

    // ── Restore ─────────────────────────────────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Restore_PutsTheBackupBackWhenConfirmed(bool confirm)
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var (item, count) = await h.EditAsync();
        await h.Vm.SaveCommand.ExecuteAsync(null);
        var backup = Assert.Single(h.Vm.BackupService.ListBackups());
        h.AnswerConfirmations(_ => confirm);
        var replaced = 0;
        h.Vm.DocumentReplaced += () => replaced++;

        await h.Vm.RestoreFromBackupAsync(backup);

        Assert.Single(h.Asked);
        Assert.Equal(confirm ? item.StackCount : count, Harness.StackOnDisk(h.Save.Path, item));
        Assert.Equal(confirm ? 1 : 0, replaced);
        h.AssertClean();
    }
}
