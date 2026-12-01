using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// What the socket editor refuses, repairs and rolls back
/// (<see cref="SocketEditorViewModel"/>): the stale-snapshot gate, re-picking
/// the gem a closed socket already holds, and a gem or a whole Apply-Set that
/// fails. <see cref="SocketEditorTests"/> covers the writes that succeed.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class SocketEditorWriteTests(GameDataFixture game)
{
    private sealed class Harness(ScratchSave save, NativeSaveLoader native) : IDisposable
    {
        public ScratchSave Save { get; } = save;

        public FaultInjectingLoader Loader { get; } = new(native);

        public ChangeJournal Journal { get; } = new();

        public SocketEditorViewModel Vm { get; set; } = null!;

        public BlockDetails Item(SocketRow row) => LiveEdit.Walk(Loader, Save.Path, row.BlockIndex, ItemPath(row));

        public void Dispose()
        {
            native.Dispose();
            Save.Dispose();
        }
    }

    private static PathStep[] ItemPath(SocketRow row) =>
    [
        new((uint)row.InventoryListFieldIdx, (uint)row.BagIndex),
        new((uint)row.ItemListFieldIdx, (uint)row.ItemIndex),
    ];

    /// <summary>
    /// The editor over the newest save that satisfies <paramref name="wanted"/>,
    /// or null to skip. <paramref name="prepare"/> shapes the save before the
    /// editor is built, from the rows of a first look at it.
    /// </summary>
    private Harness? Open(Func<SocketEditorViewModel, bool> wanted, Action<Harness, SocketEditorViewModel>? prepare = null)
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
            var h = new Harness(save, native);
            if (SocketEditorViewModel.TryCreate(h.Loader, localization, new ChangeJournal(), save.Path) is { } look
                && wanted(look))
            {
                prepare?.Invoke(h, look);
                h.Vm = SocketEditorViewModel.TryCreate(h.Loader, localization, h.Journal, save.Path)!;
                return h;
            }
            h.Dispose();
        }
        return null;
    }

    private (uint Durable, uint Durationless) Gems()
    {
        var localization = game.Localization!;
        uint? durable = null, durationless = null;
        foreach (var gem in BuiltInGemSets.All.SelectMany(s => s.GemKeys)
                     .Concat(localization.EnumerateItemsByCategory(2501)))
        {
            if (localization.IsGem(gem) != true || localization.LookupItemInfoSummary(gem) is not { } info)
            {
                continue;
            }
            if (info.MaxEndurance == ushort.MaxValue)
            {
                durationless ??= gem;
            }
            else
            {
                durable ??= gem;
            }
        }
        Assert.NotNull(durable);
        Assert.NotNull(durationless);
        return (durable.Value, durationless.Value);
    }

    private static SocketRow? ClosedEmpty(SocketEditorViewModel vm) =>
        vm.Sockets.FirstOrDefault(r => r is { ValidSocketCountPresent: false, IsFilled: false, SocketIndex: 0 });

    /// <summary>A filled socket of an item that has another, empty, one.</summary>
    private static SocketRow? Filled(SocketEditorViewModel vm) =>
        vm.Sockets.FirstOrDefault(r => r.IsFilled && r.ValidSocketCountPresent
            && vm.Sockets.Any(o => o.ItemIdentity == r.ItemIdentity && !o.IsFilled));

    private static SocketRow Same(SocketEditorViewModel vm, SocketRow row) =>
        vm.Sockets.Single(r => r.ItemIdentity == row.ItemIdentity && r.SocketIndex == row.SocketIndex);

    // ── The stale gate ──────────────────────────────────────────────

    [Fact]
    public async Task EveryWriteIsRefusedOnceTheSaveChangedElsewhere()
    {
        using var h = Open(vm => ClosedEmpty(vm) is not null && Filled(vm) is not null);
        if (h is null) return;
        var (durable, _) = Gems();
        var empty = ClosedEmpty(h.Vm)!;
        var filled = Filled(h.Vm)!;
        var before = (Empty: LiveEdit.Dump(h.Item(empty)), Filled: LiveEdit.Dump(h.Item(filled)));
        LiveEdit.TouchElsewhere(h.Loader, h.Save.Path);
        var version = h.Loader.GetMutationVersion();

        Assert.Equal(GemPickResult.Failed, await h.Vm.ApplyGemPickAsync(empty, durable));
        Assert.NotNull(empty.LastError);
        Assert.False(empty.IsFilled);

        Assert.Equal(GemPickResult.Failed, await h.Vm.ApplyGemPickAsync(filled, filled.CurrentGemKey == durable ? Gems().Durationless : durable));

        filled.LastError = null;
        await filled.ClearGemCommand.ExecuteAsync(null);
        Assert.NotNull(filled.LastError);
        Assert.True(filled.IsFilled);

        h.Vm.SelectedTarget = h.Vm.ApplySetTargets.First(t => t.ItemIdentity == empty.ItemIdentity);
        h.Vm.SelectedSet = new GemSetOption("test", [durable], "test");
        await h.Vm.ApplyGemSetCommand.ExecuteAsync(null);

        Assert.Equal(version, h.Loader.GetMutationVersion());
        Assert.Equal(before, (LiveEdit.Dump(h.Item(empty)), LiveEdit.Dump(h.Item(filled))));
        Assert.False(h.Vm.IsDirty);
        Assert.Equal(0, h.Journal.Count);
        Assert.Contains("another window", h.Vm.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheEditorsOwnWritesDoNotMakeItStale()
    {
        using var h = Open(vm => ClosedEmpty(vm) is not null);
        if (h is null) return;
        var (durable, durationless) = Gems();
        var row = ClosedEmpty(h.Vm)!;

        Assert.Equal(GemPickResult.Changed, await h.Vm.ApplyGemPickAsync(row, durable));
        Assert.Equal(GemPickResult.Changed, await h.Vm.ApplyGemPickAsync(row, durationless));
        await row.ClearGemCommand.ExecuteAsync(null);
        Assert.False(row.IsFilled);
        h.Vm.SelectedTarget = h.Vm.ApplySetTargets.First(t => t.ItemIdentity == row.ItemIdentity);
        h.Vm.SelectedSet = new GemSetOption("test", [durable], "test");
        await h.Vm.ApplyGemSetCommand.ExecuteAsync(null);
        Assert.Equal(durable, row.CurrentGemKey);
        Assert.Equal(GemPickResult.Changed, await h.Vm.ApplyGemPickAsync(row, durationless));

        Assert.Equal(5, h.Journal.Count);
        var (fresh, _) = LiveEdit.WriteAndReload(h.Loader, h.Save);
        using (fresh)
        {
            var item = LiveEdit.Walk(fresh, h.Save.Path, row.BlockIndex, ItemPath(row));
            var socket = LiveEdit.Field(item, SaveSchemaNames.SocketSaveDataList).Elements![0];
            Assert.Equal(durationless, LiveEdit.Scalar(socket, SaveSchemaNames.ItemKey));
            // A swapped gem carries its own durability, not the old gem's.
            Assert.Equal(ushort.MaxValue, LiveEdit.Scalar(socket, SaveSchemaNames.CurrentEndurance));
        }
    }

    // ── Re-picking the gem a closed socket holds ────────────────────

    /// <summary>Shape the item so its filled sockets lie outside the opened window.</summary>
    private static void CloseSockets(Harness h, SocketRow row, bool makeAbsent)
    {
        var count = LiveEdit.Field(h.Item(row), SaveSchemaNames.ValidSocketCount);
        h.Loader.SetScalarFieldPresent(row.BlockIndex, ItemPath(row), count.FieldIndex, makePresent: !makeAbsent,
            makeAbsent ? [] : [0]);
        Assert.Equal(!makeAbsent, LiveEdit.Field(h.Item(row), SaveSchemaNames.ValidSocketCount).Present);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SameGemOnAClosedSocket_OpensItAndCountsAsAnEdit(bool countAbsent)
    {
        SocketRow? broken = null;
        using var h = Open(vm => (broken = Filled(vm)) is not null, (hh, _) => CloseSockets(hh, broken!, countAbsent));
        if (h is null) return;
        var row = Same(h.Vm, broken!);
        Assert.True(row.SocketIndex >= row.CurrentValidSocketCount);
        var socketsBefore = LiveEdit.Field(h.Item(row), SaveSchemaNames.SocketSaveDataList).Elements!
            .Select(LiveEdit.Dump).ToList();

        Assert.Equal(GemPickResult.Changed, await h.Vm.ApplyGemPickAsync(row, row.CurrentGemKey));

        Assert.Null(row.LastError);
        Assert.True(h.Vm.IsDirty);
        Assert.Equal(1, h.Journal.Count);
        Assert.Equal(row.SocketIndex + 1, LiveEdit.Scalar(h.Item(row), SaveSchemaNames.ValidSocketCount));
        Assert.Equal(socketsBefore, LiveEdit.Field(h.Item(row), SaveSchemaNames.SocketSaveDataList).Elements!
            .Select(LiveEdit.Dump));

        // The repair was this editor's own write: the next edit goes through.
        var other = h.Vm.Sockets.First(r => r.ItemIdentity == row.ItemIdentity && !r.IsFilled);
        Assert.Equal(GemPickResult.Changed, await h.Vm.ApplyGemPickAsync(other, Gems().Durable));

        var (fresh, _) = LiveEdit.WriteAndReload(h.Loader, h.Save);
        using (fresh)
        {
            var item = LiveEdit.Walk(fresh, h.Save.Path, row.BlockIndex, ItemPath(row));
            Assert.Equal(Math.Max(row.SocketIndex, other.SocketIndex) + 1,
                LiveEdit.Scalar(item, SaveSchemaNames.ValidSocketCount));
        }
    }

    [Fact]
    public async Task SameGemOnAnOpenSocket_WritesNothing()
    {
        using var h = Open(vm => Filled(vm) is { } r && r.SocketIndex < r.CurrentValidSocketCount);
        if (h is null) return;
        var row = Filled(h.Vm)!;
        var version = h.Loader.GetMutationVersion();

        Assert.Equal(GemPickResult.NoChange, await h.Vm.ApplyGemPickAsync(row, row.CurrentGemKey));

        Assert.Equal(version, h.Loader.GetMutationVersion());
        Assert.False(h.Vm.IsDirty);
        Assert.Equal(0, h.Journal.Count);
    }

    /// <summary>A set that only opens sockets still changed the save.</summary>
    [Fact]
    public async Task ApplySet_OfTheGemsAClosedItemHolds_RepairsIt()
    {
        SocketRow? broken = null;
        using var h = Open(vm => (broken = vm.Sockets.FirstOrDefault(r => r is { IsFilled: true, SocketIndex: 0, ValidSocketCountPresent: true })) is not null
                && game.Localization!.IsGem(broken.CurrentGemKey) == true,
            (hh, _) => CloseSockets(hh, broken!, makeAbsent: true));
        if (h is null) return;
        var row = Same(h.Vm, broken!);
        h.Vm.SelectedTarget = h.Vm.ApplySetTargets.First(t => t.ItemIdentity == row.ItemIdentity);
        h.Vm.SelectedSet = new GemSetOption("test", [row.CurrentGemKey], "test");

        await h.Vm.ApplyGemSetCommand.ExecuteAsync(null);

        Assert.Equal(1, LiveEdit.Scalar(h.Item(row), SaveSchemaNames.ValidSocketCount));
        Assert.True(h.Vm.IsDirty);
        Assert.Equal(1, h.Journal.Count);
    }

    // ── Failures ────────────────────────────────────────────────────

    /// <summary>
    /// The socket is opened before the gem goes in. When the gem then fails,
    /// the opened socket stays and is accounted for, and the editor is not
    /// locked out by its own write.
    /// </summary>
    [Fact]
    public async Task Fill_WhoseGemWriteFails_AccountsForTheOpenedSocket()
    {
        using var h = Open(vm => ClosedEmpty(vm) is not null);
        if (h is null) return;
        var row = ClosedEmpty(h.Vm)!;
        h.Loader.Fail = c => c.Op == nameof(ISaveLoader.SetScalarFieldsPresentBatch) && c.Ordinal == 1;

        Assert.Equal(GemPickResult.Failed, await h.Vm.ApplyGemPickAsync(row, Gems().Durable));

        Assert.Equal(1, h.Loader.Injected);
        Assert.NotNull(row.LastError);
        Assert.False(row.IsFilled);
        Assert.Equal(1, LiveEdit.Scalar(h.Item(row), SaveSchemaNames.ValidSocketCount));
        Assert.True(h.Vm.IsDirty);
        Assert.Equal(1, h.Journal.Count);

        Assert.Equal(GemPickResult.Changed, await h.Vm.ApplyGemPickAsync(row, Gems().Durable));
        Assert.Null(row.LastError);
    }

    [Fact]
    public async Task Fill_WhoseSocketCannotBeOpened_WritesNoGem()
    {
        using var h = Open(vm => ClosedEmpty(vm) is not null);
        if (h is null) return;
        var row = ClosedEmpty(h.Vm)!;
        var before = LiveEdit.Dump(h.Item(row));
        h.Loader.Fail = c => c.Op == nameof(ISaveLoader.SetScalarFieldPresent);

        Assert.Equal(GemPickResult.Failed, await h.Vm.ApplyGemPickAsync(row, Gems().Durable));

        Assert.Equal(before, LiveEdit.Dump(h.Item(row)));
        Assert.False(row.IsFilled);
        Assert.False(row.ValidSocketCountPresent);
        Assert.False(h.Vm.IsDirty);
        Assert.Equal(0, h.Journal.Count);
    }

    /// <summary>
    /// Without game data a gem's durability is unknown, so the pick is refused
    /// before anything is written, the socket count included.
    /// </summary>
    [Fact]
    public async Task Fill_WithoutItemInfo_WritesNothing()
    {
        using var h = Open(vm => ClosedEmpty(vm) is not null);
        if (h is null) return;
        using var empty = new LocalizationProvider(new NativePazExtractor());
        var journal = new ChangeJournal();
        var vm = SocketEditorViewModel.TryCreate(h.Loader, empty, journal, h.Save.Path)!;
        var row = ClosedEmpty(vm)!;
        var version = h.Loader.GetMutationVersion();

        Assert.Equal(GemPickResult.Failed, await vm.ApplyGemPickAsync(row, Gems().Durable));

        Assert.NotNull(row.LastError);
        Assert.Equal(version, h.Loader.GetMutationVersion());
        Assert.False(vm.IsDirty);
        Assert.Equal(0, journal.Count);
    }

    /// <summary>
    /// An Apply-Set that fails, at a slot or at the commit, is undone whole:
    /// the save, the rows the grid shows, the journal and the dirty flag all
    /// read as before, and applying again works.
    /// </summary>
    [Theory]
    [InlineData(nameof(ISaveLoader.SetScalarFieldsPresentBatch), 2)]
    [InlineData(FaultInjectingLoader.Commit, 1)]
    public async Task ApplySet_ThatFails_IsUndoneWhole(string failingOp, int ordinal)
    {
        using var h = Open(vm => ClosedEmpty(vm) is { MaxSocketCount: >= 2 });
        if (h is null) return;
        var (durable, durationless) = Gems();
        var row = ClosedEmpty(h.Vm)!;
        var rows = h.Vm.Sockets.Where(r => r.ItemIdentity == row.ItemIdentity).ToList();
        var before = LiveEdit.Dump(h.Item(row));
        h.Vm.SelectedTarget = h.Vm.ApplySetTargets.First(t => t.ItemIdentity == row.ItemIdentity);
        h.Vm.SelectedSet = new GemSetOption("test", [durable, durationless], "test");
        h.Loader.Fail = c => c.Op == failingOp && c.Ordinal == ordinal;

        await h.Vm.ApplyGemSetCommand.ExecuteAsync(null);

        Assert.Equal(1, h.Loader.Injected);
        Assert.Equal(before, LiveEdit.Dump(h.Item(row)));
        Assert.All(rows, r =>
        {
            Assert.False(r.IsFilled);
            Assert.False(r.ValidSocketCountPresent);
            Assert.Equal(0, r.CurrentValidSocketCount);
        });
        Assert.False(h.Vm.IsDirty);
        Assert.Equal(0, h.Journal.Count);
        Assert.Contains("nothing written", h.Vm.StatusMessage, StringComparison.Ordinal);

        await h.Vm.ApplyGemSetCommand.ExecuteAsync(null);
        Assert.Equal([durable, durationless], rows.OrderBy(r => r.SocketIndex).Take(2).Select(r => r.CurrentGemKey));
        Assert.Equal(1, h.Journal.Count);
        Assert.Equal(2, LiveEdit.Scalar(h.Item(row), SaveSchemaNames.ValidSocketCount));
    }

    /// <summary>A set that names something that is not a gem writes none of its gems.</summary>
    [Fact]
    public async Task ApplySet_WithANonGem_WritesNothing()
    {
        using var h = Open(vm => ClosedEmpty(vm) is { MaxSocketCount: >= 2 } r && game.Localization!.IsGem(r.ItemKey) == false);
        if (h is null) return;
        var row = ClosedEmpty(h.Vm)!;
        var before = LiveEdit.Dump(h.Item(row));
        h.Vm.SelectedTarget = h.Vm.ApplySetTargets.First(t => t.ItemIdentity == row.ItemIdentity);
        h.Vm.SelectedSet = new GemSetOption("test", [Gems().Durable, row.ItemKey], "test");

        await h.Vm.ApplyGemSetCommand.ExecuteAsync(null);

        Assert.Equal(before, LiveEdit.Dump(h.Item(row)));
        Assert.False(row.IsFilled);
        Assert.Equal(0, h.Journal.Count);
    }
}
