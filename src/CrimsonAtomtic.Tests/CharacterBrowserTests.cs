using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>The character picker behind a <c>_characterKey</c> field, on the live game data.</summary>
[Collection(LiveEditGroup.Name)]
public sealed class CharacterPickerTests(GameDataFixture game)
{
    /// <summary>A character whose key is a full 32-bit hash, found by typing that key.</summary>
    private static CharacterPickerRow HashedRow(CharacterPickerViewModel picker, LocalizationProvider localization)
    {
        var key = Enumerable.Range(0, localization.CharacterCount)
            .Select(i => localization.GetCharacter(i)?.CharacterKey ?? 0)
            .First(k => k > 0xFFFFFF);
        picker.SearchText = key.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Assert.Single(picker.Results, r => r.CharacterKey == key);
    }

    /// <summary>The pick is written to the save, so a hashed key must not be cut to 24 bits.</summary>
    [Fact]
    public void Pick_ReturnsTheRowsWholeKey()
    {
        if (game.Localization is not { } localization) return;
        var picker = new CharacterPickerViewModel(localization, isPickMode: true);
        var picked = new List<uint>();
        picker.PickConfirmed += picked.Add;
        var row = HashedRow(picker, localization);
        var typed = uint.Parse(picker.SearchText!, System.Globalization.CultureInfo.InvariantCulture);

        row.PickCommand.Execute(null);

        Assert.Equal([typed], picked);
        Assert.Equal(typed, picker.PickedKey);
    }

    [Fact]
    public void Pick_WhileOnlyBrowsing_DoesNothing()
    {
        if (game.Localization is not { } localization) return;
        var picker = new CharacterPickerViewModel(localization);
        var raised = 0;
        picker.PickConfirmed += _ => raised++;

        picker.Results[0].PickCommand.Execute(null);

        Assert.Equal(0, raised);
        Assert.Null(picker.PickedKey);
        Assert.False(picker.Results[0].IsPickMode);
    }
}

/// <summary>Browse Character References, on made-up references and without game data.</summary>
public sealed class CharacterRefsBrowserTests : IDisposable
{
    private readonly LocalizationProvider _noGameData = new(new NativePazExtractor());

    private static readonly BlockSummary[] Blocks =
    [
        Block(0, "TransformSaveData"),
        Block(1, "FieldNPCSaveData"),
        Block(2, "MercenaryClanSaveData"),
    ];

    private static BlockSummary Block(int index, string name) => new(index, index, name, 0, 0, 0, 0);

    public void Dispose() => _noGameData.Dispose();

    private CharacterRefsBrowserViewModel Open(IReadOnlyList<CharacterRefRecord> refs, IReadOnlyList<BlockSummary>? blocks = null) =>
        new(new FlatListLoader { CharacterRefs = refs }, _noGameData, blocks ?? Blocks);

    /// <summary>The block list need not come in index order.</summary>
    [Fact]
    public void Rows_NameTheBlockThatHoldsEachReference()
    {
        var browser = Open(
            [FlatListLoader.CharacterRef(2, 1), FlatListLoader.CharacterRef(1, 1002975), FlatListLoader.CharacterRef(1, 574)],
            Blocks.Reverse().ToList());

        Assert.Equal(
            [(1, "FieldNPCSaveData", 574u), (1, "FieldNPCSaveData", 1002975u), (2, "MercenaryClanSaveData", 1u)],
            browser.Rows.Select(r => (r.BlockIndex, r.BlockClassName, r.CharacterKey)));
    }

    [Fact]
    public void Jump_AsksForTheRowsBlock()
    {
        var browser = Open([FlatListLoader.CharacterRef(1, 574), FlatListLoader.CharacterRef(2, 574)]);
        var asked = new List<int>();
        browser.JumpToBlockRequested += asked.Add;

        browser.Rows[1].JumpCommand.Execute(null);

        Assert.Equal([2], asked);
    }

    [Theory]
    [InlineData("1002975", new[] { 1002975u })]
    [InlineData("57", new[] { 574u })]
    [InlineData("mercenaryclan", new[] { 1u })]
    [InlineData("nothing like it", new uint[0])]
    public void Search_MatchesKeyAndClass(string search, uint[] expected)
    {
        var browser = Open(
            [FlatListLoader.CharacterRef(1, 574), FlatListLoader.CharacterRef(1, 1002975), FlatListLoader.CharacterRef(2, 1)]);

        browser.SearchText = search;

        Assert.Equal(expected, browser.Rows.Select(r => r.CharacterKey));
    }

    [Theory]
    [InlineData(CharacterRefsBrowserViewModel.MaxRows, false)]
    [InlineData(CharacterRefsBrowserViewModel.MaxRows + 1, true)]
    public void Rows_StopAtTheCapAndTheStatusSaysSo(int references, bool capped)
    {
        var browser = Open([.. Enumerable.Range(1, references).Select(k => FlatListLoader.CharacterRef(1, (uint)k))]);

        Assert.Equal(CharacterRefsBrowserViewModel.MaxRows, browser.TotalRows);
        Assert.Equal(CharacterRefsBrowserViewModel.MaxRows, browser.Rows.Count);
        Assert.Equal(capped, browser.StatusMessage!.Contains("first", StringComparison.Ordinal));
    }
}

/// <summary>Browse Localization with a secondary language, on the live game data.</summary>
[Collection(LiveEditGroup.Name)]
public sealed class LocalizationSearchTests(GameDataFixture game)
{
    private const string Chinese = "zho-tw";
    private const string Korean = "kor";

    /// <summary>Run <paramref name="body"/> with <paramref name="language"/> as the secondary one; the provider is shared.</summary>
    private void WithSecondary(string language, Action<LocalizationProvider, LocalizationSearchViewModel> body)
    {
        if (game.Localization is not { } localization) return;
        localization.SecondaryLanguage = language;
        try
        {
            Assert.Equal(language, localization.SecondaryLanguage);
            body(localization, new LocalizationSearchViewModel(localization));
        }
        finally
        {
            localization.SecondaryLanguage = null;
        }
    }

    /// <summary>
    /// Entries that sit at another index in the second table are the ones a
    /// pairing by position would get wrong. The Korean table has them; the
    /// Chinese one lists its keys in the English order.
    /// </summary>
    [Fact]
    public void Rows_PairTheTwoLanguagesByKey() => WithSecondary(Korean, (localization, browser) =>
    {
        var count = localization.EntryCount;
        var shifted = Enumerable.Range(0, count)
            .Where(i => localization.GetEntry(i) is { } e && localization.GetEntry(i, Korean)?.Key != e.Key)
            .Select(i => localization.GetEntry(i)!.Value.Key)
            .Take(10).ToList();
        Assert.NotEmpty(shifted);
        var spread = Enumerable.Range(0, 10).Select(i => localization.GetEntry(i * (count / 10))!.Value.Key);
        var found = 0;
        foreach (var key in shifted.Concat(spread).ToList())
        {
            browser.SearchText = key;
            // A short key is part of many others and can fall past the cap.
            if (browser.Results.FirstOrDefault(r => r.Key == key) is not { } row) continue;
            found++;
            Assert.Equal(localization.Lookup(key), row.Value);
            Assert.Equal(localization.Lookup(key, Korean), row.Value2);
        }
        Assert.True(found >= 5, $"only {found} of the sampled keys were listed");
    });

    [Fact]
    public void Search_FindsARowByItsChineseText_AndNeverPassesTheCap() => WithSecondary(Chinese, (localization, browser) =>
    {
        Assert.Equal(LocalizationSearchViewModel.MaxResults, browser.Results.Count);
        var row = browser.Results.Last(r => r.Value2 is { Length: > 3 } z && z != r.Value && z.Any(c => c > 0x4E00));

        browser.SearchText = row.Value2;

        Assert.Contains(row, browser.Results);
        Assert.InRange(browser.Results.Count, 1, LocalizationSearchViewModel.MaxResults);
        Assert.All(browser.Results, r => Assert.Contains(row.Value2!, r.Value2!, StringComparison.OrdinalIgnoreCase));

        browser.SearchText = "a";
        Assert.Equal(LocalizationSearchViewModel.MaxResults, browser.Results.Count);
    });
}
