using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.ViewModels;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// A scratch copy of the newest test save opened in a main window view-model,
/// over a loader whose calls can be made to fail, for the tests of the tools
/// that edit mounts, mercenaries, factions and contributions.
/// </summary>
internal sealed class WorldEditSession : IDisposable
{
    private readonly NativeSaveLoader _native;

    private WorldEditSession(ScratchSave save, NativeSaveLoader native, FaultInjectingLoader loader, MainWindowViewModel vm)
    {
        Save = save;
        _native = native;
        Loader = loader;
        Vm = vm;
    }

    public ScratchSave Save { get; }

    public FaultInjectingLoader Loader { get; }

    public MainWindowViewModel Vm { get; }

    public IReadOnlyList<BlockSummary> Blocks => Vm.Summary!.Blocks;

    /// <summary>Null, for the test to skip, without a test save or a game install.</summary>
    public static async Task<WorldEditSession?> OpenAsync(GameDataFixture game)
    {
        if (game.Localization is not { } localization || TestSaves.Newest() is not { } live)
        {
            return null;
        }
        var save = new ScratchSave(live);
        var native = new NativeSaveLoader();
        var loader = new FaultInjectingLoader(native);
        return new WorldEditSession(save, native, loader, await LiveEdit.OpenMainAsync(loader, localization, save));
    }

    /// <summary>The first block of <paramref name="className"/>, as <paramref name="loader"/> (by default the session's) has it.</summary>
    public BlockDetails Block(string className, ISaveLoader? loader = null) =>
        (loader ?? Loader).LoadBlockDetails(Save.Path, BlockIndex(className));

    public int BlockIndex(string className) => Blocks.First(b => b.ClassName == className).Index;

    /// <summary>
    /// Take the edits so far as saved, so that a test which prepares the save
    /// through the editor sees only what the step under test reports.
    /// </summary>
    public void ForgetEdits()
    {
        Vm.IsDirty = false;
        Vm.Journal.Clear();
    }

    public void Dispose()
    {
        _native.Dispose();
        Save.Dispose();
    }
}
