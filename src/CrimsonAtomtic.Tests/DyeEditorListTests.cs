using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Which items the dye editor's master list offers
/// (<see cref="DyeEditorViewModel"/>) and that each row leads to the item it
/// names: Edit and + Add write through the row's path.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class DyeEditorListTests(GameDataFixture game)
{
    private sealed class Harness(string save, NativeSaveLoader loader, DyeEditorViewModel vm) : IDisposable
    {
        public DyeEditorViewModel Vm { get; } = vm;

        public IReadOnlyList<ItemRecord> Records { get; } = loader.ListAllItems(out _);

        /// <summary>One block is decoded once: the list has many rows in the same block.</summary>
        private readonly Dictionary<int, BlockDetails> _blocks = [];

        public BlockDetails Item(DyeEditorItemRow row)
        {
            if (!_blocks.TryGetValue(row.BlockIndex, out var at))
            {
                _blocks[row.BlockIndex] = at = loader.LoadBlockDetails(save, row.BlockIndex);
            }
            foreach (var step in row.BuildPathToItem())
            {
                var field = at.Fields[(int)step.FieldIndex];
                at = field.Elements is { Count: > 0 } list ? list[(int)step.ElementIndex] : field.Child!;
            }
            return at;
        }

        public void Dispose() => loader.Dispose();
    }

    private async Task<Harness?> OpenAsync()
    {
        if (game.Localization is not { } localization || TestSaves.Newest() is not { } live)
        {
            return null;
        }
        var loader = new NativeSaveLoader();
        loader.Load(live);
        var vm = new DyeEditorViewModel(loader, localization, new ChangeJournal(), live);
        await vm.RefreshAsync();
        // Under the cap nothing is cut, so a missing item is a real omission.
        Assert.InRange(vm.Items.Count, 1, DyeEditorViewModel.MaxResults - 1);
        Assert.Contains(vm.Items, r => r.CanEditDye);
        Assert.Contains(vm.Items, r => r.CanAddDye);
        return new Harness(live, loader, vm);
    }

    private static (uint Block, uint, uint, uint, uint) Place(ItemRecord r) =>
        (r.BlockIndex, r.PathStep0Field, r.PathStep0Element, r.PathStep1Field, r.PathStep1Element);

    private static (uint Block, uint, uint, uint, uint) Place(DyeEditorItemRow r) =>
        ((uint)r.BlockIndex, r.FirstStepFieldIndex, r.FirstStepElementIndex, r.SecondStepFieldIndex, r.SecondStepElementIndex);

    [Fact]
    public async Task EveryRowsPathLeadsToTheItemItNames()
    {
        using var h = await OpenAsync();
        if (h is null) return;

        Assert.All(h.Vm.Items, row =>
        {
            var item = h.Item(row);
            Assert.Equal(SaveSchemaNames.ItemSaveData, item.ClassName);
            Assert.Equal(row.ItemKey, LiveEdit.Scalar(item, SaveSchemaNames.ItemKey));
            var dyes = item.Fields[(int)row.DyeListFieldIndex];
            Assert.Equal(SaveSchemaNames.ItemDyeDataList, dyes.Name);
            Assert.Equal(row.DyeSlotCount, dyes.Elements?.Count ?? 0);
        });
    }

    [Fact]
    public async Task EveryDyedItemOfThePlayerIsListed_AndNoOther()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var dyed = h.Records.Where(r => r.HasDyeData && game.Localization!.IsPlayerEditableItem(r)).Select(Place);

        Assert.Equal(dyed.Order(), h.Vm.Items.Where(r => r.CanEditDye).Select(Place).Order());
    }

    /// <summary>
    /// + Add is offered for worn gear whose dye slots are known: an item in a
    /// bag is not worn, and a slot nobody knows the number of is not written.
    /// </summary>
    [Fact]
    public async Task AddIsOfferedForWornUndyedItemsWithKnownSlots_AndNoOther()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var localization = game.Localization!;
        var undyed = h.Records.Where(r => !r.HasDyeData && localization.IsPlayerEditableItem(r)).ToList();
        var worn = undyed.Where(r => r.Container is ContainerKind.ActiveEquip or ContainerKind.ActiveUseReserve
            or ContainerKind.MercenaryEquip).ToList();
        // Without items to leave out, listing everything would pass too.
        Assert.Contains(undyed, r => r.Container == ContainerKind.Inventory && Slots(r.ItemKey) > 0);
        Assert.Contains(worn, r => Slots(r.ItemKey) == 0);

        var rows = h.Vm.Items.Where(r => r.CanAddDye).ToList();

        Assert.Equal(worn.Where(r => Slots(r.ItemKey) > 0).Select(Place).Order(), rows.Select(Place).Order());
        Assert.All(rows, r =>
        {
            Assert.False(h.Item(r).Fields[(int)r.DyeListFieldIndex].Present);
            Assert.Equal(Slots(r.ItemKey), r.GamedataSlotCount);
        });

        int Slots(uint key) => localization.LookupDyeSlotNumbers(key)?.Count ?? 0;
    }

    [Fact]
    public async Task DyedItemsComeBeforeTheOnesToAdd()
    {
        using var h = await OpenAsync();
        if (h is null) return;

        var kinds = h.Vm.Items.Select(r => r.CanAddDye).ToList();

        Assert.Equal(kinds.Order(), kinds);
    }

    [Theory]
    [InlineData(3, 8, "3 / 8")]
    [InlineData(3, null, "3")]
    [InlineData(0, 8, "— / 8")]
    public void SlotCount_ShowsWhatIsDyedOfWhatTheItemHas(int dyed, int? slots, string shown)
    {
        var row = new DyeEditorItemRow(0, 0, 0, 0, 0, 0, dyed, slots, "bag", 1, "item", null, "item", canAddDye: dyed == 0);

        Assert.Equal(shown, row.SlotCountText);
    }
}
