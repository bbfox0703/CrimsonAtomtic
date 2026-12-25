using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Giving an undyed item its first dye element from the dye item list
/// (<see cref="DyeEditorViewModel.AddDyeAsync"/>) on a copy of a test save.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class FirstDyeTests(GameDataFixture game)
{
    private sealed class Harness(ScratchSave save, NativeSaveLoader native, FaultInjectingLoader loader,
        DyeEditorViewModel vm, ChangeJournal journal, DyeEditorItemRow row, int slotNo) : IDisposable
    {
        public FaultInjectingLoader Loader { get; } = loader;

        public DyeEditorViewModel Vm { get; } = vm;

        public ChangeJournal Journal { get; } = journal;

        /// <summary>An undyed item the list offers "+ Add" for.</summary>
        public DyeEditorItemRow Row { get; } = row;

        /// <summary>One of its dye slots other than 0.</summary>
        public int SlotNo { get; } = slotNo;

        public BlockDetails Item() => LiveEdit.Walk(Loader, save.Path, Row.BlockIndex, Row.BuildPathToItem());

        public BlockDetails ItemOnDisk()
        {
            var (fresh, _) = LiveEdit.WriteAndReload(Loader, save);
            using (fresh)
            {
                return LiveEdit.Walk(fresh, save.Path, Row.BlockIndex, Row.BuildPathToItem());
            }
        }

        public void Dispose()
        {
            native.Dispose();
            save.Dispose();
        }
    }

    private async Task<Harness?> OpenAsync()
    {
        if (game.Localization is not { } localization || TestSaves.All().Count == 0)
        {
            return null;
        }
        foreach (var live in TestSaves.All())
        {
            var save = new ScratchSave(live);
            var native = new NativeSaveLoader();
            native.Load(save.Path);
            var loader = new FaultInjectingLoader(native);
            var journal = new ChangeJournal();
            var vm = new DyeEditorViewModel(loader, localization, journal, save.Path);
            await vm.RefreshAsync();
            foreach (var row in vm.Items.Where(r => r.CanAddDye))
            {
                if (localization.LookupDyeSlotNumbers(row.ItemKey)!.FirstOrDefault(n => n != 0) is var slotNo and not 0)
                {
                    return new Harness(save, native, loader, vm, journal, row, slotNo);
                }
            }
            native.Dispose();
            save.Dispose();
        }
        Assert.Fail("no test save has an undyed equipped item with a dye slot other than 0");
        return null;
    }

    private static DecodedFieldRow DyeList(BlockDetails item) => LiveEdit.Field(item, SaveSchemaNames.ItemDyeDataList);

    private static string DumpWithoutDye(BlockDetails item) => LiveEdit.Dump(item with
    {
        Fields = item.Fields.Where(f => f.Name != SaveSchemaNames.ItemDyeDataList).ToList(),
    });

    [Fact]
    public async Task AddDye_PutsOneElementOnTheChosenSlotAndTouchesNothingElse()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var before = h.Item();
        Assert.False(DyeList(before).Present);

        Assert.Null(await h.Vm.AddDyeAsync(h.Row, h.SlotNo));

        Assert.True(h.Vm.IsDirty);
        Assert.Equal(1, h.Journal.Count);
        var after = h.ItemOnDisk();
        var element = Assert.Single(DyeList(after).Elements!);
        Assert.Equal(h.SlotNo, LiveEdit.Scalar(LiveEdit.DyeSlotField(element)));
        Assert.Equal(DumpWithoutDye(before), DumpWithoutDye(after));
    }

    /// <summary>The game stores dye slot 0 as an absent slot field, never as a present 0.</summary>
    [Fact]
    public async Task AddDye_OnSlotZero_LeavesTheSlotFieldAbsent()
    {
        using var h = await OpenAsync();
        if (h is null) return;

        Assert.Null(await h.Vm.AddDyeAsync(h.Row, 0));

        var element = Assert.Single(DyeList(h.ItemOnDisk()).Elements!);
        Assert.False(LiveEdit.DyeSlotField(element).Present);
    }

    /// <summary>
    /// The element is made before its slot is set. A failure after that must take
    /// the element back too, or the item keeps dye on slot 0 that nobody chose.
    /// </summary>
    [Theory]
    [InlineData(nameof(ISaveLoader.SetScalarFieldPresent))]
    [InlineData(FaultInjectingLoader.Commit)]
    public async Task AddDye_ThatFailsAfterTheElementWasMade_IsUndoneWhole(string failingOp)
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var before = LiveEdit.Dump(h.Item());
        h.Loader.Fail = c => c.Op == failingOp && h.Loader.Injected == 0;

        var failure = await h.Vm.AddDyeAsync(h.Row, h.SlotNo);

        Assert.Equal(1, h.Loader.Injected);
        Assert.Equal(1, h.Loader.Count(nameof(ISaveLoader.SetObjectListPresent)));
        Assert.Equal("Could not add dye", failure?.Title);
        Assert.Equal(before, LiveEdit.Dump(h.Item()));
        Assert.False(h.Vm.IsDirty);
        Assert.Equal(0, h.Journal.Count);

        Assert.Null(await h.Vm.AddDyeAsync(h.Row, h.SlotNo));
        Assert.Single(DyeList(h.Item()).Elements!);
    }

    /// <summary>
    /// "Dye one item in-game first" helps only when the save has no dye element to
    /// copy the shape from; any other failure must not send the user there.
    /// </summary>
    [Theory]
    [InlineData(nameof(ISaveLoader.SetObjectListPresent), CrimsonErrorCode.NotFound, "No dye template in this save")]
    [InlineData(nameof(ISaveLoader.SetObjectListPresent), CrimsonErrorCode.WriteFailed, "Could not add dye")]
    [InlineData(nameof(ISaveLoader.SetScalarFieldPresent), CrimsonErrorCode.NotFound, "Could not add dye")]
    public async Task AddDye_BlamesAMissingTemplateOnlyWhenThatIsTheReason(string failingOp, int code, string title)
    {
        using var h = await OpenAsync();
        if (h is null) return;
        h.Loader.ErrorCode = code;
        h.Loader.Fail = c => c.Op == failingOp;

        var failure = await h.Vm.AddDyeAsync(h.Row, h.SlotNo);

        Assert.Equal(1, h.Loader.Injected);
        Assert.Equal(title, failure?.Title);
        Assert.False(DyeList(h.Item()).Present);
        Assert.False(h.Vm.IsDirty);
    }
}
