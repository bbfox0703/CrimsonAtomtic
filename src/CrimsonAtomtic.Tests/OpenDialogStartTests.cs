using CrimsonAtomtic.Core;
using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Avalonia;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Where the Open dialog starts: the launcher last used when its folder is
/// still there, else the one played last, else the launcher's default place;
/// and which opened saves change that preference.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class OpenDialogStartTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("crimson-open-start-").FullName;
    private readonly ConfiguredPaths _paths;
    private readonly LocalizationProvider _localization = new(new NativePazExtractor());

    public OpenDialogStartTests() => _paths = new ConfiguredPaths(Path.Combine(_root, "appdata"));

    public void Dispose()
    {
        // The preference is written in the background, into the folder about to go.
        AppSettingsStore.Flush(TimeSpan.FromSeconds(10));
        _localization.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private MainWindowViewModel NewMain() => new(new OpenOnlyLoader(), _paths, _localization,
        new SaveBackupService(_paths), new UiLanguageService(new Application()));

    private string AddRoot(SavePlatform platform, params string[] users)
    {
        var root = Path.Combine(_root, platform.ToString(), "save");
        Directory.CreateDirectory(root);
        foreach (var user in users)
        {
            Directory.CreateDirectory(Path.Combine(root, user));
        }
        _paths.Roots.Add(new DiscoveredSaveRoot(platform, root, null));
        return root;
    }

    private Task<bool> PreferAsync(string? platform) =>
        AppSettingsStore.UpdateAsync(_paths.LocalAppDataDirectory, s => s with { PreferredPlatform = platform });

    [Theory]
    [InlineData(null, SavePlatform.Epic)]
    [InlineData("Steam", SavePlatform.Steam)]
    [InlineData("Epic", SavePlatform.Epic)]
    [InlineData("GamePass", SavePlatform.Epic)]
    [InlineData("nonsense", SavePlatform.Epic)]
    public async Task ThePreferredLauncherWins_ElseTheOnePlayedLast(string? preferred, SavePlatform expected)
    {
        // Roots are listed most recently played first.
        AddRoot(SavePlatform.Epic);
        AddRoot(SavePlatform.Steam);
        Assert.True(await PreferAsync(preferred));

        Assert.Equal(_paths.Roots.Single(r => r.Platform == expected).RootPath, NewMain().DefaultOpenSaveStartingPath);
    }

    [Fact]
    public async Task WithNoLauncher_ItIsTheDefaultPlace()
    {
        Assert.True(await PreferAsync("Steam"));

        Assert.Equal(_paths.FallbackSaveRoot, NewMain().DefaultOpenSaveStartingPath);
    }

    [Fact]
    public void ASingleUserFolder_IsOpenedDirectly()
    {
        var root = AddRoot(SavePlatform.Steam, "102190433");

        Assert.Equal(Path.Combine(root, "102190433"), NewMain().DefaultOpenSaveStartingPath);
    }

    [Fact]
    public void SeveralUserFolders_LeaveTheChoiceToTheUser()
    {
        var root = AddRoot(SavePlatform.Steam, "1", "2");

        Assert.Equal(root, NewMain().DefaultOpenSaveStartingPath);
    }

    /// <summary>A save opened from an unusual place is a one-off and leaves the preference as it is.</summary>
    [Fact]
    public async Task OpeningASave_PrefersItsLauncher_ButAnUnknownPlaceChangesNothing()
    {
        var epic = Path.Combine(AddRoot(SavePlatform.Epic, "1"), "1", "slot0", "save.save");
        var steam = AddRoot(SavePlatform.Steam);
        Assert.True(await PreferAsync("Steam"));
        var vm = NewMain();
        Assert.Equal(steam, vm.DefaultOpenSaveStartingPath);

        await vm.LoadSaveCommand.ExecuteAsync(epic);
        Assert.Equal(epic, vm.LoadedPath);
        Assert.Equal("Epic", AppSettingsStore.Current(_paths.LocalAppDataDirectory).PreferredPlatform);

        var elsewhere = Path.Combine(_root, "copies", "slot0", "save.save");
        await vm.LoadSaveCommand.ExecuteAsync(elsewhere);
        Assert.Equal(elsewhere, vm.LoadedPath);
        Assert.Equal("Epic", AppSettingsStore.Current(_paths.LocalAppDataDirectory).PreferredPlatform);

        Assert.True(AppSettingsStore.Flush(TimeSpan.FromSeconds(10)));
        Assert.Equal("Epic", AppSettingsStore.Load(_paths.LocalAppDataDirectory).PreferredPlatform);
    }

    /// <summary>Platform paths whose launchers the test lists.</summary>
    private sealed class ConfiguredPaths(string appData) : IPlatformPaths
    {
        public List<DiscoveredSaveRoot> Roots { get; } = [];

        public string LocalAppDataDirectory => appData;

        public string LogDirectory => Path.Combine(appData, "Logs");

        public string FallbackSaveRoot => Path.Combine(appData, "launcher-default");

        public string? GameInstallRoot => null;

        public IReadOnlyList<DiscoveredSaveRoot> DiscoverSaveRoots() => Roots;

        public SavePlatform ClassifySavePath(string savePath) =>
            Roots.FirstOrDefault(r => savePath.StartsWith(r.RootPath, StringComparison.OrdinalIgnoreCase))?.Platform
            ?? SavePlatform.Unknown;

        public bool LooksLikeGameInstall(string installRoot) => false;
    }

    /// <summary>Opens any path as an empty save, so no real one is needed; nothing else is supported.</summary>
    private sealed class OpenOnlyLoader : ISaveLoader
    {
        public SaveSummary Load(string savePath, CancellationToken cancellationToken = default) =>
            new(savePath, "slot0", 2, 0, 0, 0, HmacOk: true, 0, 0, 0, []);

        public ulong GetMutationVersion() => 0;

        public ulong GetEditVersion() => 0;

        public bool HasStructuralEdit => false;

        public bool IsDeferredRedecodeOpen() => false;

        public BlockDetails LoadBlockDetails(string savePath, int blockIndex, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public void BeginDeferredRedecode() => throw new NotSupportedException();

        public void EndDeferredRedecode() => throw new NotSupportedException();

        public void AbortDeferredRedecode() => throw new NotSupportedException();

        public void RunDeferred(Action body) => throw new NotSupportedException();

        public IReadOnlyList<InventoryItemRecord> ListInventoryItems(out ulong version) => throw new NotSupportedException();

        public IReadOnlyList<ItemRecord> ListAllItems(out ulong version) => throw new NotSupportedException();

        public IReadOnlyList<PositionedEntityRecord> ListFieldPositions(out ulong version) => throw new NotSupportedException();

        public IReadOnlyList<CharacterRefRecord> ListCharacterRefs(out ulong version) => throw new NotSupportedException();

        public void SetScalarField(int blockIndex, int fieldIndex, ReadOnlySpan<byte> bytes) => throw new NotSupportedException();

        public void SetScalarField(int blockIndex, ReadOnlySpan<PathStep> path, int fieldIndex, ReadOnlySpan<byte> bytes) => throw new NotSupportedException();

        public void SetScalarFieldsBatch(IReadOnlyList<ScalarBatchOp> ops) => throw new NotSupportedException();

        public void WriteToFile(string destinationPath) => throw new NotSupportedException();

        public void SetAllowHmacRewrap(bool allow) => throw new NotSupportedException();

        public void ListRemoveElement(int blockIndex, ReadOnlySpan<PathStep> path, int fieldIndex, int elementIndex) => throw new NotSupportedException();

        public void ListCloneElement(int blockIndex, ReadOnlySpan<PathStep> path, int fieldIndex, int sourceIndex, int destinationIndex) => throw new NotSupportedException();

        public void TransplantListElement(
            ISaveLoader source, int targetBlockIndex, ReadOnlySpan<PathStep> targetPath, int targetFieldIndex, int insertAt,
            int sourceBlockIndex, ReadOnlySpan<PathStep> sourcePath, int sourceFieldIndex, int sourceElementIndex) => throw new NotSupportedException();

        public void SetScalarFieldPresent(int blockIndex, ReadOnlySpan<PathStep> path, int fieldIndex, bool makePresent, ReadOnlySpan<byte> initialBytes) => throw new NotSupportedException();

        public void SetObjectListPresent(int blockIndex, ReadOnlySpan<PathStep> path, int fieldIndex, bool makePresent) => throw new NotSupportedException();

        public void SetScalarFieldsPresentBatch(IReadOnlyList<ScalarPresentBatchOp> ops) => throw new NotSupportedException();

        public void ListRemoveElementsBatch(IReadOnlyList<ListRemoveBatchOp> ops) => throw new NotSupportedException();

        public void DynamicArraySetU32Elements(int blockIndex, ReadOnlySpan<PathStep> path, int fieldIndex, ReadOnlySpan<uint> newElements) => throw new NotSupportedException();

        public uint[] DynamicArrayGetU32Elements(int blockIndex, ReadOnlySpan<PathStep> path, int fieldIndex) => throw new NotSupportedException();

        public void SetInlineBytesField(int blockIndex, ReadOnlySpan<PathStep> path, int fieldIndex, ReadOnlySpan<byte> newBytes) => throw new NotSupportedException();

        public byte[] GetInlineBytesField(int blockIndex, ReadOnlySpan<PathStep> path, int fieldIndex) => throw new NotSupportedException();

        public byte[] MakeEmptyElementBytes(int classIndex) => throw new NotSupportedException();

        public void ListInsertElement(int blockIndex, ReadOnlySpan<PathStep> path, int fieldIndex, int insertAt, ReadOnlySpan<byte> bytes) => throw new NotSupportedException();

        public byte[] ExportElementTemplate(int blockIndex, ReadOnlySpan<PathStep> path, int fieldIndex, int elementIndex) => throw new NotSupportedException();

        public int ListInsertElementTemplate(int blockIndex, ReadOnlySpan<PathStep> path, int fieldIndex, int insertAt, ReadOnlySpan<byte> templateBytes) => throw new NotSupportedException();
    }
}
