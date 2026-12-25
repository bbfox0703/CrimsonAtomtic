using System.Globalization;
using CrimsonAtomtic.Core;
using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// A scratch copy of the newest test save open in a main window view-model,
/// with the steps a user takes in its inventory and a record of what the
/// window asked.
/// </summary>
internal sealed class MainWindowSession : IDisposable
{
    public static readonly DateTime Written = new(2025, 3, 4, 5, 6, 7, DateTimeKind.Utc);

    private readonly NativeSaveLoader _native;

    private MainWindowSession(ScratchSave save, NativeSaveLoader native, FaultInjectingLoader loader, MainWindowViewModel vm)
    {
        Save = save;
        _native = native;
        Loader = loader;
        Vm = vm;
    }

    public ScratchSave Save { get; }

    public FaultInjectingLoader Loader { get; }

    public MainWindowViewModel Vm { get; }

    // Not the scratch copy once Save As or a restore moved the document.
    private string OpenPath => Vm.LoadedPath!;

    /// <summary>The title of every confirmation asked since <see cref="Answer"/> cleared it.</summary>
    public List<string> Asked { get; } = [];

    /// <summary>
    /// Null on a machine without a test save or an install. <paramref name="paths"/>
    /// builds the platform paths off the scratch copy; the default knows no launcher.
    /// </summary>
    public static async Task<MainWindowSession?> OpenAsync(
        GameDataFixture game, Func<ScratchSave, IPlatformPaths>? paths = null)
    {
        if (game.Localization is not { } localization || TestSaves.Newest() is not { } live)
        {
            return null;
        }
        var save = new ScratchSave(live);
        File.SetLastWriteTimeUtc(save.Path, Written);
        var native = new NativeSaveLoader();
        var loader = new FaultInjectingLoader(native);
        var platform = paths?.Invoke(save) ?? new ScratchPlatformPaths(save.AppData);
        var vm = new MainWindowViewModel(loader, platform, localization, new SaveBackupService(platform),
            new UiLanguageService(new Avalonia.Application()));
        await vm.LoadSaveCommand.ExecuteAsync(save.Path);
        return new MainWindowSession(save, native, loader, vm);
    }

    /// <summary>Answer every confirmation with <paramref name="yes"/> and count from zero.</summary>
    public void Answer(bool yes)
    {
        Asked.Clear();
        Vm.ConfirmRequested = (title, _) =>
        {
            Asked.Add(title);
            return Task.FromResult(yes);
        };
    }

    public FieldRowViewModel Row(string field) => Vm.VisibleFields.Single(f => f.Name == field);

    /// <summary>The inventory item <paramref name="rec"/> addresses, as the loader holds it.</summary>
    public BlockDetails ItemOf(InventoryItemRecord rec) => ItemOf(Loader, OpenPath, rec);

    public static BlockDetails ItemOf(ISaveLoader loader, string path, InventoryItemRecord rec) =>
        BagOf(loader, path, rec).Elements![(int)rec.ItemElementIndex];

    /// <summary>The item list that holds <paramref name="rec"/>.</summary>
    public DecodedFieldRow BagOf(InventoryItemRecord rec) => BagOf(Loader, OpenPath, rec);

    private static DecodedFieldRow BagOf(ISaveLoader loader, string path, InventoryItemRecord rec) =>
        LiveEdit.Field(LiveEdit.Field(loader.LoadBlockDetails(path, (int)rec.BlockIndex), SaveSchemaNames.InventoryList)
            .Elements![(int)rec.InventoryElementIndex], SaveSchemaNames.ItemList);

    /// <summary>
    /// The second item of a bag that holds at least three, so that removing
    /// the first one leaves another item at the second one's old index.
    /// </summary>
    public InventoryItemRecord SecondItemOfABag()
    {
        var bag = Loader.ListInventoryItems(out _)
            .GroupBy(r => (r.BlockIndex, r.InventoryElementIndex))
            .First(g => g.Count() >= 3);
        return bag.Single(r => r.ItemElementIndex == 1);
    }

    /// <summary>Remove the first item of <paramref name="rec"/>'s bag the way a tool window does: through the loader alone.</summary>
    public void RemoveFirstItemElsewhere(InventoryItemRecord rec)
    {
        var inventory = LiveEdit.Field(Loader.LoadBlockDetails(OpenPath, (int)rec.BlockIndex), SaveSchemaNames.InventoryList);
        Loader.ListRemoveElement((int)rec.BlockIndex,
            [new PathStep((uint)inventory.FieldIndex, rec.InventoryElementIndex)], BagOf(rec).FieldIndex, 0);
    }

    /// <summary>The inventory block's whole content, for a before and after comparison.</summary>
    public string DumpInventory(InventoryItemRecord rec) =>
        LiveEdit.Dump(Loader.LoadBlockDetails(OpenPath, (int)rec.BlockIndex));

    /// <summary>Open the list of the bag that holds <paramref name="rec"/>.</summary>
    public async Task ShowBagAsync(InventoryItemRecord rec)
    {
        await Vm.NavigateToInventoryItemAsync(rec);
        Vm.NavigateToDepthCommand.Execute(3);
        Assert.True(Vm.IsShowingElements);
        Assert.Equal(BagOf(rec).Elements!.Count, Vm.VisibleElements.Count);
    }

    /// <summary>A length-changing edit by the user's own steps: remove an inventory item.</summary>
    public async Task RemoveAnItemAsync()
    {
        Vm.ConfirmRequested = (_, _) => Task.FromResult(true);
        await ShowBagAsync(Loader.ListInventoryItems(out _)[0]);
        await Vm.RemoveElementCommand.ExecuteAsync(Vm.VisibleElements[0]);
        Assert.True(Loader.HasStructuralEdit);
        Assert.True(Vm.HasUnsavedChanges);
    }

    /// <summary>Raise one item's stack count by the user's own steps; an in-place edit.</summary>
    public async Task<(InventoryItemRecord Item, ulong Count)> RaiseAStackAsync()
    {
        var item = Loader.ListInventoryItems(out _).First(r => r.StackCount > 0);
        await Vm.NavigateToInventoryItemAsync(item);
        var row = Row(SaveSchemaNames.StackCount);
        row.RawText = (item.StackCount + 1).ToString(CultureInfo.InvariantCulture);
        await Vm.CommitFieldEditCommand.ExecuteAsync(row);
        Assert.Null(row.EditError);
        return (item, item.StackCount + 1);
    }

    /// <summary>What the file at <paramref name="path"/> holds as <paramref name="item"/>'s stack count.</summary>
    public static long StackOnDisk(string path, InventoryItemRecord item)
    {
        using var fresh = new NativeSaveLoader();
        Assert.True(fresh.Load(path).HmacOk);
        return LiveEdit.Scalar(ItemOf(fresh, path, item), SaveSchemaNames.StackCount);
    }

    public void AssertNothingEdited()
    {
        Assert.False(Vm.HasUnsavedChanges);
        Assert.Equal(0, Vm.Journal.Count);
    }

    public void Dispose()
    {
        _native.Dispose();
        Save.Dispose();
    }
}
