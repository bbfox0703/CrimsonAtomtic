using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Gem sets in the socket editor: a set's n-th gem goes into socket n and
/// nothing else changes, and which custom sets the Apply Set list offers.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class SocketGemSetTests(GameDataFixture game)
{
    private static List<SocketRow> SocketsOfItem(SocketEditorViewModel vm, SocketRow row) =>
        vm.Sockets.Where(r => r.ItemIdentity == row.ItemIdentity).OrderBy(r => r.SocketIndex).ToList();

    /// <summary>The first socket, filled, of an item whose second one is <paramref name="secondFilled"/>.</summary>
    private static SocketRow? FirstFilled(SocketEditorViewModel vm, bool secondFilled) =>
        vm.Sockets.FirstOrDefault(r => r is { SocketIndex: 0, IsFilled: true, CurrentValidSocketCount: > 0 }
            && SocketsOfItem(vm, r) is { Count: >= 2 } all && all[1].IsFilled == secondFilled);

    private static async Task ApplyAsync(SocketEditorOnACopy h, SocketRow row, params uint[] keys)
    {
        h.Vm.SelectedTarget = h.Vm.ApplySetTargets.First(t => t.ItemIdentity == row.ItemIdentity);
        h.Vm.SelectedSet = new GemSetOption("test", keys, "test");
        await h.Vm.ApplyGemSetCommand.ExecuteAsync(null);
    }

    /// <summary>An empty cell of a custom set is stored as 0 and leaves its socket alone.</summary>
    [Fact]
    public async Task ApplySet_LeavesTheSocketOfAnEmptyCellAsItIs()
    {
        // One open socket, so the set also has to open the second.
        if (SocketEditorOnACopy.Open(game.Localization, vm => FirstFilled(vm, secondFilled: false),
                (c, r) => c.Loader.SetScalarField(r.BlockIndex, SocketEditorOnACopy.ItemPath(r), r.ValidSocketCountFieldIdx, [1]))
            is not var (h, row)) return;
        using var _ = h;
        var gems = SocketEditorOnACopy.Gems(game.Localization!);
        var before = LiveEdit.Dump(SocketEditorOnACopy.SocketsOf(h.Item(row))[0]);

        await ApplyAsync(h, row, 0, gems.DurableB);

        var item = h.ItemOnDisk(row);
        var sockets = SocketEditorOnACopy.SocketsOf(item);
        Assert.Equal(before, LiveEdit.Dump(sockets[0]));
        Assert.Equal(gems.DurableB, SocketEditorOnACopy.KeyOf(sockets[1]));
        Assert.Equal(gems.MaxB, SocketEditorOnACopy.EnduranceOf(sockets[1]));
        Assert.Equal(2, LiveEdit.Scalar(item, SaveSchemaNames.ValidSocketCount));
    }

    [Fact]
    public async Task ApplySet_LeavesTheSocketsPastItsLastGemAlone()
    {
        if (SocketEditorOnACopy.Open(game.Localization, vm => FirstFilled(vm, secondFilled: true)) is not var (h, row)) return;
        using var _ = h;
        var gems = SocketEditorOnACopy.Gems(game.Localization!);
        var gem = row.CurrentGemKey == gems.DurableA ? gems.DurableB : gems.DurableA;
        var before = h.Item(row);

        await ApplyAsync(h, row, gem);

        var after = h.ItemOnDisk(row);
        Assert.Equal(gem, SocketEditorOnACopy.KeyOf(SocketEditorOnACopy.SocketsOf(after)[0]));
        Assert.Equal(
            SocketEditorOnACopy.SocketsOf(before).Skip(1).Select(LiveEdit.Dump),
            SocketEditorOnACopy.SocketsOf(after).Skip(1).Select(LiveEdit.Dump));
        Assert.Empty(LiveEdit.ChangedFields(before, after));
    }

    /// <summary>
    /// A search for a gem shows only the sockets holding it. A set applied then
    /// still addresses the whole item, not the sockets in view.
    /// </summary>
    [Fact]
    public async Task ApplySet_WritesTheSocketsTheSearchHides()
    {
        if (SocketEditorOnACopy.Open(game.Localization, vm => FirstFilled(vm, secondFilled: false)) is not var (h, row)) return;
        using var _ = h;
        var gems = SocketEditorOnACopy.Gems(game.Localization!);
        var first = row.CurrentGemKey == gems.DurableB ? gems.DurableA : gems.DurableB;
        h.Vm.SearchText = $"{row.CurrentGemKey}";
        Assert.DoesNotContain(SocketsOfItem(h.Vm, row), r => r.SocketIndex == 1);

        await ApplyAsync(h, row, first, gems.Durationless);

        var sockets = SocketEditorOnACopy.SocketsOf(h.ItemOnDisk(row));
        Assert.Equal(first, SocketEditorOnACopy.KeyOf(sockets[0]));
        Assert.Equal(gems.Durationless, SocketEditorOnACopy.KeyOf(sockets[1]));
    }

    private SocketEditorViewModel? Editor(ScratchSave save, NativeSaveLoader loader, params CustomGemSet[] sets)
    {
        loader.Load(save.Path);
        return SocketEditorViewModel.TryCreate(loader, game.Localization!, new ChangeJournal(), save.Path, sets);
    }

    private static List<string> BuiltIn() => BuiltInGemSets.All.Select(s => s.Label).ToList();

    [Fact]
    public void CustomSets_OfferOnlyTheDefinedOnesAfterTheBuiltIn()
    {
        if (game.Localization is null || TestSaves.Newest() is not { } live) return;
        using var save = new ScratchSave(live);
        using var loader = new NativeSaveLoader();
        var gem = SocketEditorOnACopy.Gems(game.Localization).DurableA;

        var vm = Editor(save, loader,
            new CustomGemSet { Label = "Blank", GemKeys = [] },
            new CustomGemSet { Label = "", GemKeys = [gem] })!;

        Assert.Equal(BuiltIn(), vm.AvailableGemSets.SkipLast(1).Select(s => s.Label));
        var custom = vm.AvailableGemSets[^1];
        Assert.Equal([gem], custom.GemKeys);
        Assert.False(string.IsNullOrWhiteSpace(custom.Label));
    }

    /// <summary>The settings file may hold a null where a set is undefined; it is not offered.</summary>
    [Fact]
    public void CustomSets_SkipANullEntry()
    {
        if (game.Localization is null || TestSaves.Newest() is not { } live) return;
        using var save = new ScratchSave(live);
        using var loader = new NativeSaveLoader();
        File.WriteAllText(Path.Combine(save.AppData, AppSettingsStore.FileName),
            """{ "custom_gem_sets": [null, { "label": "Mine", "gem_keys": [1002972] }] }""");
        var sets = AppSettingsStore.Load(save.AppData).CustomGemSets!;
        Assert.Equal(2, sets.Length);

        var vm = Editor(save, loader, sets)!;

        Assert.Equal([.. BuiltIn(), "Mine"], vm.AvailableGemSets.Select(s => s.Label));
    }

    /// <summary>An empty cell leaves its socket alone, so it must not read as a gem.</summary>
    [Fact]
    public void ASetWithAnEmptyCell_ShowsADashForIt()
    {
        if (game.Localization is not { } localization) return;
        var gem = SocketEditorOnACopy.Gems(localization).DurableA;

        var option = GemSetOption.From(new GemSet("Mine", [0, gem]), localization);

        Assert.StartsWith("Mine — — / ", option.DisplayName, StringComparison.Ordinal);
        Assert.Equal([0u, gem], option.GemKeys);
    }

    [Fact]
    public void RefreshCustomSets_ReplacesTheEarlierOnesAndKeepsTheBuiltIn()
    {
        if (game.Localization is null || TestSaves.Newest() is not { } live) return;
        using var save = new ScratchSave(live);
        using var loader = new NativeSaveLoader();
        var gems = SocketEditorOnACopy.Gems(game.Localization);
        var vm = Editor(save, loader, new CustomGemSet { Label = "Old", GemKeys = [gems.DurableA] })!;
        Assert.Equal("Old", vm.AvailableGemSets[^1].Label);
        CustomGemSet[] edited =
        [
            new() { Label = "New 1", GemKeys = [gems.DurableB] },
            new() { Label = "New 2", GemKeys = [0, gems.DurableA] },
        ];

        vm.RefreshCustomGemSets(edited);
        vm.RefreshCustomGemSets(edited);

        Assert.Equal([.. BuiltIn(), "New 1", "New 2"], vm.AvailableGemSets.Select(s => s.Label));
        Assert.Equal([0, gems.DurableA], vm.AvailableGemSets[^1].GemKeys);
    }
}
