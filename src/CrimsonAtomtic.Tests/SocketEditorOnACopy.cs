using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// The socket editor over a scratch copy of a test save, with readers that
/// look at the save body instead of the editor's rows.
/// </summary>
internal sealed class SocketEditorOnACopy : IDisposable
{
    private readonly NativeSaveLoader _native;
    private readonly LocalizationProvider _localization;

    private SocketEditorOnACopy(ScratchSave save, NativeSaveLoader native, LocalizationProvider localization)
    {
        Save = save;
        _native = native;
        _localization = localization;
        Loader = new FaultInjectingLoader(native);
        Journal = new ChangeJournal();
        Vm = null!;
    }

    public ScratchSave Save { get; }

    public FaultInjectingLoader Loader { get; }

    public ChangeJournal Journal { get; private set; }

    public SocketEditorViewModel Vm { get; private set; }

    /// <summary>
    /// The editor over the newest save in which <paramref name="pick"/> finds a
    /// socket, or null on a machine without game data or saves. Fails when there
    /// are saves and none has such a socket, so a test never passes for nothing.
    /// <paramref name="prepare"/> shapes the picked item before the editor is built.
    /// </summary>
    public static (SocketEditorOnACopy H, SocketRow Row)? Open(
        LocalizationProvider? localization,
        Func<SocketEditorViewModel, SocketRow?> pick,
        Action<SocketEditorOnACopy, SocketRow>? prepare = null)
    {
        if (localization is null || TestSaves.All().Count == 0)
        {
            return null;
        }
        foreach (var live in TestSaves.All())
        {
            var save = new ScratchSave(live);
            var native = new NativeSaveLoader();
            native.Load(save.Path);
            var h = new SocketEditorOnACopy(save, native, localization);
            h.Build();
            if (h.Vm is not null && pick(h.Vm) is { } row)
            {
                if (prepare is not null)
                {
                    prepare(h, row);
                    h.Build();
                    row = h.Vm.Sockets.Single(r => r.ItemIdentity == row.ItemIdentity && r.SocketIndex == row.SocketIndex);
                }
                return (h, row);
            }
            h.Dispose();
        }
        Assert.Fail("no test save has a socket this test can use");
        return null;
    }

    /// <summary>(Re)build the editor from the save as it is now, with an empty journal.</summary>
    private void Build()
    {
        Journal = new ChangeJournal();
        Vm = SocketEditorViewModel.TryCreate(Loader, _localization, Journal, Save.Path)!;
    }

    public static PathStep[] ItemPath(SocketRow row) =>
    [
        new((uint)row.InventoryListFieldIdx, (uint)row.BagIndex),
        new((uint)row.ItemListFieldIdx, (uint)row.ItemIndex),
    ];

    public static PathStep[] SocketPath(SocketRow row) =>
        [.. ItemPath(row), new((uint)row.SocketListFieldIdx, (uint)row.SocketIndex)];

    public BlockDetails Item(SocketRow row) => LiveEdit.Walk(Loader, Save.Path, row.BlockIndex, ItemPath(row));

    /// <summary>The item after a write to disk and a fresh load.</summary>
    public BlockDetails ItemOnDisk(SocketRow row)
    {
        var (fresh, _) = LiveEdit.WriteAndReload(Loader, Save);
        using (fresh)
        {
            return LiveEdit.Walk(fresh, Save.Path, row.BlockIndex, ItemPath(row));
        }
    }

    public static IReadOnlyList<BlockDetails> SocketsOf(BlockDetails item) =>
        LiveEdit.Field(item, SaveSchemaNames.SocketSaveDataList).Elements!;

    public static long KeyOf(BlockDetails socket) => LiveEdit.Scalar(socket, SaveSchemaNames.ItemKey);

    public static long EnduranceOf(BlockDetails socket) => LiveEdit.Scalar(socket, SaveSchemaNames.CurrentEndurance);

    /// <summary>Overwrite a filled socket behind the editor's back, for <c>prepare</c>.</summary>
    public void PutGem(SocketRow row, uint gem, ushort endurance)
    {
        Loader.SetScalarField(row.BlockIndex, SocketPath(row), row.GemKeyFieldIdx, BitConverter.GetBytes(gem));
        Loader.SetScalarField(row.BlockIndex, SocketPath(row), row.EnduranceFieldIdx, BitConverter.GetBytes(endurance));
    }

    /// <summary>Two different gems that wear out and one that does not.</summary>
    public static (uint DurableA, uint DurableB, ushort MaxB, uint Durationless) Gems(LocalizationProvider localization)
    {
        var gems = BuiltInGemSets.All.SelectMany(s => s.GemKeys).Distinct()
            .Where(k => localization.IsGem(k) == true)
            .Select(k => (Key: k, Max: localization.LookupItemInfoSummary(k)!.Value.MaxEndurance))
            .ToList();
        var durable = gems.Where(g => g.Max != ushort.MaxValue).Take(2).ToList();
        Assert.Equal(2, durable.Count);
        return (durable[0].Key, durable[1].Key, durable[1].Max, gems.First(g => g.Max == ushort.MaxValue).Key);
    }

    public void Dispose()
    {
        _native.Dispose();
        Save.Dispose();
    }
}
