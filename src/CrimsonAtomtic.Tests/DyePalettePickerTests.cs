using Avalonia.Media;
using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// The dye palette picker (<see cref="DyePalettePickerViewModel"/>): the grid
/// it shows, the cell it marks as current and the colour it hands back, and
/// what a dye slot does with that colour (<see cref="DyeSlotRow"/>).
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class DyePalettePickerTests(GameDataFixture game)
{
    /// <summary>
    /// The live palettes and the first theme with a <see cref="Chromatic"/>
    /// cell; null without an install.
    /// </summary>
    private (NativeDyeColorGroupInfoCatalog Catalog, uint Theme)? Palette()
    {
        if (game.Localization is not { } localization)
        {
            return null;
        }
        var catalog = localization.DyeColorGroupInfo;
        Assert.NotNull(catalog);
        var theme = Enumerable.Range(0, catalog.EntryCount)
            .Select(i => (Catalog: catalog, Theme: catalog.GetEntry(i)!.Value.Key))
            .FirstOrDefault(p => Open(p, 0, 0, 0).Cells is var cells && cells.Any(c => IsChromatic(cells, c)));
        Assert.NotNull(theme.Catalog);
        return theme;
    }

    private static DyePalettePickerViewModel Open(
        (NativeDyeColorGroupInfoCatalog Catalog, uint Theme) p, byte r, byte g, byte b) =>
        new(p.Catalog, p.Theme, "theme", r, g, b, "Slot 0");

    /// <summary>A colour whose three channels all differ, so a swapped pair shows, at one position.</summary>
    private static bool IsChromatic(IReadOnlyCollection<DyePaletteCell> cells, DyePaletteCell c) =>
        c.R != c.G && c.G != c.B && c.R != c.B && cells.Count(o => (o.R, o.G, o.B) == (c.R, c.G, c.B)) == 1;

    private static DyePaletteCell Chromatic(DyePalettePickerViewModel vm) => vm.Cells.First(c => IsChromatic(vm.Cells, c));

    [Fact]
    public void Grid_HasOneCellPerPalettePositionInOrder()
    {
        if (Palette() is not { } p) return;

        var vm = Open(p, 0, 0, 0);

        Assert.NotEmpty(vm.Cells);
        Assert.Equal(p.Catalog.PaletteSize(p.Theme), vm.Cells.Count);
        for (var i = 0; i < vm.Cells.Count; i++)
        {
            var cell = vm.Cells[i];
            var colour = p.Catalog.PaletteAt(p.Theme, i)!.Value;
            Assert.Equal((i, colour.R, colour.G, colour.B), (cell.Position, cell.R, cell.G, cell.B));
        }
    }

    [Fact]
    public void CurrentColour_OnThePalette_MarksItsCellAlone()
    {
        if (Palette() is not { } p) return;
        var expected = Chromatic(Open(p, 0, 0, 0));

        var vm = Open(p, expected.R, expected.G, expected.B);

        Assert.True(vm.CurrentIsOnGrid);
        Assert.Equal(expected.Position, vm.CurrentCell?.Position);
        Assert.Same(vm.CurrentCell, Assert.Single(vm.Cells, c => c.IsCurrent));
    }

    [Fact]
    public void CurrentColour_OffThePalette_MarksNoCell()
    {
        if (Palette() is not { } p) return;
        Assert.Null(p.Catalog.PositionForRgb(p.Theme, 1, 2, 3));

        var vm = Open(p, 1, 2, 3);

        Assert.False(vm.CurrentIsOnGrid);
        Assert.Null(vm.CurrentCell);
        Assert.DoesNotContain(vm.Cells, c => c.IsCurrent);
    }

    [Fact]
    public void PickingACell_ReturnsItsColourAndCloses()
    {
        if (Palette() is not { } p) return;
        var vm = Open(p, 1, 2, 3);
        var closed = 0;
        vm.CloseRequested += () => closed++;
        var cell = Chromatic(vm);
        Assert.False(vm.HasResult);

        cell.PickCommand.Execute(null);

        Assert.True(vm.HasResult);
        Assert.Equal((cell.R, cell.G, cell.B), (vm.ResultR, vm.ResultG, vm.ResultB));
        Assert.Equal(1, closed);
    }

    [Fact]
    public void CustomColour_IsReturnedWithoutItsAlpha()
    {
        if (Palette() is not { } p) return;
        var vm = Open(p, 0, 0, 0);
        var closed = 0;
        vm.CloseRequested += () => closed++;
        vm.CustomColor = Color.FromArgb(0x10, 1, 2, 3);

        vm.UseCustomColorCommand.Execute(null);

        Assert.True(vm.HasResult);
        Assert.Equal((1, 2, 3), (vm.ResultR, vm.ResultG, vm.ResultB));
        Assert.Equal(1, closed);
    }

    // ── The picked colour on a dye slot ─────────────────────────────

    private sealed class SlotHarness(ScratchSave save, NativeSaveLoader loader, DyeEditorItemRow item) : IDisposable
    {
        public NativeSaveLoader Loader { get; } = loader;

        public DyeSlotEditorViewModel Vm { get; set; } = null!;

        public DyeEditorItemRow Item { get; } = item;

        public string Path => save.Path;

        public IReadOnlyList<BlockDetails> Elements(ISaveLoader? from = null) => LiveEdit.Field(
            LiveEdit.Walk(from ?? Loader, Path, Item.BlockIndex, Item.BuildPathToItem()),
            SaveSchemaNames.ItemDyeDataList).Elements!;

        public BlockDetails ElementOnDisk(int index)
        {
            var (fresh, _) = LiveEdit.WriteAndReload(Loader, save);
            using (fresh)
            {
                return Elements(fresh)[index];
            }
        }

        public void Dispose()
        {
            Loader.Dispose();
            save.Dispose();
        }
    }

    /// <summary>
    /// The first dyed item of the newest save with a free dye slot, with
    /// <paramref name="prepare"/> run before its editor reads it.
    /// </summary>
    private async Task<SlotHarness?> OpenSlotsAsync(Action<SlotHarness>? prepare = null)
    {
        if (game.Localization is not { } localization || TestSaves.Newest() is not { } live)
        {
            return null;
        }
        var save = new ScratchSave(live);
        var loader = new NativeSaveLoader();
        loader.Load(save.Path);
        var master = new DyeEditorViewModel(loader, localization, new ChangeJournal(), save.Path);
        await master.RefreshAsync();
        var item = master.Items.FirstOrDefault(r => r.CanEditDye && r.GamedataSlotCount > r.DyeSlotCount);
        Assert.NotNull(item);
        var h = new SlotHarness(save, loader, item);
        prepare?.Invoke(h);
        h.Vm = new DyeSlotEditorViewModel(loader, localization, new ChangeJournal(), save.Path, item);
        return h;
    }

    [Fact]
    public async Task PickedColour_OnABlankSlot_IsWrittenOpaqueByApplyAndNotBefore()
    {
        using var h = await OpenSlotsAsync();
        if (h is null) return;
        await h.Vm.AddSlotCommand.ExecuteAsync(null);
        var row = h.Vm.Slots[^1];
        Assert.False(LiveEdit.Field(h.Elements()[row.SlotIndex], SaveSchemaNames.DyeColorA).Present);
        var version = h.Loader.GetMutationVersion();

        row.ApplyPickedColor(10, 20, 30);

        Assert.Equal(version, h.Loader.GetMutationVersion());
        await row.ApplyCommand.ExecuteAsync(null);
        var e = h.ElementOnDisk(row.SlotIndex);
        Assert.Equal(10, LiveEdit.Scalar(e, SaveSchemaNames.DyeColorR));
        Assert.Equal(20, LiveEdit.Scalar(e, SaveSchemaNames.DyeColorG));
        Assert.Equal(30, LiveEdit.Scalar(e, SaveSchemaNames.DyeColorB));
        Assert.Equal(255, LiveEdit.Scalar(e, SaveSchemaNames.DyeColorA));
        Assert.False(LiveEdit.Field(e, SaveSchemaNames.DyeColorGroupInfoKey).Present);
    }

    [Fact]
    public async Task PickedColour_LeavesTheSlotsAlphaAndThemeAlone()
    {
        using var h = await OpenSlotsAsync(hh =>
        {
            var alpha = LiveEdit.Field(hh.Elements()[0], SaveSchemaNames.DyeColorA);
            hh.Loader.SetScalarField(hh.Item.BlockIndex,
                [.. hh.Item.BuildPathToItem(), new PathStep(hh.Item.DyeListFieldIndex, 0)], alpha.FieldIndex, [128]);
        });
        if (h is null) return;
        var before = h.Elements()[0];
        Assert.Equal(128, LiveEdit.Scalar(before, SaveSchemaNames.DyeColorA));
        Assert.True(LiveEdit.Field(before, SaveSchemaNames.DyeColorGroupInfoKey).Present);
        var row = h.Vm.Slots[0];

        row.ApplyPickedColor((byte)(row.R ^ 0x55), (byte)(row.G ^ 0x55), (byte)(row.B ^ 0x55));
        await row.ApplyCommand.ExecuteAsync(null);

        Assert.Equal(
            new HashSet<string> { SaveSchemaNames.DyeColorR, SaveSchemaNames.DyeColorG, SaveSchemaNames.DyeColorB },
            LiveEdit.ChangedFields(before, h.ElementOnDisk(0)).ToHashSet());
    }
}
