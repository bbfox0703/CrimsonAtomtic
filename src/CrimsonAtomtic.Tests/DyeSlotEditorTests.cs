using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// The per-item dye editor's writes (<see cref="DyeSlotEditorViewModel"/>) on
/// a copy of a test save: what Apply, Add and Remove put in the save body,
/// what a failed batch leaves, and the refusal once the save changed
/// elsewhere. Each Apply and Add runs as one deferred batch.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class DyeSlotEditorTests(GameDataFixture game)
{
    private sealed class Harness(ScratchSave save, NativeSaveLoader native, FaultInjectingLoader loader,
        DyeEditorItemRow row, DyeSlotEditorViewModel vm, ChangeJournal journal) : IDisposable
    {
        public ScratchSave Save { get; } = save;

        public FaultInjectingLoader Loader { get; } = loader;

        public DyeEditorItemRow Row { get; } = row;

        public DyeSlotEditorViewModel Vm { get; } = vm;

        public ChangeJournal Journal { get; } = journal;

        public BlockDetails Item() => LiveEdit.Walk(Loader, Save.Path, Row.BlockIndex, Row.BuildPathToItem());

        /// <summary>The item's dye list as the loader holds it now.</summary>
        public DecodedFieldRow DyeList() => DyeListOf(Loader, Save.Path, Row);

        public IReadOnlyList<BlockDetails> Elements() => DyeList().Elements ?? [];

        /// <summary>The item's dye list after a write to disk and a fresh load.</summary>
        public IReadOnlyList<BlockDetails> ElementsOnDisk()
        {
            var (fresh, _) = LiveEdit.WriteAndReload(Loader, Save);
            using (fresh)
            {
                return DyeListOf(fresh, Save.Path, Row).Elements ?? [];
            }
        }

        public void Dispose()
        {
            native.Dispose();
            Save.Dispose();
        }
    }

    private static DecodedFieldRow DyeListOf(ISaveLoader loader, string path, DyeEditorItemRow row) =>
        LiveEdit.Field(LiveEdit.Walk(loader, path, row.BlockIndex, row.BuildPathToItem()), SaveSchemaNames.ItemDyeDataList);

    /// <summary>
    /// The first dyed item, over the test saves newest first, whose editor
    /// satisfies <paramref name="wanted"/>; null when there is none (or no
    /// install), and the caller skips.
    /// </summary>
    private async Task<Harness?> FindAsync(
        Func<DyeSlotEditorViewModel, IReadOnlyList<BlockDetails>, DyeEditorItemRow, bool> wanted)
    {
        if (game.Localization is not { } localization)
        {
            return null;
        }
        foreach (var live in TestSaves.All())
        {
            var save = new ScratchSave(live);
            var native = new NativeSaveLoader();
            native.Load(save.Path);
            var loader = new FaultInjectingLoader(native);
            var master = new DyeEditorViewModel(loader, localization, new ChangeJournal(), save.Path);
            await master.RefreshAsync();
            foreach (var row in master.Items.Where(r => r.CanEditDye))
            {
                var journal = new ChangeJournal();
                var vm = new DyeSlotEditorViewModel(loader, localization, journal, save.Path, row);
                if (wanted(vm, DyeListOf(loader, save.Path, row).Elements ?? [], row))
                {
                    return new Harness(save, native, loader, row, vm, journal);
                }
            }
            native.Dispose();
            save.Dispose();
        }
        return null;
    }

    /// <summary>A slot the game coloured: RGB and alpha present, grime absent.</summary>
    private static bool IsGameColoured(BlockDetails e) =>
        LiveEdit.Field(e, SaveSchemaNames.DyeColorR).Present
        && LiveEdit.Field(e, SaveSchemaNames.DyeColorG).Present
        && LiveEdit.Field(e, SaveSchemaNames.DyeColorB).Present
        && LiveEdit.Field(e, SaveSchemaNames.DyeColorA).Present
        && !LiveEdit.Field(e, SaveSchemaNames.GrimeOpacity).Present;

    private Task<Harness?> FindColouredAsync() =>
        FindAsync((vm, elements, _) => vm.Slots.Count > 0 && IsGameColoured(elements[0]));

    private Task<Harness?> FindAddableAsync() =>
        FindAsync((vm, elements, _) => vm.HasAddableSlots && vm.Slots.Count > 0 && IsGameColoured(elements[0]));

    private static byte Other(byte value) => (byte)(value ^ 0x55);

    // ── Apply ───────────────────────────────────────────────────────

    [Fact]
    public async Task Apply_WritesTheEditedChannelAndNothingElse()
    {
        using var h = await FindColouredAsync();
        if (h is null) return;
        var before = h.Elements();
        var row = h.Vm.Slots[0];
        var red = row.R = Other(row.R);

        await row.ApplyCommand.ExecuteAsync(null);

        Assert.Equal("Applied: R.", row.LastError);
        Assert.Equal(1, h.Loader.Count(nameof(ISaveLoader.RunDeferred)));
        Assert.True(h.Vm.IsDirty);
        Assert.Equal(1, h.Journal.Count);

        var after = h.ElementsOnDisk();
        Assert.Equal(before.Count, after.Count);
        Assert.Equal([SaveSchemaNames.DyeColorR], LiveEdit.ChangedFields(before[0], after[0]));
        Assert.Equal(red, LiveEdit.Scalar(after[0], SaveSchemaNames.DyeColorR));
        // Absent grime is a state of its own; an edit of the colour keeps it.
        Assert.False(LiveEdit.Field(after[0], SaveSchemaNames.GrimeOpacity).Present);
        for (var i = 1; i < before.Count; i++)
        {
            Assert.Equal(LiveEdit.Dump(before[i]), LiveEdit.Dump(after[i]));
        }
    }

    [Fact]
    public async Task Apply_PromotesAnAbsentFieldAndTheNextApplyOverwritesIt()
    {
        using var h = await FindColouredAsync();
        if (h is null) return;
        var row = h.Vm.Slots[0];

        row.Grime = 40;
        await row.ApplyCommand.ExecuteAsync(null);
        Assert.Equal("Applied: Grime.", row.LastError);
        Assert.Equal(40, LiveEdit.Scalar(h.Elements()[0], SaveSchemaNames.GrimeOpacity));
        Assert.Equal(0, h.Loader.Count(nameof(ISaveLoader.SetScalarField)));

        // The field is present now, so the second Apply writes it in place.
        row.Grime = -3;
        await row.ApplyCommand.ExecuteAsync(null);
        Assert.Equal("Applied: Grime.", row.LastError);
        Assert.Equal(1, h.Loader.Count(nameof(ISaveLoader.SetScalarField)));
        Assert.Equal(-3, LiveEdit.Scalar(h.ElementsOnDisk()[0], SaveSchemaNames.GrimeOpacity));
    }

    [Fact]
    public async Task Apply_BackToTheOriginalValue_IsWrittenAndThenThereIsNothingLeft()
    {
        using var h = await FindColouredAsync();
        if (h is null) return;
        var row = h.Vm.Slots[0];
        var original = row.R;

        row.R = Other(original);
        await row.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(Other(original), LiveEdit.Scalar(h.Elements()[0], SaveSchemaNames.DyeColorR));

        row.R = original;
        await row.ApplyCommand.ExecuteAsync(null);
        Assert.Equal("Applied: R.", row.LastError);
        Assert.Equal(original, LiveEdit.Scalar(h.ElementsOnDisk()[0], SaveSchemaNames.DyeColorR));
        Assert.Equal(2, h.Journal.Count);

        var version = h.Loader.GetMutationVersion();
        await row.ApplyCommand.ExecuteAsync(null);
        Assert.Equal("No pending changes.", row.LastError);
        Assert.Equal(version, h.Loader.GetMutationVersion());
        Assert.Equal(2, h.Journal.Count);
    }

    /// <summary>
    /// A colour on a slot whose fields are all absent gets alpha 255, the
    /// value every colour the game writes carries; the untouched fields stay
    /// absent and the picked theme and material are promoted.
    /// </summary>
    [Fact]
    public async Task Apply_OnABlankSlot_PromotesTheColourWithOpaqueAlpha()
    {
        using var h = await FindAddableAsync();
        if (h is null) return;
        await h.Vm.AddSlotCommand.ExecuteAsync(null);
        var row = h.Vm.Slots[^1];
        var theme = h.Vm.ColorGroupOptions[^1];
        var material = h.Vm.MaterialOptions[^1];
        row.R = 12;
        row.G = 34;
        row.SelectedColorGroup = theme;
        row.SelectedMaterial = material;

        await row.ApplyCommand.ExecuteAsync(null);

        Assert.Equal("Applied: R, G, A, ColorGroup, Material.", row.LastError);
        var e = h.ElementsOnDisk()[^1];
        Assert.Equal(12, LiveEdit.Scalar(e, SaveSchemaNames.DyeColorR));
        Assert.Equal(34, LiveEdit.Scalar(e, SaveSchemaNames.DyeColorG));
        Assert.False(LiveEdit.Field(e, SaveSchemaNames.DyeColorB).Present);
        Assert.Equal(255, LiveEdit.Scalar(e, SaveSchemaNames.DyeColorA));
        Assert.False(LiveEdit.Field(e, SaveSchemaNames.GrimeOpacity).Present);
        Assert.Equal(theme.Key, LiveEdit.Scalar(e, SaveSchemaNames.DyeColorGroupInfoKey));
        Assert.Equal(material.Key, LiveEdit.Scalar(e, SaveSchemaNames.TexturePalleteKey));
    }

    /// <summary>
    /// A batch that fails at its second write keeps nothing of the first, and
    /// the row can be applied again: the failure is not taken for another
    /// window's edit.
    /// </summary>
    [Fact]
    public async Task Apply_ThatFailsHalfway_WritesNothingAndCanBeRetried()
    {
        using var h = await FindColouredAsync();
        if (h is null) return;
        var before = LiveEdit.Dump(h.Elements()[0]);
        var row = h.Vm.Slots[0];
        var red = row.R = Other(row.R);
        var green = row.G = Other(row.G);
        h.Loader.Fail = c => c.Op == nameof(ISaveLoader.SetScalarField) && c.Ordinal == 2;

        await row.ApplyCommand.ExecuteAsync(null);

        Assert.Equal(1, h.Loader.Injected);
        Assert.Contains("nothing applied", row.LastError, StringComparison.Ordinal);
        Assert.Equal(before, LiveEdit.Dump(h.Elements()[0]));
        Assert.False(h.Vm.IsDirty);
        Assert.Equal(0, h.Journal.Count);

        await row.ApplyCommand.ExecuteAsync(null);
        Assert.Equal("Applied: R, G.", row.LastError);
        Assert.Equal(red, LiveEdit.Scalar(h.Elements()[0], SaveSchemaNames.DyeColorR));
        Assert.Equal(green, LiveEdit.Scalar(h.Elements()[0], SaveSchemaNames.DyeColorG));
    }

    [Fact]
    public async Task Apply_WhoseCommitFails_WritesNothingAndCanBeRetried()
    {
        using var h = await FindColouredAsync();
        if (h is null) return;
        var before = LiveEdit.Dump(h.Elements()[0]);
        var row = h.Vm.Slots[0];
        var red = row.R = Other(row.R);
        h.Loader.ErrorCode = CrimsonErrorCode.MutationInvalid;
        h.Loader.Fail = c => c.Op == FaultInjectingLoader.Commit && c.Ordinal == 1;

        await row.ApplyCommand.ExecuteAsync(null);

        Assert.Equal(1, h.Loader.Injected);
        Assert.Contains("nothing applied", row.LastError, StringComparison.Ordinal);
        Assert.Equal(before, LiveEdit.Dump(h.Elements()[0]));
        Assert.False(h.Vm.IsDirty);
        Assert.Equal(0, h.Journal.Count);

        await row.ApplyCommand.ExecuteAsync(null);
        Assert.Equal("Applied: R.", row.LastError);
        Assert.Equal(red, LiveEdit.Scalar(h.Elements()[0], SaveSchemaNames.DyeColorR));
    }

    // ── The stale snapshot ──────────────────────────────────────────

    [Fact]
    public async Task EveryWriteIsRefusedOnceTheSaveChangedElsewhere()
    {
        using var h = await FindAddableAsync();
        if (h is null) return;
        var before = LiveEdit.Dump(h.Item());
        var row = h.Vm.Slots[0];
        row.R = Other(row.R);
        LiveEdit.TouchElsewhere(h.Loader, h.Save.Path);
        var version = h.Loader.GetMutationVersion();

        await row.ApplyCommand.ExecuteAsync(null);
        Assert.Contains("another window", row.LastError, StringComparison.Ordinal);
        Assert.Equal(version, h.Loader.GetMutationVersion());
        await h.Vm.AddSlotCommand.ExecuteAsync(null);
        Assert.Equal(version, h.Loader.GetMutationVersion());
        await row.RemoveCommand.ExecuteAsync(null);
        Assert.Equal(version, h.Loader.GetMutationVersion());

        Assert.Equal(before, LiveEdit.Dump(h.Item()));
        Assert.False(h.Vm.IsDirty);
        Assert.Equal(0, h.Journal.Count);
        Assert.Contains("another window", h.Vm.StatusMessage, StringComparison.Ordinal);
    }

    /// <summary>
    /// The reason for the refusal: an item cloned in front of the edited one
    /// moves it, and a write through the old index would dye its neighbour.
    /// </summary>
    [Fact]
    public async Task Apply_AfterAnItemWasInsertedInFront_DoesNotDyeTheNeighbour()
    {
        using var h = await FindAsync((vm, elements, row) => vm.Slots.Count > 0 && IsGameColoured(elements[0])
            && row.BagLabel.Length > 0 && row.SecondStepElementIndex > 0);
        if (h is null) return;
        var list = new[] { new PathStep(h.Row.FirstStepFieldIndex, h.Row.FirstStepElementIndex) };
        h.Loader.ListCloneElement(h.Row.BlockIndex, list, (int)h.Row.SecondStepFieldIndex,
            sourceIndex: 0, destinationIndex: 0);
        var block = LiveEdit.Dump(h.Loader.LoadBlockDetails(h.Save.Path, h.Row.BlockIndex));
        var row = h.Vm.Slots[0];
        row.R = Other(row.R);

        await row.ApplyCommand.ExecuteAsync(null);

        Assert.Contains("another window", row.LastError, StringComparison.Ordinal);
        Assert.Equal(block, LiveEdit.Dump(h.Loader.LoadBlockDetails(h.Save.Path, h.Row.BlockIndex)));
    }

    [Fact]
    public async Task TheEditorsOwnWritesDoNotMakeItStale()
    {
        using var h = await FindAddableAsync();
        if (h is null) return;
        var count = h.Vm.Slots.Count;

        await h.Vm.AddSlotCommand.ExecuteAsync(null);
        Assert.Equal(count + 1, h.Vm.Slots.Count);
        h.Vm.Slots[0].R = Other(h.Vm.Slots[0].R);
        await h.Vm.Slots[0].ApplyCommand.ExecuteAsync(null);
        Assert.Equal("Applied: R.", h.Vm.Slots[0].LastError);
        await h.Vm.Slots[^1].RemoveCommand.ExecuteAsync(null);

        Assert.Equal(count, h.Vm.Slots.Count);
        Assert.Equal(count, h.Elements().Count);
        Assert.Equal(3, h.Journal.Count);
    }

    /// <summary>The master list goes stale the same way, so it re-scans before acting on a row.</summary>
    [Fact]
    public async Task MasterList_IsStaleAfterAnEditUntilItRefreshes()
    {
        using var h = await FindColouredAsync();
        if (h is null) return;
        var master = new DyeEditorViewModel(h.Loader, game.Localization!, new ChangeJournal(), h.Save.Path);
        await master.RefreshAsync();
        Assert.False(master.IsStale);

        LiveEdit.TouchElsewhere(h.Loader, h.Save.Path);
        Assert.True(master.IsStale);

        await master.RefreshAsync();
        Assert.False(master.IsStale);
    }

    // ── Add and Remove ──────────────────────────────────────────────

    [Fact]
    public async Task AddSlot_AppendsABlankElementForThePickedSlot()
    {
        using var h = await FindAsync((vm, elements, _) =>
            vm.AddableSlots.Any(s => s.SlotIndex > 0) && elements.Count > 0 && IsGameColoured(elements[0]));
        if (h is null) return;
        var before = h.Elements();
        var pick = h.Vm.AddableSlots.Last(s => s.SlotIndex > 0);
        h.Vm.SelectedAddSlot = pick;

        await h.Vm.AddSlotCommand.ExecuteAsync(null);

        Assert.True(h.Vm.IsDirty);
        Assert.Equal(1, h.Journal.Count);
        Assert.Equal(before.Count + 1, h.Vm.Slots.Count);
        Assert.DoesNotContain(h.Vm.AddableSlots, s => s.SlotIndex == pick.SlotIndex);

        var after = h.ElementsOnDisk();
        Assert.Equal(before.Select(LiveEdit.Dump), after.Take(before.Count).Select(LiveEdit.Dump));
        Assert.Equal(before.Count + 1, after.Count);
        Assert.Equal(pick.SlotIndex, LiveEdit.Scalar(after[^1], SaveSchemaNames.DyeSlotNo));
        Assert.All(after[^1].Fields.Where(f => f.Name != SaveSchemaNames.DyeSlotNo),
            f => Assert.False(f.Present, $"{f.Name} was copied from element 0"));
    }

    /// <summary>
    /// Removing every slot leaves the list absent, as on an undyed item, and
    /// adding slot 0 brings back one element with no <c>_dyeSlotNo</c>, which
    /// is how the game stores slot 0.
    /// </summary>
    [Fact]
    public async Task RemoveAll_ThenAddSlotZero_RebuildsTheListFromNothing()
    {
        using var h = await FindAsync((_, elements, row) => elements.Count > 1
            && game.Localization!.LookupDyeSlotNumbers(row.ItemKey)?.Contains(0) == true);
        if (h is null) return;
        while (h.Vm.Slots.Count > 0)
        {
            await h.Vm.Slots[0].RemoveCommand.ExecuteAsync(null);
            Assert.Equal(h.Vm.Slots.Count, h.Elements().Count);
        }
        Assert.False(h.DyeList().Present);

        h.Vm.SelectedAddSlot = h.Vm.AddableSlots.Single(s => s.SlotIndex == 0);
        await h.Vm.AddSlotCommand.ExecuteAsync(null);

        var e = Assert.Single(h.ElementsOnDisk());
        Assert.All(e.Fields, f => Assert.False(f.Present, $"{f.Name} should be absent on a blank slot 0"));
        Assert.DoesNotContain(h.Vm.AddableSlots, s => s.SlotIndex == 0);

        // The rebuilt slot takes a colour like any other.
        h.Vm.Slots[0].B = 9;
        await h.Vm.Slots[0].ApplyCommand.ExecuteAsync(null);
        e = Assert.Single(h.ElementsOnDisk());
        Assert.Equal(9, LiveEdit.Scalar(e, SaveSchemaNames.DyeColorB));
        Assert.Equal(255, LiveEdit.Scalar(e, SaveSchemaNames.DyeColorA));
    }

    /// <summary>
    /// Slot 0 added beside other slots: the clone source carries a slot
    /// number, which has to be cleared rather than set to 0.
    /// </summary>
    [Fact]
    public async Task AddSlotZero_ClonedFromANumberedSlot_HasNoSlotNumber()
    {
        using var h = await FindAsync((_, elements, row) => elements.Count > 1
            && elements.Any(e => LiveEdit.Field(e, SaveSchemaNames.DyeSlotNo).Present)
            && game.Localization!.LookupDyeSlotNumbers(row.ItemKey)?.Contains(0) == true);
        if (h is null) return;
        for (var i = h.Vm.Slots.Count - 1; i >= 0; i--)
        {
            if (h.Vm.Slots[i].SlotNo <= 0)
            {
                await h.Vm.Slots[i].RemoveCommand.ExecuteAsync(null);
            }
        }
        Assert.True(LiveEdit.Field(h.Elements()[0], SaveSchemaNames.DyeSlotNo).Present);

        h.Vm.SelectedAddSlot = h.Vm.AddableSlots.Single(s => s.SlotIndex == 0);
        await h.Vm.AddSlotCommand.ExecuteAsync(null);

        Assert.False(LiveEdit.Field(h.ElementsOnDisk()[^1], SaveSchemaNames.DyeSlotNo).Present);
    }

    [Fact]
    public async Task Remove_TakesTheRowItWasPressedOn()
    {
        using var h = await FindAsync((vm, _, _) => vm.Slots.Count > 2);
        if (h is null) return;
        var before = h.Elements();

        await h.Vm.Slots[1].RemoveCommand.ExecuteAsync(null);

        var after = h.ElementsOnDisk();
        Assert.Equal(before.Where((_, i) => i != 1).Select(LiveEdit.Dump), after.Select(LiveEdit.Dump));
    }

    /// <summary>
    /// A failure at any step of the batch rolls the clone back too, so no
    /// copy of element 0 stays, and the next Add still works.
    /// </summary>
    [Theory]
    [InlineData(nameof(ISaveLoader.ListCloneElement))]
    [InlineData(nameof(ISaveLoader.SetScalarFieldPresent))]
    [InlineData(FaultInjectingLoader.Commit)]
    public async Task AddSlot_ThatFails_LeavesNoElementBehind(string failingOp)
    {
        using var h = await FindAddableAsync();
        if (h is null) return;
        var before = h.Elements().Select(LiveEdit.Dump).ToList();
        h.Loader.Fail = c => c.Op == failingOp && c.Ordinal == 1;

        await h.Vm.AddSlotCommand.ExecuteAsync(null);

        Assert.Equal(1, h.Loader.Injected);
        Assert.Equal(before, h.Elements().Select(LiveEdit.Dump));
        Assert.Equal(before.Count, h.Vm.Slots.Count);
        Assert.Contains(h.Loader.ErrorCodeName, h.Vm.StatusMessage, StringComparison.Ordinal);
        Assert.False(h.Vm.IsDirty);
        Assert.Equal(0, h.Journal.Count);

        await h.Vm.AddSlotCommand.ExecuteAsync(null);
        Assert.Equal(before.Count + 1, h.Elements().Count);
    }

    /// <summary>
    /// On an undyed item the batch materialises the list first; when a later
    /// step fails the list is absent again.
    /// </summary>
    [Fact]
    public async Task AddSlot_ThatFailsAfterMaterialisingTheList_LeavesItAbsent()
    {
        using var h = await FindAsync((vm, _, _) => vm.Slots.Count == 1);
        if (h is null) return;
        await h.Vm.Slots[0].RemoveCommand.ExecuteAsync(null);
        Assert.False(h.DyeList().Present);
        h.Loader.Fail = c => c.Op == FaultInjectingLoader.Commit;

        await h.Vm.AddSlotCommand.ExecuteAsync(null);

        Assert.Equal(1, h.Loader.Injected);
        Assert.False(h.DyeList().Present);
        Assert.Empty(h.Vm.Slots);

        h.Loader.Fail = null;
        await h.Vm.AddSlotCommand.ExecuteAsync(null);
        Assert.Single(h.Elements());
    }
}
