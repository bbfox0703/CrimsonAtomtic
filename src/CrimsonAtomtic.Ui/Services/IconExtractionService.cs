using CrimsonAtomtic.RustInterop;

namespace CrimsonAtomtic.Ui.Services;

/// <summary>
/// Orchestrates the end-to-end icon-extraction pipeline:
///
/// <list type="number">
///   <item>walk every <c>ItemKey</c> in the loaded iteminfo;</item>
///   <item>look up the item's <c>icon_path</c> StringInfoKey hashes;</item>
///   <item>resolve each through the stringinfo bridge to a texture name
///         (e.g. <c>"ItemIcon_Prefab_cd_phm_04_arw_0020"</c>);</item>
///   <item>derive the on-disk DDS filename (lowercase the name +
///         <c>.dds</c>);</item>
///   <item>PAZ-extract the first one that exists in
///         <c>0012/ui/texture/icon/</c>;</item>
///   <item>decode + resize + WebP-encode via <see cref="IconImageEncoder"/>;</item>
///   <item>write <c>&lt;cache&gt;/&lt;ItemKey&gt;.webp</c>.</item>
/// </list>
///
/// Runs sequentially on whichever thread the caller invokes it on —
/// callers schedule it onto a background thread via <c>Task.Run</c>
/// and observe progress through <see cref="IProgress{T}"/>. Honours
/// <see cref="CancellationToken"/> between items.
///
/// Per-item failures (missing icon hash, unresolved name, DDS not in
/// the archive, decoder rejection) are counted in
/// <see cref="IconExtractionResult"/> and the first handful of
/// messages are kept for the post-run summary. A single bad item
/// never aborts the run.
/// </summary>
public static class IconExtractionService
{
    private const string IconDirectoryInPaz = "ui/texture/icon";

    /// <summary>PAZ group holding the icon textures, in the base install and
    /// in each DLC root.</summary>
    private const string IconGroup = "0012";
    private const int IconTargetSize = 64;
    private const int WebpQuality = 80;
    private const int MaxFailureSamples = 10;
    private const int ProgressEveryN = 25;

    /// <summary>
    /// Run the full extraction pass.
    /// </summary>
    /// <param name="localization">
    /// Pre-bootstrapped <see cref="LocalizationProvider"/>. Must have
    /// <c>HasStringInfo</c> = true and <c>ItemCount</c> > 0; the
    /// caller is responsible for gating the action UI on those
    /// conditions.
    /// </param>
    /// <param name="paz">
    /// PAZ extractor for pulling DDS bytes out of <c>0012/0.paz</c>.
    /// </param>
    /// <param name="gameRoot">
    /// Crimson Desert install root (the directory containing
    /// <c>0008/</c>, <c>0012/</c>, etc.). The <c>0012/0.pamt</c>
    /// manifest under this root is the source for icon DDS.
    /// </param>
    /// <param name="cacheDirectory">
    /// Where to write <c>&lt;ItemKey&gt;.webp</c> files. Created if
    /// it doesn't exist.
    /// </param>
    /// <param name="overwriteExisting">
    /// When <c>false</c> (default), skips items whose <c>.webp</c>
    /// already exists in the cache. Useful for incremental top-ups
    /// after a game patch. When <c>true</c>, re-extracts every item and
    /// deletes the image of an item without one.
    /// </param>
    /// <param name="progress">
    /// Optional progress sink. The service throttles updates to one
    /// per <see cref="ProgressEveryN"/> processed items so a UI
    /// dispatcher isn't drowned in 6,400 cross-thread posts.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancellation is checked between items and at the start of each
    /// IO call. Already-written files are kept on cancel.
    /// </param>
    public static async Task<IconExtractionResult> RunAsync(
        LocalizationProvider localization,
        IPazExtractor paz,
        string gameRoot,
        string cacheDirectory,
        bool overwriteExisting = false,
        IProgress<IconExtractionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(localization);
        ArgumentNullException.ThrowIfNull(paz);
        ArgumentException.ThrowIfNullOrEmpty(gameRoot);
        ArgumentException.ThrowIfNullOrEmpty(cacheDirectory);

        if (!localization.HasStringInfo)
        {
            throw new InvalidOperationException(
                "Stringinfo bridge not loaded; cannot resolve icon paths.");
        }

        var pamtPath = Path.Combine(gameRoot, IconGroup, "0.pamt");
        if (!File.Exists(pamtPath))
        {
            throw new FileNotFoundException(
                "Game install missing group 0012's PAMT manifest.", pamtPath);
        }

        Directory.CreateDirectory(cacheDirectory);

        var total = localization.ItemCount;
        var stats = new ExtractionStats();
        var failureSamples = new List<string>(MaxFailureSamples);

        for (var i = 0; i < total; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await ProcessOneAsync(
                i, localization, paz, gameRoot, pamtPath, cacheDirectory,
                overwriteExisting, stats, failureSamples, cancellationToken).ConfigureAwait(false);

            if ((i + 1) % ProgressEveryN == 0 || i + 1 == total)
            {
                progress?.Report(new IconExtractionProgress(
                    Processed: i + 1,
                    Total: total,
                    Written: stats.Written,
                    Failed: stats.Failed));
            }
        }

        return new IconExtractionResult(
            Total: total,
            Written: stats.Written,
            SkippedAlreadyCached: stats.SkippedAlreadyCached,
            SkippedNoIcon: stats.SkippedNoIcon,
            SkippedNoString: stats.SkippedNoString,
            SkippedNotInArchive: stats.SkippedNotInArchive,
            Failed: stats.Failed,
            FailureSamples: failureSamples);
    }

    private static async Task ProcessOneAsync(
        int index,
        LocalizationProvider localization,
        IPazExtractor paz,
        string gameRoot,
        string pamtPath,
        string cacheDirectory,
        bool overwriteExisting,
        ExtractionStats stats,
        List<string> failureSamples,
        CancellationToken cancellationToken)
    {
        var entry = localization.GetItem(index);
        if (entry is null)
        {
            // Index out of range shouldn't happen — ItemCount is the
            // upper bound — but the catalog enumerates lazily so it's
            // a possible silent gap. Treat as a no-op.
            return;
        }
        var itemKey = entry.Value.ItemKey;

        var targetPath = Path.Combine(cacheDirectory, $"{itemKey}.webp");
        if (!overwriteExisting && File.Exists(targetPath))
        {
            stats.SkippedAlreadyCached++;
            return;
        }

        var iconHashes = localization.GetItemIconPathHashes(itemKey);
        if (iconHashes.Count == 0)
        {
            stats.SkippedNoIcon++;
            RemoveOutdated(targetPath, stats, failureSamples);
            return;
        }

        var iconNames = new List<string>(iconHashes.Count);
        foreach (var hash in iconHashes)
        {
            if (localization.ResolveStringInfoHash(hash) is { Length: > 0 } name)
            {
                iconNames.Add(name);
            }
        }
        if (iconNames.Count == 0)
        {
            stats.SkippedNoString++;
            RemoveOutdated(targetPath, stats, failureSamples);
            return;
        }

        // An item can list icons whose texture does not ship: 2.06.01's
        // 1007080 lists a lit, an auto and a default state, and only the
        // default's exists.
        var dlcName = localization.ItemDlcName(itemKey);
        var prefabName = iconNames[0];
        byte[]? ddsBytes = null;
        foreach (var name in iconNames)
        {
            prefabName = name;
            try
            {
                ddsBytes = ExtractIcon(paz, gameRoot, pamtPath, dlcName, name.ToLowerInvariant() + ".dds");
                break;
            }
            catch (CrimsonSaveException ex) when (ex.ErrorCode == CrimsonErrorCode.NotFound)
            {
            }
            catch (CrimsonSaveException ex)
            {
                RecordFailure(stats, failureSamples,
                    $"itemKey={itemKey} ({name}): PAZ extract failed ({ex.ErrorCode}) — {ex.Message}");
                return;
            }
            catch (IOException ex)
            {
                RecordFailure(stats, failureSamples,
                    $"itemKey={itemKey} ({name}): PAZ IO failed — {ex.Message}");
                return;
            }
        }
        if (ddsBytes is null)
        {
            // Typically a stale prefab reference for a dev / cut item.
            stats.SkippedNotInArchive++;
            RemoveOutdated(targetPath, stats, failureSamples);
            return;
        }

        byte[] webp;
        try
        {
            webp = IconImageEncoder.EncodeDdsToWebp(ddsBytes, IconTargetSize, WebpQuality);
        }
        catch (InvalidDataException ex)
        {
            RecordFailure(stats, failureSamples,
                $"itemKey={itemKey} ({prefabName}): DDS decode failed — {ex.Message}");
            return;
        }
        catch (InvalidOperationException ex)
        {
            // SkiaSharp ScalePixels can fail under low-memory etc.
            RecordFailure(stats, failureSamples,
                $"itemKey={itemKey} ({prefabName}): encode failed — {ex.Message}");
            return;
        }

        // Written under a temporary name and renamed: a write cut short (a
        // cancel, a full disk) must not leave a file the next run skips as
        // already cached.
        var temp = targetPath + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temp, webp, cancellationToken).ConfigureAwait(false);
            File.Move(temp, targetPath, overwrite: true);
            stats.Written++;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            try { File.Delete(temp); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            if (ex is OperationCanceledException)
            {
                throw;
            }
            RecordFailure(stats, failureSamples,
                $"itemKey={itemKey} ({prefabName}): write failed — {ex.Message}");
        }
    }

    /// <summary>
    /// A DLC item's texture sits in its DLC's icon group or, for some, in the
    /// base one (2.04: the dlc_01 diving armour in the DLC, its notice papers
    /// in the base), so a DLC item tries its own archive first. A missing DLC
    /// archive falls through to the base one.
    /// </summary>
    private static byte[] ExtractIcon(
        IPazExtractor paz, string gameRoot, string basePamt, string? dlcName, string ddsName)
    {
        if (dlcName is not null)
        {
            var dlcPamt = Path.Combine(
                gameRoot, GameDataLayout.DlcDirectory, dlcName, IconGroup, "0.pamt");
            if (File.Exists(dlcPamt))
            {
                try
                {
                    return paz.ExtractFile(dlcPamt, IconDirectoryInPaz, ddsName);
                }
                catch (CrimsonSaveException ex) when (ex.ErrorCode == CrimsonErrorCode.NotFound)
                {
                }
            }
        }
        return paz.ExtractFile(basePamt, IconDirectoryInPaz, ddsName);
    }

    /// <summary>
    /// Delete the image an earlier game build left for an item that has no
    /// icon now: kept, it would be shown as the current one.
    /// </summary>
    private static void RemoveOutdated(
        string targetPath, ExtractionStats stats, List<string> failureSamples)
    {
        try
        {
            File.Delete(targetPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            RecordFailure(stats, failureSamples, $"{targetPath}: delete failed — {ex.Message}");
        }
    }

    private static void RecordFailure(
        ExtractionStats stats, List<string> samples, string message)
    {
        stats.Failed++;
        if (samples.Count < MaxFailureSamples)
        {
            samples.Add(message);
        }
    }

    private sealed class ExtractionStats
    {
        public int Written;
        public int SkippedAlreadyCached;
        public int SkippedNoIcon;
        public int SkippedNoString;
        public int SkippedNotInArchive;
        public int Failed;
    }
}

/// <summary>
/// Live status of an in-flight extraction run. Reported via
/// <see cref="IProgress{T}"/> at roughly every 25 items.
/// </summary>
public sealed record IconExtractionProgress(
    int Processed,
    int Total,
    int Written,
    int Failed);

/// <summary>
/// Summary of a completed extraction run.
/// </summary>
public sealed record IconExtractionResult(
    int Total,
    int Written,
    int SkippedAlreadyCached,
    int SkippedNoIcon,
    int SkippedNoString,
    int SkippedNotInArchive,
    int Failed,
    IReadOnlyList<string> FailureSamples);
