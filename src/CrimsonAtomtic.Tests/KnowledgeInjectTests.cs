using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Learning knowledge (<see cref="MainWindowViewModel.LearnKnowledgeAsync"/>)
/// on a copy of a live save. Every key is cloned from element 0 and patched in
/// one deferred batch, so a key that fails must not leave a second element 0.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class KnowledgeInjectTests(GameDataFixture game)
{
    private sealed class Harness(ScratchSave save, NativeSaveLoader native, FaultInjectingLoader loader,
        MainWindowViewModel vm) : IDisposable
    {
        public ScratchSave Save { get; } = save;

        public FaultInjectingLoader Loader { get; } = loader;

        public MainWindowViewModel Vm { get; } = vm;

        public int Block { get; } = vm.Summary!.Blocks.First(b => b.ClassName == SaveSchemaNames.KnowledgeSaveData).Index;

        public DecodedFieldRow List(ISaveLoader? loader = null) =>
            LiveEdit.Field((loader ?? Loader).LoadBlockDetails(Save.Path, Block), SaveSchemaNames.List);

        /// <summary>The list after a write to disk and a fresh load.</summary>
        public IReadOnlyList<BlockDetails> ListOnDisk()
        {
            var (fresh, _) = LiveEdit.WriteAndReload(Loader, Save);
            using (fresh)
            {
                return List(fresh).Elements!;
            }
        }

        public void Dispose()
        {
            native.Dispose();
            Save.Dispose();
        }
    }

    private async Task<Harness?> OpenAsync()
    {
        if (game.Localization is not { } localization || LiveSaves.Newest() is not { } live)
        {
            return null;
        }
        var save = new ScratchSave(live);
        var native = new NativeSaveLoader();
        var loader = new FaultInjectingLoader(native);
        return new Harness(save, native, loader, await LiveEdit.OpenMainAsync(loader, localization, save));
    }

    /// <summary>Knowledge keys of the game data the save has not learned, in ascending order.</summary>
    private List<uint> Unlearned(Harness h, int count)
    {
        var learned = h.Vm.GetLearnedKnowledgeKeys();
        Assert.NotNull(learned);
        var keys = game.Localization!.EnumerateKnowledgeByNamePrefix("Knowledge_")
            .Select(e => e.KnowledgeKey)
            .Where(k => !learned.Contains(k))
            .Distinct()
            .Order()
            .Take(count)
            .ToList();
        Assert.Equal(count, keys.Count);
        return keys;
    }

    private static void AssertLearned(BlockDetails element, uint key, BlockDetails template)
    {
        Assert.Equal(key, LiveEdit.Scalar(element, SaveSchemaNames.Key));
        Assert.Equal(0, LiveEdit.Scalar(element, SaveSchemaNames.LearnedFieldTime));
        Assert.Equal(0, LiveEdit.Scalar(element, SaveSchemaNames.IsNewMark));
        Assert.Subset(
            new HashSet<string> { SaveSchemaNames.Key, SaveSchemaNames.LearnedFieldTime, SaveSchemaNames.IsNewMark },
            LiveEdit.ChangedFields(template, element).ToHashSet());
    }

    [Fact]
    public async Task Learn_AppendsOneElementPerKeyAndKeepsTheOthers()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var before = h.List().Elements!;
        var keys = Unlearned(h, 12);

        // Unsorted and repeated, as a selection may be.
        var (ok, applied, message) = await h.Vm.LearnKnowledgeAsync([.. keys.AsEnumerable().Reverse(), keys[3]]);

        Assert.True(ok, message);
        Assert.Equal(keys.Count, applied);
        Assert.True(h.Vm.IsDirty);
        Assert.Equal(1, h.Vm.Journal.Count);
        Assert.Equal(1, h.Loader.Count(nameof(ISaveLoader.RunDeferred)));

        var after = h.ListOnDisk();
        Assert.Equal(before.Count + keys.Count, after.Count);
        Assert.Equal(before.Select(LiveEdit.Dump), after.Take(before.Count).Select(LiveEdit.Dump));
        for (var i = 0; i < keys.Count; i++)
        {
            AssertLearned(after[before.Count + i], keys[i], before[0]);
        }
    }

    [Fact]
    public async Task Learn_OfWhatIsAlreadyLearned_WritesNothing()
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var keys = Unlearned(h, 2);
        await h.Vm.LearnKnowledgeAsync(keys);
        var count = h.List().Elements!.Count;
        var version = h.Loader.GetMutationVersion();

        var (ok, applied, _) = await h.Vm.LearnKnowledgeAsync(keys);

        Assert.True(ok);
        Assert.Equal(0, applied);
        Assert.Equal(version, h.Loader.GetMutationVersion());
        Assert.Equal(count, h.List().Elements!.Count);
    }

    /// <summary>
    /// A template field that is absent has no bytes to overwrite; the copy has
    /// to get it promoted rather than fail the whole inject.
    /// </summary>
    [Theory]
    [InlineData(SaveSchemaNames.IsNewMark)]
    [InlineData(SaveSchemaNames.LearnedFieldTime)]
    public async Task Learn_FromATemplateWithAnAbsentField_PromotesIt(string absent)
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var list = h.List();
        PathStep[] first = [new((uint)list.FieldIndex, 0)];
        h.Loader.SetScalarFieldPresent(h.Block, first,
            LiveEdit.Field(list.Elements![0], absent).FieldIndex, makePresent: false, []);
        Assert.False(LiveEdit.Field(h.List().Elements![0], absent).Present);
        var before = h.List().Elements!;
        var keys = Unlearned(h, 3);

        var (ok, applied, message) = await h.Vm.LearnKnowledgeAsync(keys);

        Assert.True(ok, message);
        Assert.Equal(keys.Count, applied);
        var after = h.ListOnDisk();
        Assert.Equal(before.Count + keys.Count, after.Count);
        Assert.False(LiveEdit.Field(after[0], absent).Present);
        for (var i = 0; i < keys.Count; i++)
        {
            AssertLearned(after[before.Count + i], keys[i], before[0]);
        }
    }

    /// <summary>
    /// The keys before a failing one are kept, whole, and nothing of the
    /// failing one: not even a copy of element 0.
    /// </summary>
    [Theory]
    [InlineData(nameof(ISaveLoader.ListCloneElement), 3, 2)]
    // Three field writes per key: the third key's _key, then its _isNewMark.
    [InlineData(nameof(ISaveLoader.SetScalarField), 7, 2)]
    [InlineData(nameof(ISaveLoader.SetScalarField), 9, 2)]
    [InlineData(nameof(ISaveLoader.SetScalarField), 1, 0)]
    [InlineData(FaultInjectingLoader.Commit, 1, 0)]
    public async Task Learn_ThatFails_KeepsTheWholeKeysBeforeTheFailure(string failingOp, int ordinal, int kept)
    {
        using var h = await OpenAsync();
        if (h is null) return;
        var before = h.List().Elements!;
        var keys = Unlearned(h, 5);
        h.Loader.Fail = c => c.Op == failingOp && c.Ordinal == ordinal;

        var (ok, applied, message) = await h.Vm.LearnKnowledgeAsync(keys);

        Assert.False(ok);
        Assert.Equal(1, h.Loader.Injected);
        Assert.Contains(h.Loader.ErrorCodeName, message, StringComparison.Ordinal);
        Assert.Equal(kept, applied);
        Assert.Equal(kept > 0, h.Vm.IsDirty);
        Assert.Equal(kept > 0 ? 1 : 0, h.Vm.Journal.Count);

        var after = h.ListOnDisk();
        Assert.Equal(before.Count + kept, after.Count);
        Assert.Equal(before.Select(LiveEdit.Dump), after.Take(before.Count).Select(LiveEdit.Dump));
        for (var i = 0; i < kept; i++)
        {
            AssertLearned(after[before.Count + i], keys[i], before[0]);
        }

        // The rest can be learned afterwards, each once.
        (ok, applied, message) = await h.Vm.LearnKnowledgeAsync(keys);
        Assert.True(ok, message);
        Assert.Equal(keys.Count - kept, applied);
        Assert.Equal(before.Count + keys.Count, h.List().Elements!.Count);
    }

    [Fact]
    public async Task Learn_WithNoSaveOpen_IsRefused()
    {
        if (game.Localization is not { } localization) return;
        using var native = new NativeSaveLoader();
        var dir = Directory.CreateTempSubdirectory("crimson-live-edit-").FullName;
        try
        {
            var vm = LiveEdit.NewMain(native, localization, dir);

            var (ok, applied, _) = await vm.LearnKnowledgeAsync([1u]);

            Assert.False(ok);
            Assert.Equal(0, applied);
            Assert.False(vm.HasUnsavedChanges);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
