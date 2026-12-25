using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// The knowledge window on a copy of a test save: what a category or a
/// selection learns, when it asks first, and what the rows show afterwards.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class KnowledgeWindowTests(GameDataFixture game)
{
    private const string All = "All";

    private List<uint> CatalogKeys(string category) =>
        game.Localization!.EnumerateKnowledgeByNamePrefix("Knowledge_")
            .Where(e => KnowledgeEditorViewModel.CategoryFor(e.InternalName) == category)
            .Select(e => e.KnowledgeKey).Distinct().ToList();

    /// <summary>The window, with every question counted in <paramref name="asked"/> and answered <paramref name="answer"/>.</summary>
    private async Task<KnowledgeEditorViewModel> OpenWindowAsync(KnowledgeListSession s, List<string> asked, bool answer)
    {
        var window = await KnowledgeEditorViewModel.CreateAsync(s.Vm, game.Localization!);
        window.ConfirmRequested = (_, body) => { asked.Add(body); return Task.FromResult(answer); };
        return window;
    }

    /// <summary>Map locations and codex entries change more than the list, however few they are.</summary>
    [Theory]
    [InlineData("Node")]
    [InlineData("Collection")]
    public async Task LearnCategory_OfARiskyCategory_AsksAndNoLearnsNothing(string category)
    {
        using var s = await KnowledgeListSession.OpenAsync(game);
        if (s is null) return;
        var one = CatalogKeys(category)[0];
        s.Forget([one]);
        var version = s.Loader.GetEditVersion();
        var asked = new List<string>();
        var window = await OpenWindowAsync(s, asked, answer: false);
        window.SelectedCategory = category;
        window.SearchText = window.Rows.Single(r => r.Key == one).InternalName;
        Assert.InRange(window.Rows.Count(r => !r.IsLearned), 1, 200);

        await window.LearnCategoryCommand.ExecuteAsync(null);

        Assert.Single(asked);
        Assert.Equal(version, s.Loader.GetEditVersion());
        Assert.False(s.Vm.IsDirty);
        Assert.False(window.Rows.Single(r => r.Key == one).IsLearned);
    }

    [Theory]
    [InlineData(200, false)]
    [InlineData(201, true)]
    public async Task LearnCategory_AsksAboutMoreThan200Entries(int unlearned, bool asks)
    {
        using var s = await KnowledgeListSession.OpenAsync(game);
        if (s is null) return;
        const string Category = "Recipe";
        var keys = CatalogKeys(Category);
        Assert.True(keys.Count > 201, $"{Category} has only {keys.Count} entries");
        s.Forget(keys);
        var (ok, _, message) = await s.Vm.LearnKnowledgeAsync(keys.Skip(unlearned).ToList());
        Assert.True(ok, message);
        var before = s.Keys().Count;
        var asked = new List<string>();
        var window = await OpenWindowAsync(s, asked, answer: false);
        window.SelectedCategory = Category;
        Assert.Equal(unlearned, window.Rows.Count(r => !r.IsLearned));

        await window.LearnCategoryCommand.ExecuteAsync(null);

        Assert.Equal(asks ? 1 : 0, asked.Count);
        Assert.Equal(asks ? before : before + unlearned, s.Keys().Count);
    }

    [Fact]
    public async Task LearnCategory_WithASearch_LearnsOnlyTheRowsShown()
    {
        using var s = await KnowledgeListSession.OpenAsync(game);
        if (s is null) return;
        var recipes = CatalogKeys("Recipe");
        s.Forget(recipes);
        var before = s.Keys();
        var window = await OpenWindowAsync(s, [], answer: true);
        window.SelectedCategory = "Recipe";
        Assert.Equal(recipes.Count, window.Rows.Count);
        window.SearchText = window.Rows[window.Rows.Count / 2].InternalName;
        var shown = window.Rows.Select(r => r.Key).ToList();
        Assert.InRange(shown.Count, 1, 20);

        await window.LearnCategoryCommand.ExecuteAsync(null);

        Assert.Equal([.. before, .. shown.Order()], s.KeysOnDisk());
        Assert.All(window.Rows, r => Assert.True(r.IsLearned));
    }

    /// <summary>There is no "learn everything": it would trip codex and achievement state.</summary>
    [Fact]
    public async Task LearnCategory_IsOffWhileEveryCategoryIsShown()
    {
        using var s = await KnowledgeListSession.OpenAsync(game);
        if (s is null) return;
        var window = await OpenWindowAsync(s, [], answer: true);

        Assert.Equal(All, window.SelectedCategory);
        Assert.False(window.LearnCategoryCommand.CanExecute(null));

        window.SelectedCategory = "Recipe";
        Assert.True(window.LearnCategoryCommand.CanExecute(null));

        window.SelectedCategory = All;
        Assert.False(window.LearnCategoryCommand.CanExecute(null));
    }

    [Fact]
    public async Task LearnSelected_ThatFailsHalfway_ShowsWhatWasLearned()
    {
        using var s = await KnowledgeListSession.OpenAsync(game);
        if (s is null) return;
        // Learned in ascending key order, so the third of these fails.
        var keys = CatalogKeys("Recipe").Order().Take(5).ToList();
        s.Forget(keys);
        var window = await OpenWindowAsync(s, [], answer: true);
        var rows = keys.Select(k => window.Rows.Single(r => r.Key == k)).ToList();
        rows.ForEach(r => r.IsChecked = true);
        s.Loader.Fail = c => c.Op == nameof(ISaveLoader.ListCloneElement) && c.Ordinal == 3;

        await window.LearnSelectedCommand.ExecuteAsync(null);

        Assert.Equal(1, s.Loader.Injected);
        Assert.Contains(s.Loader.ErrorCodeName, window.StatusMessage, StringComparison.Ordinal);
        Assert.Equal([true, true, false, false, false], rows.Select(r => r.IsLearned));
        Assert.Equal([false, false, true, true, true], rows.Select(r => r.IsChecked));
        Assert.Equal(keys.Take(2), s.Keys().Where(keys.Contains));
        Assert.False(window.IsBusy);
    }

    [Fact]
    public async Task LearnedToggles_NarrowAloneAndCancelTogether()
    {
        using var s = await KnowledgeListSession.OpenAsync(game);
        if (s is null) return;
        s.Forget(CatalogKeys("Recipe").Take(3));
        var window = await OpenWindowAsync(s, [], answer: true);
        var all = window.Rows.ToList();
        Assert.Contains(all, r => r.IsLearned);
        Assert.Contains(all, r => !r.IsLearned);

        window.ShowLearnedOnly = true;
        Assert.Equal(all.Where(r => r.IsLearned), window.Rows);

        window.ShowUnlearnedOnly = true;
        Assert.Equal(all, window.Rows);

        window.ShowLearnedOnly = false;
        Assert.Equal(all.Where(r => !r.IsLearned), window.Rows);
    }
}
