using System.Globalization;
using System.Text;
using Avalonia;
using CrimsonAtomtic.Core;
using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Shared plumbing for the tests that drive an editor's write path against
/// a copy of a test save: the game data, a scratch copy that is deleted
/// afterwards, a main window view-model with no window behind it, and
/// readers that look at what landed in the save body rather than at the
/// view-model's mirrored state.
/// </summary>
internal static class LiveEdit
{
    /// <summary>
    /// The game install root, or <c>null</c> when the machine has no install
    /// or the native core is not built — callers skip.
    /// </summary>
    public static string? GameRoot()
    {
        if (!File.Exists("crimson_rs.dll"))
        {
            return null;
        }
        var pamt = LiveInstall.FindGroupPamt(GameDataLayout.GameDataGroup);
        return pamt is null ? null : Path.GetDirectoryName(Path.GetDirectoryName(pamt));
    }

    /// <summary>
    /// A main window view-model over <paramref name="loader"/> with no save
    /// open. Settings and backups go to <paramref name="appDataDir"/>, never to
    /// the user's own folders. The language service reads resources off an
    /// <see cref="Application"/> that never starts a lifetime and has none.
    /// </summary>
    public static MainWindowViewModel NewMain(ISaveLoader loader, LocalizationProvider localization, string appDataDir)
    {
        var paths = new ScratchPlatformPaths(appDataDir);
        return new MainWindowViewModel(loader, paths, localization, new SaveBackupService(paths),
            new UiLanguageService(new Application()));
    }

    /// <summary>
    /// <see cref="NewMain"/> with <paramref name="save"/> opened through the
    /// same command the Open dialog runs.
    /// </summary>
    public static async Task<MainWindowViewModel> OpenMainAsync(
        ISaveLoader loader, LocalizationProvider localization, ScratchSave save)
    {
        var vm = NewMain(loader, localization, save.AppData);
        await vm.LoadSaveCommand.ExecuteAsync(save.Path);
        return vm;
    }

    /// <summary>
    /// Write <paramref name="loader"/>'s document over the scratch save and
    /// read it back with a fresh loader, the way the game would see it.
    /// </summary>
    public static (NativeSaveLoader Loader, SaveSummary Summary) WriteAndReload(ISaveLoader loader, ScratchSave save)
    {
        loader.WriteToFile(save.Path);
        var fresh = new NativeSaveLoader();
        var summary = fresh.Load(save.Path);
        Assert.True(summary.HmacOk, "the written save does not verify");
        return (fresh, summary);
    }

    /// <summary>
    /// Select a block and wait until its page is complete. The page is built
    /// on another thread here, and its last step raises the count text; the
    /// block alone is there before its rows are.
    /// </summary>
    public static async Task SelectBlockAsync(MainWindowViewModel vm, BlockSummary block)
    {
        var shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainWindowViewModel.ElementsCountText) && vm.CurrentBlock is not null)
            {
                shown.TrySetResult();
            }
        }
        vm.PropertyChanged += OnChanged;
        try
        {
            vm.SelectedBlock = block;
            await shown.Task.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        }
        finally
        {
            vm.PropertyChanged -= OnChanged;
        }
    }

    /// <summary>
    /// A length-neutral write that changes no value, through the loader alone:
    /// what another window's edit looks like to an editor that is open.
    /// </summary>
    public static void TouchElsewhere(ISaveLoader loader, string savePath)
    {
        var field = loader.LoadBlockDetails(savePath, 0).Fields[0];
        loader.SetScalarField(0, 0, EncodeLike(field, Scalar(field)));
    }

    /// <summary>
    /// Every value under <paramref name="block"/> with its name and presence,
    /// without byte offsets, so two reads compare equal when the contents do.
    /// </summary>
    public static string Dump(BlockDetails block)
    {
        var sb = new StringBuilder();
        Append(sb, block, 0);
        return sb.ToString();

        static void Append(StringBuilder sb, BlockDetails b, int depth)
        {
            sb.Append(' ', depth).Append(b.ClassName).Append('\n');
            foreach (var f in b.Fields)
            {
                sb.Append(' ', depth + 1).Append(f.Name).Append(" = ")
                    .Append(f.Present ? f.HasNested ? "(nested)" : f.Value : "(absent)").Append('\n');
                if (f.Child is { } child)
                {
                    Append(sb, child, depth + 2);
                }
                foreach (var e in f.Elements ?? [])
                {
                    Append(sb, e, depth + 2);
                }
            }
        }
    }

    /// <summary>The names of the fields whose presence or value differs, ignoring nested data.</summary>
    public static IReadOnlyList<string> ChangedFields(BlockDetails before, BlockDetails after) =>
        before.Fields.Zip(after.Fields)
            .Where(p => p.First.Present != p.Second.Present
                        || (p.First.Present && !p.First.HasNested && p.First.Value != p.Second.Value))
            .Select(p => p.First.Name)
            .ToList();

    /// <summary>The nested block <paramref name="path"/> leads to.</summary>
    public static BlockDetails Walk(ISaveLoader loader, string savePath, int blockIndex, IReadOnlyList<PathStep> path)
    {
        var current = loader.LoadBlockDetails(savePath, blockIndex);
        foreach (var step in path)
        {
            var field = current.Fields[(int)step.FieldIndex];
            current = field.Elements is { Count: > 0 } elements ? elements[(int)step.ElementIndex] : field.Child!;
        }
        return current;
    }

    /// <summary>Every item key the game data defines.</summary>
    public static IEnumerable<uint> ItemKeys(LocalizationProvider localization)
    {
        for (var i = 0; i < localization.ItemCount; i++)
        {
            if (localization.GetItem(i) is { } entry)
            {
                yield return entry.ItemKey;
            }
        }
    }

    public static DecodedFieldRow Field(BlockDetails block, string name) =>
        block.Fields.First(f => string.Equals(f.Name, name, StringComparison.Ordinal));

    /// <summary>A dye element's slot field, under whichever name the save's schema gives it.</summary>
    public static DecodedFieldRow DyeSlotField(BlockDetails block) =>
        block.Fields.First(f => SaveSchemaNames.IsDyeSlotNo(f.Name));

    public static DecodedFieldRow? FieldOrNull(BlockDetails block, string name) =>
        block.Fields.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.Ordinal));

    /// <summary>A present scalar's value; fails the test when it is absent.</summary>
    public static long Scalar(DecodedFieldRow field)
    {
        if (!field.Present)
        {
            throw new Xunit.Sdk.XunitException($"{field.Name} expected present");
        }
        if (!ScalarFieldEditing.TryParse(field.Value, out var raw, out _))
        {
            throw new Xunit.Sdk.XunitException($"{field.Name} is not a scalar: {field.Value}");
        }
        return raw switch
        {
            "true" => 1,
            "false" => 0,
            _ => long.Parse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture),
        };
    }

    public static long Scalar(BlockDetails block, string name) => Scalar(Field(block, name));

    /// <summary>Encode <paramref name="value"/> the way the field's own type tag stores it.</summary>
    public static byte[] EncodeLike(DecodedFieldRow field, long value)
    {
        if (!ScalarFieldEditing.TryParse(field.Value, out _, out var tag)
            || !ScalarFieldEditing.TryEncode(tag, value.ToString(CultureInfo.InvariantCulture), out var bytes, out _))
        {
            throw new Xunit.Sdk.XunitException($"cannot encode {value} for {field.Name} ({field.Value})");
        }
        return bytes;
    }

    /// <summary>
    /// The <c>ItemSaveData</c> elements of every inventory container, with the
    /// path that addresses each container.
    /// </summary>
    public static IEnumerable<(int Block, PathStep[] ContainerPath, int ItemListField, IReadOnlyList<BlockDetails> Items)>
        InventoryContainers(ISaveLoader loader, string savePath, IReadOnlyList<BlockSummary> blocks)
    {
        foreach (var b in blocks.Where(b => b.ClassName == SaveSchemaNames.InventorySaveData))
        {
            var top = loader.LoadBlockDetails(savePath, b.Index);
            var invList = FieldOrNull(top, SaveSchemaNames.InventoryList);
            if (invList?.Elements is not { } bags)
            {
                continue;
            }
            for (var i = 0; i < bags.Count; i++)
            {
                var itemList = FieldOrNull(bags[i], SaveSchemaNames.ItemList);
                if (itemList?.Elements is { Count: > 0 } items)
                {
                    yield return (b.Index, [new PathStep((uint)invList.FieldIndex, (uint)i)], itemList.FieldIndex, items);
                }
            }
        }
    }
}

/// <summary>
/// A save copied into its own temp folder, deleted on dispose, so a test
/// writes and reloads there and never touches the game's save folder.
/// </summary>
internal sealed class ScratchSave : IDisposable
{
    public ScratchSave(string livePath)
    {
        Directory = System.IO.Directory.CreateTempSubdirectory("crimson-live-edit-").FullName;
        // The backup service derives its folder from user and slot.
        SlotDirectory = System.IO.Path.Combine(Directory, "user", "slot0");
        System.IO.Directory.CreateDirectory(SlotDirectory);
        Path = System.IO.Path.Combine(SlotDirectory, "save.save");
        File.Copy(livePath, Path);
        AppData = System.IO.Path.Combine(Directory, "appdata");
        System.IO.Directory.CreateDirectory(AppData);
        Source = livePath;
    }

    public string Directory { get; }

    public string SlotDirectory { get; }

    /// <summary>The working copy; tests load, write and reload this file.</summary>
    public string Path { get; }

    /// <summary>A settings folder for view-models that persist preferences.</summary>
    public string AppData { get; }

    /// <summary>The test save this copy came from, for failure messages.</summary>
    public string Source { get; }

    public string Label => TestSaves.Describe(Source);

    public void Dispose()
    {
        try
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>
/// The tests that drive a view-model's write path. They share one load of the
/// game data, and run apart from the rest of the suite because
/// <see cref="WriteGate"/> is process-wide: another test holding it would make
/// an editor refuse its write.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LiveEditGroup : ICollectionFixture<GameDataFixture>
{
    public const string Name = "Live edits";
}

/// <summary>Game data loaded from the live install, shared by the group's tests.</summary>
public sealed class GameDataFixture : IDisposable
{
    public GameDataFixture()
    {
        if (LiveEdit.GameRoot() is not { } root)
        {
            return;
        }
        var localization = new LocalizationProvider(new NativePazExtractor());
        if (localization.TryBootstrapFromGameRoot(root))
        {
            Localization = localization;
        }
        else
        {
            localization.Dispose();
        }
    }

    /// <summary>The bootstrapped game data, or <c>null</c> on a machine without an install.</summary>
    public LocalizationProvider? Localization { get; }

    public void Dispose() => Localization?.Dispose();
}

/// <summary>Platform paths that keep every settings write inside a scratch folder.</summary>
internal sealed class ScratchPlatformPaths(string appDataDir) : IPlatformPaths
{
    public string LocalAppDataDirectory { get; } = appDataDir;

    public string LogDirectory => System.IO.Path.Combine(LocalAppDataDirectory, "Logs");

    public IReadOnlyList<DiscoveredSaveRoot> DiscoverSaveRoots() => [];

    public SavePlatform ClassifySavePath(string savePath) => SavePlatform.Unknown;

    public string? GameInstallRoot => null;

    public string FallbackSaveRoot => LocalAppDataDirectory;

    public bool LooksLikeGameInstall(string installRoot) => false;
}

/// <summary>One call through <see cref="FaultInjectingLoader"/>.</summary>
/// <param name="Op">The <see cref="ISaveLoader"/> method name.</param>
/// <param name="Ordinal">1-based count of calls to <paramref name="Op"/> so far, this one included.</param>
/// <param name="FieldIndex">The addressed field, or -1 for a batch.</param>
/// <param name="Bytes">The bytes written, when the call writes a scalar.</param>
internal readonly record struct LoaderCall(string Op, int Ordinal, int FieldIndex, byte[]? Bytes);

/// <summary>
/// An <see cref="ISaveLoader"/> that forwards to a real loader and throws a
/// <see cref="CrimsonSaveException"/> on the calls <see cref="Fail"/> picks,
/// before they reach it. That is how the tests make a step in the middle of
/// a multi-step write fail and then check that nothing of it stayed.
/// </summary>
internal sealed class FaultInjectingLoader(NativeSaveLoader inner) : ISaveLoader
{
    private readonly Dictionary<string, int> _counts = new(StringComparer.Ordinal);

    /// <summary>Returns true for a call that must fail. Null passes everything.</summary>
    public Func<LoaderCall, bool>? Fail { get; set; }

    /// <summary>Runs once, right after the next block read returns; for a write that lands just behind it.</summary>
    public Action? AfterNextBlockRead { get; set; }

    /// <summary>The native error code an injected failure carries.</summary>
    public int ErrorCode { get; set; } = CrimsonErrorCode.WriteFailed;

    /// <summary>That code's name, which is what the user is shown of the failure.</summary>
    public string ErrorCodeName => CrimsonErrorCode.Name(ErrorCode);

    /// <summary>The op name of a deferred batch's commit, after its body ran.</summary>
    public const string Commit = "Commit";

    /// <summary>How many times <paramref name="op"/> was called.</summary>
    public int Count(string op) => _counts.GetValueOrDefault(op);

    /// <summary>How many calls <see cref="Fail"/> turned into errors.</summary>
    public int Injected { get; private set; }

    private void Check(string op, int fieldIndex = -1, ReadOnlySpan<byte> bytes = default, bool writes = false)
    {
        var n = _counts.TryGetValue(op, out var c) ? c + 1 : 1;
        _counts[op] = n;
        if (Fail is { } fail && fail(new LoaderCall(op, n, fieldIndex, writes ? bytes.ToArray() : null)))
        {
            Injected++;
            throw new CrimsonSaveException(ErrorCode, $"injected fault in {op} #{n}");
        }
    }

    public SaveSummary Load(string savePath, CancellationToken cancellationToken = default)
    {
        Check(nameof(Load));
        return inner.Load(savePath, cancellationToken);
    }

    public BlockDetails LoadBlockDetails(string savePath, int blockIndex, CancellationToken cancellationToken = default)
    {
        Check(nameof(LoadBlockDetails));
        var block = inner.LoadBlockDetails(savePath, blockIndex, cancellationToken);
        if (AfterNextBlockRead is { } after)
        {
            AfterNextBlockRead = null;
            after();
        }
        return block;
    }

    public ulong GetMutationVersion() => inner.GetMutationVersion();

    public ulong GetEditVersion() => inner.GetEditVersion();

    public void BeginDeferredRedecode() => inner.BeginDeferredRedecode();

    public void EndDeferredRedecode() => inner.EndDeferredRedecode();

    public void AbortDeferredRedecode() => inner.AbortDeferredRedecode();

    public bool IsDeferredRedecodeOpen() => inner.IsDeferredRedecodeOpen();

    public bool HasStructuralEdit => inner.HasStructuralEdit;

    // A commit that fails leaves the handle at the tree from before the batch,
    // which is what throwing out of the body does too.
    public void RunDeferred(Action body)
    {
        Check(nameof(RunDeferred));
        inner.RunDeferred(() =>
        {
            body();
            Check(Commit);
        });
    }

    public IReadOnlyList<InventoryItemRecord> ListInventoryItems(out ulong version) => inner.ListInventoryItems(out version);

    public IReadOnlyList<ItemRecord> ListAllItems(out ulong version) => inner.ListAllItems(out version);

    public IReadOnlyList<PositionedEntityRecord> ListFieldPositions(out ulong version) => inner.ListFieldPositions(out version);

    public IReadOnlyList<CharacterRefRecord> ListCharacterRefs(out ulong version) => inner.ListCharacterRefs(out version);

    public void SetScalarField(int blockIndex, int fieldIndex, ReadOnlySpan<byte> bytes)
    {
        Check(nameof(SetScalarField), fieldIndex, bytes, writes: true);
        inner.SetScalarField(blockIndex, fieldIndex, bytes);
    }

    public void SetScalarField(int blockIndex, ReadOnlySpan<PathStep> path, int fieldIndex, ReadOnlySpan<byte> bytes)
    {
        Check(nameof(SetScalarField), fieldIndex, bytes, writes: true);
        inner.SetScalarField(blockIndex, path, fieldIndex, bytes);
    }

    public void SetScalarFieldsBatch(IReadOnlyList<ScalarBatchOp> ops)
    {
        Check(nameof(SetScalarFieldsBatch));
        inner.SetScalarFieldsBatch(ops);
    }

    public void WriteToFile(string destinationPath)
    {
        Check(nameof(WriteToFile));
        inner.WriteToFile(destinationPath);
    }

    public void SetAllowHmacRewrap(bool allow) => inner.SetAllowHmacRewrap(allow);

    public void ListRemoveElement(int blockIndex, ReadOnlySpan<PathStep> path, int fieldIndex, int elementIndex)
    {
        Check(nameof(ListRemoveElement), fieldIndex);
        inner.ListRemoveElement(blockIndex, path, fieldIndex, elementIndex);
    }

    public void ListCloneElement(int blockIndex, ReadOnlySpan<PathStep> path, int fieldIndex, int sourceIndex, int destinationIndex)
    {
        Check(nameof(ListCloneElement), fieldIndex);
        inner.ListCloneElement(blockIndex, path, fieldIndex, sourceIndex, destinationIndex);
    }

    public void TransplantListElement(
        ISaveLoader source, int targetBlockIndex, ReadOnlySpan<PathStep> targetPath, int targetFieldIndex, int insertAt,
        int sourceBlockIndex, ReadOnlySpan<PathStep> sourcePath, int sourceFieldIndex, int sourceElementIndex)
    {
        Check(nameof(TransplantListElement), targetFieldIndex);
        inner.TransplantListElement(source is FaultInjectingLoader f ? f.Inner : source, targetBlockIndex, targetPath,
            targetFieldIndex, insertAt, sourceBlockIndex, sourcePath, sourceFieldIndex, sourceElementIndex);
    }

    public void SetScalarFieldPresent(int blockIndex, ReadOnlySpan<PathStep> path, int fieldIndex, bool makePresent, ReadOnlySpan<byte> initialBytes)
    {
        Check(nameof(SetScalarFieldPresent), fieldIndex, initialBytes, writes: true);
        inner.SetScalarFieldPresent(blockIndex, path, fieldIndex, makePresent, initialBytes);
    }

    public void SetObjectListPresent(int blockIndex, ReadOnlySpan<PathStep> path, int fieldIndex, bool makePresent)
    {
        Check(nameof(SetObjectListPresent), fieldIndex);
        inner.SetObjectListPresent(blockIndex, path, fieldIndex, makePresent);
    }

    public void SetScalarFieldsPresentBatch(IReadOnlyList<ScalarPresentBatchOp> ops)
    {
        Check(nameof(SetScalarFieldsPresentBatch));
        inner.SetScalarFieldsPresentBatch(ops);
    }

    public void ListRemoveElementsBatch(IReadOnlyList<ListRemoveBatchOp> ops)
    {
        Check(nameof(ListRemoveElementsBatch));
        inner.ListRemoveElementsBatch(ops);
    }

    public void DynamicArraySetU32Elements(int blockIndex, ReadOnlySpan<PathStep> path, int fieldIndex, ReadOnlySpan<uint> newElements)
    {
        Check(nameof(DynamicArraySetU32Elements), fieldIndex);
        inner.DynamicArraySetU32Elements(blockIndex, path, fieldIndex, newElements);
    }

    public uint[] DynamicArrayGetU32Elements(int blockIndex, ReadOnlySpan<PathStep> path, int fieldIndex) =>
        inner.DynamicArrayGetU32Elements(blockIndex, path, fieldIndex);

    public void SetInlineBytesField(int blockIndex, ReadOnlySpan<PathStep> path, int fieldIndex, ReadOnlySpan<byte> newBytes)
    {
        Check(nameof(SetInlineBytesField), fieldIndex, newBytes, writes: true);
        inner.SetInlineBytesField(blockIndex, path, fieldIndex, newBytes);
    }

    public byte[] GetInlineBytesField(int blockIndex, ReadOnlySpan<PathStep> path, int fieldIndex) =>
        inner.GetInlineBytesField(blockIndex, path, fieldIndex);

    public byte[] MakeEmptyElementBytes(int classIndex) => inner.MakeEmptyElementBytes(classIndex);

    public void ListInsertElement(int blockIndex, ReadOnlySpan<PathStep> path, int fieldIndex, int insertAt, ReadOnlySpan<byte> bytes)
    {
        Check(nameof(ListInsertElement), fieldIndex);
        inner.ListInsertElement(blockIndex, path, fieldIndex, insertAt, bytes);
    }

    public byte[] ExportElementTemplate(int blockIndex, ReadOnlySpan<PathStep> path, int fieldIndex, int elementIndex) =>
        inner.ExportElementTemplate(blockIndex, path, fieldIndex, elementIndex);

    public int ListInsertElementTemplate(int blockIndex, ReadOnlySpan<PathStep> path, int fieldIndex, int insertAt, ReadOnlySpan<byte> templateBytes)
    {
        Check(nameof(ListInsertElementTemplate), fieldIndex);
        return inner.ListInsertElementTemplate(blockIndex, path, fieldIndex, insertAt, templateBytes);
    }

    /// <summary>The real loader behind this one.</summary>
    public NativeSaveLoader Inner => inner;
}
