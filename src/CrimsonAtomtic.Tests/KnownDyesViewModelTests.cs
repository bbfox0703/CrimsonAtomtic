using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Which knowledge keys the Known Dye Colours window writes for the rows the
/// user chose (<see cref="KnownDyesViewModel"/>), and what the list shows
/// afterwards. <see cref="KnownDyeServiceTests"/> covers where the rows come
/// from, <see cref="KnowledgeInjectTests"/> how a key is written.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class KnownDyesViewModelTests(GameDataFixture game)
{
    private sealed class Harness(ScratchSave save, NativeSaveLoader native, FaultInjectingLoader loader,
        MainWindowViewModel main, KnownDyesViewModel vm) : IDisposable
    {
        public FaultInjectingLoader Loader { get; } = loader;

        public MainWindowViewModel Main { get; } = main;

        public KnownDyesViewModel Vm { get; } = vm;

        public HashSet<uint> KeysAtOpen { get; } = main.GetLearnedKnowledgeKeys()!;

        /// <summary>The keys a write to disk and a fresh load hold beyond those at open, sorted.</summary>
        public List<uint> AddedOnDisk()
        {
            var (fresh, summary) = LiveEdit.WriteAndReload(Loader, save);
            using (fresh)
            {
                var block = summary.Blocks.First(b => b.ClassName == SaveSchemaNames.KnowledgeSaveData).Index;
                var keys = LiveEdit.Field(fresh.LoadBlockDetails(save.Path, block), SaveSchemaNames.List).Elements!
                    .Select(e => (uint)LiveEdit.Scalar(e, SaveSchemaNames.Key)).ToList();
                Assert.Subset(keys.ToHashSet(), KeysAtOpen);
                return keys.Where(k => !KeysAtOpen.Contains(k)).Order().ToList();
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
        if (game.Localization is not { } localization || TestSaves.Newest() is not { } live)
        {
            return null;
        }
        var save = new ScratchSave(live);
        var native = new NativeSaveLoader();
        var loader = new FaultInjectingLoader(native);
        var main = await LiveEdit.OpenMainAsync(loader, localization, save);
        var vm = await KnownDyesViewModel.CreateAsync(main, localization);
        Assert.NotEmpty(vm.Rows);
        return new Harness(save, native, loader, main, vm);
    }

    /// <summary>A colour with nothing of it learned: not the shade, its theme or its dye item.</summary>
    private static KnownDyeRow Unknown(Harness h) => h.Vm.Rows.First(r =>
        r is { IsKnown: false, IsThemeKnown: false, IsDyeItemKnown: false });

    private static uint[] Sorted(params uint[] keys) => [.. keys.Order()];

    [Fact]
    public async Task LearnSelected_LearnsTheColourAndItsThemeButNotTheDyeItem()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var row = Unknown(h);
        row.IsChecked = true;
        Assert.False(h.Vm.IncludeDyeItems);

        await h.Vm.LearnSelectedCommand.ExecuteAsync(null);

        Assert.Equal(Sorted(row.Entry.Key, row.Entry.ThemeKey!.Value), h.AddedOnDisk());
        Assert.False(row.IsDyeItemKnown);
        Assert.True(h.Main.IsDirty);
    }

    [Fact]
    public async Task LearnSelected_WithDyeItemsIncluded_LearnsTheCollectionEntryToo()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var row = Unknown(h);
        row.IsChecked = true;
        h.Vm.IncludeDyeItems = true;

        await h.Vm.LearnSelectedCommand.ExecuteAsync(null);

        Assert.Equal(Sorted(row.Entry.Key, row.Entry.ThemeKey!.Value, row.Entry.DyeItemKey!.Value), h.AddedOnDisk());
        Assert.True(row.IsDyeItemKnown);
    }

    [Fact]
    public async Task LearnAllShown_LearnsTheFilteredThemeAndNoOther()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var theme = Unknown(h).Entry.ThemeId;
        Assert.Contains(h.Vm.Rows, r => !r.IsKnown && r.Entry.ThemeId != theme);
        var expected = h.Vm.Rows.Where(r => r.Entry.ThemeId == theme)
            .SelectMany(r => new[] { r.Entry.Key, r.Entry.ThemeKey!.Value })
            .Distinct().Where(k => !h.KeysAtOpen.Contains(k)).Order().ToList();
        h.Vm.SelectedThemeFilter = h.Vm.ThemeFilters.Single(f => f.Text == theme);

        await h.Vm.LearnAllShownCommand.ExecuteAsync(null);

        Assert.Equal(expected, h.AddedOnDisk());
        Assert.All(h.Vm.Rows, r => Assert.True(r.IsKnown));
    }

    /// <summary>
    /// The list follows the write, so the same colours are not offered again,
    /// and the user stays in the theme being worked on.
    /// </summary>
    [Fact]
    public async Task AfterLearning_TheRowsAndTheThemeCountAreUpToDate()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var row = Unknown(h);
        var theme = row.Entry.ThemeId;
        h.Vm.SelectedThemeFilter = h.Vm.ThemeFilters.Single(f => f.Text == theme);
        var known = h.Vm.Rows.Count(r => r.IsKnown);
        var total = h.Vm.Rows.Count;
        Assert.EndsWith($"({known}/{total})", h.Vm.SelectedThemeFilter.Label, StringComparison.Ordinal);
        row.IsChecked = true;

        await h.Vm.LearnSelectedCommand.ExecuteAsync(null);

        Assert.True(row.IsKnown);
        Assert.False(row.IsChecked);
        Assert.All(h.Vm.Rows, r => Assert.True(r.IsThemeKnown));
        Assert.Equal(theme, h.Vm.SelectedThemeFilter?.Text);
        Assert.EndsWith($"({known + 1}/{total})", h.Vm.SelectedThemeFilter!.Label, StringComparison.Ordinal);
        Assert.Equal(total, h.Vm.Rows.Count);
        Assert.False(h.Vm.IsBusy);
    }

    [Fact]
    public async Task LearnSelected_OfAKnownColour_WritesNothing()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var row = h.Vm.Rows.First(r => r is { IsKnown: true, IsThemeKnown: true });
        row.IsChecked = true;
        var version = h.Loader.GetMutationVersion();

        await h.Vm.LearnSelectedCommand.ExecuteAsync(null);

        Assert.StartsWith("Nothing to learn", h.Vm.StatusMessage, StringComparison.Ordinal);
        Assert.Equal(version, h.Loader.GetMutationVersion());
        Assert.False(h.Main.IsDirty);
    }

    [Fact]
    public async Task LearnSelected_ThatFails_SaysSoAndCanBeRetried()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var row = Unknown(h);
        row.IsChecked = true;
        h.Loader.Fail = c => c.Op == FaultInjectingLoader.Commit && c.Ordinal == 1;

        await h.Vm.LearnSelectedCommand.ExecuteAsync(null);

        Assert.Equal(1, h.Loader.Injected);
        Assert.False(row.IsKnown);
        Assert.False(row.IsThemeKnown);
        Assert.Contains(h.Loader.ErrorCodeName, h.Vm.StatusMessage, StringComparison.Ordinal);
        Assert.False(h.Vm.IsBusy);
        Assert.False(h.Main.IsDirty);

        Assert.True(row.IsChecked);
        await h.Vm.LearnSelectedCommand.ExecuteAsync(null);
        Assert.True(row.IsKnown);
    }
}
