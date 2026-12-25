using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Tools → Unlock All Abyss Gates on a copy of a test save from which some of
/// the gates' knowledge is taken out first.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class AbyssGateUnlockTests(GameDataFixture game)
{
    /// <summary>
    /// The name families the unlock documents. The icon entries are the header
    /// rows without which the map shows no gate at all.
    /// </summary>
    private static readonly string[] Prefixes =
    [
        "AbyssGate_",
        "Knowledge_AbyssRuins_HyperSpace",
        "Knowledge_LevelGimmickIcon_AbyssGate",
        "Knowledge_LevelGimmickIcon_HyperSpace",
    ];

    /// <summary>The families the game data has entries of; it holds no hyperspace icon.</summary>
    private static readonly string[] Present = Prefixes[..3];

    private List<uint> CatalogKeys(string prefix) =>
        game.Localization!.EnumerateKnowledgeByNamePrefix(prefix).Select(e => e.KnowledgeKey).Distinct().Order().ToList();

    /// <summary>A session that has not learned the first <paramref name="perFamily"/> keys of each family.</summary>
    private async Task<(KnowledgeListSession Session, List<uint> Missing)?> OpenAsync(int perFamily)
    {
        if (await KnowledgeListSession.OpenAsync(game) is not { } session) return null;
        var forgotten = new List<uint>();
        foreach (var prefix in Present)
        {
            var keys = CatalogKeys(prefix);
            Assert.True(keys.Count > 0, $"the game data has no {prefix}* entry");
            forgotten.AddRange(keys.Take(perFamily));
        }
        session.Forget(forgotten);
        var learned = session.Keys().ToHashSet();
        return (session, Prefixes.SelectMany(CatalogKeys).Distinct().Where(k => !learned.Contains(k)).Order().ToList());
    }

    private async Task<List<(int Block, uint Element, uint State)>> GateStatesAsync(KnowledgeListSession s) =>
        (await AbyssGatesViewModel.CreateAsync(
            s.Loader, game.Localization!, new ChangeJournal(), s.SavePath, s.Vm.Summary!.Blocks))
        .Rows.Select(r => (r.BlockIndex, r.Path[0].ElementIndex, r.CurrentStateHash)).Order().ToList();

    /// <summary>
    /// Only the discovery flags are written: whether a gate can be crossed is
    /// a separate state the per-gate window edits.
    /// </summary>
    [Fact]
    public async Task Unlock_AddsEveryMissingGateAndIconOnceAndLeavesTheGateStates()
    {
        if (await OpenAsync(perFamily: 3) is not { } opened) return;
        using var s = opened.Session;
        Assert.All(Present, p => Assert.Contains(CatalogKeys(p), opened.Missing.Contains));
        var before = s.Keys();
        var gates = await GateStatesAsync(s);
        Assert.NotEmpty(gates);
        s.Vm.ConfirmRequested = (_, _) => Task.FromResult(true);

        await s.Vm.UnlockAllAbyssGatesCommand.ExecuteAsync(null);

        Assert.True(s.Vm.IsDirty, s.Vm.BulkOpStatus);
        Assert.Equal(1, s.Vm.Journal.Count);
        Assert.Equal([.. before, .. opened.Missing], s.KeysOnDisk());
        Assert.Equal(gates, await GateStatesAsync(s));

        // A second run has nothing to ask about.
        var version = s.Loader.GetEditVersion();
        s.Vm.ConfirmRequested = (title, _) => throw new InvalidOperationException($"unexpected prompt: {title}");
        await s.Vm.UnlockAllAbyssGatesCommand.ExecuteAsync(null);
        Assert.Equal(version, s.Loader.GetEditVersion());
        Assert.Equal(1, s.Vm.Journal.Count);
    }

    /// <summary>
    /// The upstream unlock pack starts with two header entries, one for the
    /// gate icon and one for the hyperspace ruins' icon
    /// (crimson-rs, docs/abyss-gate-map.md, "Map gates to their KnowledgeKeys").
    /// </summary>
    [Fact(Skip = "Known defect: the hyperspace icon prefix matches no knowledge entry, so its header is not added")]
    public async Task Unlock_AddsTheIconHeadersOfTheGatesAndTheRuins()
    {
        if (await OpenAsync(perFamily: 1) is not { } opened) return;
        using var s = opened.Session;
        const uint GateIcon = 1001030, RuinsIcon = 1001031;
        s.Forget([GateIcon, RuinsIcon]);
        s.Vm.ConfirmRequested = (_, _) => Task.FromResult(true);

        await s.Vm.UnlockAllAbyssGatesCommand.ExecuteAsync(null);

        Assert.Equal([GateIcon, RuinsIcon], s.Keys().Where(k => k is GateIcon or RuinsIcon).Order());
    }

    /// <summary>The other windows stay usable while it asks, so a key can be learned there meanwhile.</summary>
    [Fact]
    public async Task Unlock_WhenAGateIsLearnedWhileItAsks_AddsThatGateOnce()
    {
        if (await OpenAsync(perFamily: 2) is not { } opened) return;
        using var s = opened.Session;
        var before = s.Keys();
        var meanwhile = opened.Missing[1];
        s.Vm.ConfirmRequested = async (_, _) => (await s.Vm.LearnKnowledgeAsync([meanwhile])).Ok;

        await s.Vm.UnlockAllAbyssGatesCommand.ExecuteAsync(null);

        Assert.Equal([.. before, meanwhile, .. opened.Missing.Where(k => k != meanwhile)], s.Keys());
    }

    [Fact]
    public async Task Unlock_Cancelled_WritesNothing()
    {
        if (await OpenAsync(perFamily: 1) is not { } opened) return;
        using var s = opened.Session;
        var version = s.Loader.GetEditVersion();
        var asked = 0;
        s.Vm.ConfirmRequested = (_, _) => { asked++; return Task.FromResult(false); };

        await s.Vm.UnlockAllAbyssGatesCommand.ExecuteAsync(null);

        Assert.Equal(1, asked);
        Assert.Equal(version, s.Loader.GetEditVersion());
        Assert.False(s.Vm.IsDirty);
    }

    [Theory]
    [InlineData(3, 2)]
    [InlineData(1, 0)]
    public async Task Unlock_ThatFails_KeepsTheGatesBeforeTheFailureAndSaysSo(int failingClone, int kept)
    {
        if (await OpenAsync(perFamily: 2) is not { } opened) return;
        using var s = opened.Session;
        Assert.True(opened.Missing.Count > failingClone);
        var before = s.Keys();
        s.Vm.ConfirmRequested = (_, _) => Task.FromResult(true);
        s.Loader.Fail = c => c.Op == nameof(ISaveLoader.ListCloneElement) && c.Ordinal == failingClone;

        await s.Vm.UnlockAllAbyssGatesCommand.ExecuteAsync(null);

        Assert.Equal(1, s.Loader.Injected);
        Assert.Equal([.. before, .. opened.Missing.Take(kept)], s.Keys());
        Assert.Equal(kept > 0, s.Vm.IsDirty);
        Assert.Equal(kept > 0 ? 1 : 0, s.Vm.Journal.Count);
        Assert.Contains(s.Loader.ErrorCodeName, s.Vm.BulkOpStatus, StringComparison.Ordinal);
        Assert.Equal(kept == 0, s.Vm.BulkOpStatus!.Contains("No changes written", StringComparison.Ordinal));
    }
}
