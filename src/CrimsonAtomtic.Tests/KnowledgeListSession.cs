using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// A copy of the newest test save whose knowledge list can be cut back, so a
/// test decides what is unlearned instead of depending on how far the save got.
/// </summary>
internal sealed class KnowledgeListSession : IDisposable
{
    private readonly ScratchSave _save;
    private readonly NativeSaveLoader _native;
    private readonly int _block;

    private KnowledgeListSession(ScratchSave save, NativeSaveLoader native, FaultInjectingLoader loader, MainWindowViewModel vm)
    {
        _save = save;
        _native = native;
        Loader = loader;
        Vm = vm;
        _block = vm.Summary!.Blocks.First(b => b.ClassName == SaveSchemaNames.KnowledgeSaveData).Index;
    }

    public FaultInjectingLoader Loader { get; }

    public MainWindowViewModel Vm { get; }

    public string SavePath => _save.Path;

    /// <summary>Null, so the caller skips, on a machine without an install or a save.</summary>
    public static async Task<KnowledgeListSession?> OpenAsync(GameDataFixture game)
    {
        if (game.Localization is not { } localization || TestSaves.Newest() is not { } live) return null;
        var save = new ScratchSave(live);
        var native = new NativeSaveLoader();
        var loader = new FaultInjectingLoader(native);
        return new KnowledgeListSession(save, native, loader, await LiveEdit.OpenMainAsync(loader, localization, save));
    }

    private DecodedFieldRow List(ISaveLoader loader) =>
        LiveEdit.Field(loader.LoadBlockDetails(_save.Path, _block), SaveSchemaNames.List);

    private static List<uint> KeysOf(DecodedFieldRow list) =>
        list.Elements!.Select(e => (uint)LiveEdit.Scalar(e, SaveSchemaNames.Key)).ToList();

    /// <summary>The learned keys in list order, repeats included.</summary>
    public List<uint> Keys() => KeysOf(List(Loader));

    /// <summary>The learned keys after a write to disk and a fresh load.</summary>
    public List<uint> KeysOnDisk()
    {
        var (fresh, _) = LiveEdit.WriteAndReload(Loader, _save);
        using (fresh)
        {
            return KeysOf(List(fresh));
        }
    }

    /// <summary>Take <paramref name="keys"/> out of the list, past the view-model, so nothing counts as an edit.</summary>
    public void Forget(IEnumerable<uint> keys)
    {
        var gone = keys.ToHashSet();
        var list = List(Loader);
        var ops = KeysOf(list)
            .Select((key, index) => (key, index))
            .Where(e => gone.Contains(e.key))
            // Applied in order, and each removal shifts the elements after it.
            .Reverse()
            .Select(e => new ListRemoveBatchOp(_block, [], list.FieldIndex, e.index))
            .ToList();
        if (ops.Count > 0)
        {
            _native.ListRemoveElementsBatch(ops);
        }
        Assert.DoesNotContain(Keys(), gone.Contains);
    }

    public void Dispose()
    {
        _native.Dispose();
        _save.Dispose();
    }
}
