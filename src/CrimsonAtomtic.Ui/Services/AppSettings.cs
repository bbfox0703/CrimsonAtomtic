using System.Text.Json;
using System.Text.Json.Serialization;

namespace CrimsonAtomtic.Ui.Services;

/// <summary>
/// User-tweakable settings persisted to <c>%LOCALAPPDATA%\CrimsonAtomtic\settings.json</c>.
/// Kept deliberately tiny and AOT-safe via a source-generated
/// <see cref="JsonSerializerContext"/> (no runtime reflection).
/// </summary>
public sealed record AppSettings
{
    /// <summary>
    /// Optional second-language PALOC code (e.g. <c>"zho-tw"</c>). When
    /// set, the fields DataGrid resolves item IDs into "English / Local"
    /// pairs. <c>null</c> means English-only.
    /// </summary>
    [JsonPropertyName("secondary_language")]
    public string? SecondaryLanguage { get; init; }

    /// <summary>
    /// True when the left-side Save Summary panel is collapsed to a
    /// narrow rail (so the main DataGrid claims the freed horizontal
    /// space). Toggled via the chevron button in the summary header.
    /// <c>null</c> / missing means "expanded" — the default state.
    /// </summary>
    [JsonPropertyName("summary_collapsed")]
    public bool? SummaryCollapsed { get; init; }

    /// <summary>
    /// User-picked base font size for the main window (point units).
    /// Avalonia cascades the Window's <c>FontSize</c> through the
    /// visual tree so this affects every label / DataGrid cell /
    /// menu in one shot. Clamped to <see cref="MinFontSize"/>..
    /// <see cref="MaxFontSize"/> on read so a hand-edited
    /// settings.json can't push values that make the UI unusable.
    /// <c>null</c> / missing means <see cref="DefaultFontSize"/>.
    /// </summary>
    [JsonPropertyName("font_size")]
    public double? FontSize { get; init; }

    /// <summary>
    /// Save platform the user last opened a save from
    /// (<c>"Steam"</c> / <c>"Epic"</c> / <c>"GamePass"</c>). On next
    /// launch, the Open Save dialog defaults to this platform's save
    /// root if it still exists; otherwise it falls back to the platform
    /// with the most recently modified save. <c>null</c> / missing means
    /// "haven't successfully opened a save yet — pick most-recent".
    /// String rather than enum so a future <see cref="CrimsonAtomtic.Core.SavePlatform"/>
    /// value can be added without breaking the deserializer on old settings files.
    /// </summary>
    [JsonPropertyName("preferred_platform")]
    public string? PreferredPlatform { get; init; }

    /// <summary>
    /// User-picked Crimson Desert install folder. Takes precedence over
    /// every auto-probe in <see cref="CrimsonAtomtic.Core.IPlatformPaths.GameInstallRoot"/>.
    /// Set via Tools → Set Game Install Folder…; the picker validates
    /// that the chosen directory contains the <c>0020\0.pamt</c>
    /// witness file before persisting. <c>null</c> / missing means
    /// "auto-probe Steam libraryfolders.vdf + Epic manifest". Useful
    /// for Game Pass users (WindowsApps access restrictions), unusual
    /// Steam library layouts, or asset folders manually copied out.
    /// </summary>
    [JsonPropertyName("game_install_root")]
    public string? GameInstallRoot { get; init; }

    /// <summary>
    /// Three user-defined gem sets surfaced in the Sockets editor's
    /// "Apply Set" toolbar alongside the built-in 3. Slot order is
    /// stable; <c>null</c> entries (or fewer than 3) are treated as
    /// "this slot is undefined — don't show". Each set has 1..5
    /// <c>GemKeys</c>, for sockets 0, 1, … of the target item; a key
    /// of 0, like a socket past the last key, leaves the socket alone.
    /// </summary>
    [JsonPropertyName("custom_gem_sets")]
    public CustomGemSet[]? CustomGemSets { get; init; }

    /// <summary>
    /// Version of the first-launch legal-disclaimer text the user has
    /// already accepted. The dialog re-prompts whenever this is
    /// <c>null</c> or strictly less than
    /// <see cref="CrimsonAtomtic.Ui.Views.DisclaimerDialog.CurrentVersion"/>.
    /// Bumping <c>CurrentVersion</c> in code is the supported channel
    /// for re-prompting every existing user after the legal text
    /// materially changes.
    /// </summary>
    [JsonPropertyName("disclaimer_accepted_version")]
    public int? DisclaimerAcceptedVersion { get; init; }

    /// <summary>
    /// Last user-picked basemap image path for the Tools → World Map
    /// dialog. The dialog re-uses this on next launch if the file still
    /// exists; without a path, or when the file cannot be read, it shows the
    /// map built from the installed game. Any image type Avalonia's <c>Bitmap</c> ctor accepts
    /// works (PNG / JPEG / WEBP / …); the dialog force-stretches it to
    /// a square display canvas, so source aspect ratio doesn't matter.
    /// </summary>
    [JsonPropertyName("world_map_path")]
    public string? WorldMapPath { get; init; }

    /// <summary>
    /// User-picked UI language code. <c>null</c> / missing means
    /// "auto-detect from the OS UI language" (the default, through
    /// <c>UiLanguageService.OsLanguage</c> — picks zh-TW for Traditional
    /// Chinese, ja for Japanese, en otherwise). Set explicitly via Tools → UI Language
    /// to override the detection. Supported values mirror the resource
    /// dictionaries shipped under <c>Resources/Strings/</c>: <c>"en"</c>,
    /// <c>"ja"</c>, <c>"zh-TW"</c>. Unknown values fall back to auto-detect
    /// on the next launch (so a hand-edited settings file can't lock the
    /// app into an unloadable language).
    /// </summary>
    [JsonPropertyName("ui_language")]
    public string? UiLanguage { get; init; }

    /// <summary>Default font size when the settings field is unset.</summary>
    public const double DefaultFontSize = 14.0;

    /// <summary>Smallest font size we accept (anything smaller is hard to read on hi-DPI).</summary>
    public const double MinFontSize = 10.0;

    /// <summary>Largest font size we accept (beyond this, DataGrids start truncating columns).</summary>
    public const double MaxFontSize = 22.0;
}

/// <summary>
/// JSON-persisted form of a user-defined gem set. Mirrors
/// <see cref="GemSet"/> but with a fixed schema (string + uint[])
/// for AOT-safe deserialization. Empty <see cref="GemKeys"/> = the
/// slot is "undefined" (won't appear in the Apply-Set dropdown).
/// </summary>
public sealed record CustomGemSet
{
    [JsonPropertyName("label")]
    public string Label { get; init; } = string.Empty;

    [JsonPropertyName("gem_keys")]
    public uint[] GemKeys { get; init; } = Array.Empty<uint>();
}

/// <summary>
/// Source-generated JSON context for <see cref="AppSettings"/>.
/// Required for AOT — System.Text.Json otherwise reflects at runtime.
/// </summary>
[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(CustomGemSet))]
[JsonSerializable(typeof(CustomGemSet[]))]
public sealed partial class AppSettingsJsonContext : JsonSerializerContext;

/// <summary>
/// The settings of a run: read from disk once, at startup, kept in memory,
/// and written in the background on every change. A missing or
/// unreadable file loads as the default settings; a file that is not
/// valid settings JSON is renamed aside (<c>settings.corrupt-*.json</c>)
/// first, so the user's choices are not overwritten by the next save. The
/// defaults an unreadable file (one another process holds, say) gives are
/// never written over it: it is read again on every use until that works,
/// and the changes made meanwhile are applied to what it holds.
/// </summary>
public static class AppSettingsStore
{
    public const string FileName = "settings.json";

    private static readonly Lock Sync = new();
    private static readonly Dictionary<string, AppSettings> InMemory = new(StringComparer.OrdinalIgnoreCase);
    // The folders whose file exists but could not be read yet, each with the
    // changes to apply once it is.
    private static readonly Dictionary<string, List<Func<AppSettings, AppSettings>>> Unread =
        new(StringComparer.OrdinalIgnoreCase);
    private static Task _writes = Task.CompletedTask;

    // How long the first use waits for a file that is held, on the calling
    // (at startup the UI) thread, and a background write after it.
    private const int FirstReadAttempts = 10;
    private const int WriteReadAttempts = 40;
    private static readonly TimeSpan ReadRetryDelay = TimeSpan.FromMilliseconds(25);

    /// <summary>The settings as they are now; the file is read until that succeeds once.</summary>
    public static AppSettings Current(string localAppDataDirectory)
    {
        lock (Sync)
        {
            TryCurrent(localAppDataDirectory, out var settings);
            return settings;
        }
    }

    /// <summary>
    /// Whether <see cref="Current"/> gives the user's own settings. False
    /// while the file cannot be read: a value taken from the defaults then
    /// must not be edited and stored as a whole.
    /// </summary>
    public static bool IsRead(string localAppDataDirectory)
    {
        lock (Sync)
        {
            return TryCurrent(localAppDataDirectory, out _);
        }
    }

    /// <summary>
    /// The settings with every change so far; false when the file could not be
    /// read, so <paramref name="settings"/> are the defaults with those
    /// changes. A read that succeeds with changes waiting queues their write,
    /// since the one they were made with may have given up. The caller holds
    /// <see cref="Sync"/>.
    /// </summary>
    private static bool TryCurrent(string localAppDataDirectory, out AppSettings settings)
    {
        if (InMemory.TryGetValue(localAppDataDirectory, out var known))
        {
            settings = known;
            return true;
        }
        var failedBefore = Unread.TryGetValue(localAppDataDirectory, out var changes);
        var read = TryRead(localAppDataDirectory, out settings);
        for (var attempt = 1; !read && !failedBefore && attempt < FirstReadAttempts; attempt++)
        {
            Thread.Sleep(ReadRetryDelay);
            read = TryRead(localAppDataDirectory, out settings);
        }
        foreach (var change in changes ?? [])
        {
            settings = change(settings);
        }
        if (read)
        {
            Unread.Remove(localAppDataDirectory);
            InMemory[localAppDataDirectory] = settings;
            if (changes is { Count: > 0 })
            {
                var merged = settings;
                Queue(() => TrySave(localAppDataDirectory, merged));
            }
        }
        else
        {
            Unread.TryAdd(localAppDataDirectory, []);
        }
        return read;
    }

    /// <summary>
    /// Change the settings. <see cref="Current"/> has the change at once; the
    /// task is the file's write, in order after the earlier ones, and says
    /// whether it succeeded. <paramref name="change"/> can run more than once
    /// and on another thread, when the file cannot be read yet.
    /// </summary>
    public static Task<bool> UpdateAsync(string localAppDataDirectory, Func<AppSettings, AppSettings> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        lock (Sync)
        {
            Func<bool> save;
            if (TryCurrent(localAppDataDirectory, out var settings))
            {
                var updated = change(settings);
                InMemory[localAppDataDirectory] = updated;
                save = () => TrySave(localAppDataDirectory, updated);
            }
            else
            {
                Unread[localAppDataDirectory].Add(change);
                save = () => SaveOnceRead(localAppDataDirectory);
            }
            return Queue(save);
        }
    }

    /// <summary>Run a write after the ones before it. The caller holds <see cref="Sync"/>.</summary>
    private static Task<bool> Queue(Func<bool> save)
    {
        var write = _writes.ContinueWith(
            _ => save(),
            CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        _writes = write;
        return write;
    }

    /// <summary>Write the current settings as soon as the file they belong on has been read.</summary>
    private static bool SaveOnceRead(string localAppDataDirectory)
    {
        for (var attempt = 0; attempt < WriteReadAttempts; attempt++)
        {
            if (attempt > 0)
            {
                Thread.Sleep(ReadRetryDelay);
            }
            bool read;
            AppSettings settings;
            lock (Sync)
            {
                read = TryCurrent(localAppDataDirectory, out settings);
            }
            if (read)
            {
                return TrySave(localAppDataDirectory, settings);
            }
        }
        return false;
    }

    /// <summary>
    /// Wait for the writes still under way, for the end of the run. Changes
    /// whose file could not be read so far get their last try here.
    /// </summary>
    public static bool Flush(TimeSpan timeout)
    {
        Task writes;
        lock (Sync)
        {
            foreach (var folder in Unread.Where(u => u.Value.Count > 0).Select(u => u.Key).ToArray())
            {
                TryCurrent(folder, out _);
            }
            writes = _writes;
        }
        return writes.Wait(timeout);
    }

    /// <summary>Load settings from <paramref name="localAppDataDirectory"/>. Never throws.</summary>
    public static AppSettings Load(string localAppDataDirectory)
    {
        TryRead(localAppDataDirectory, out var settings);
        return settings;
    }

    /// <summary>
    /// Read the file once. False when it is there and must stay: it cannot be
    /// read, or it is not settings JSON and could not be renamed aside. A
    /// missing file and a renamed one give the defaults and true.
    /// </summary>
    private static bool TryRead(string localAppDataDirectory, out AppSettings settings)
    {
        settings = new AppSettings();
        var path = Path.Combine(localAppDataDirectory, FileName);
        try
        {
            if (!File.Exists(path))
            {
                return true;
            }
            using (var stream = File.OpenRead(path))
            {
                if (JsonSerializer.Deserialize(stream, AppSettingsJsonContext.Default.AppSettings) is { } stored)
                {
                    settings = stored;
                    return true;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        catch (JsonException)
        {
            // Fall through: the file exists but is not settings JSON.
        }
        return KeepCorruptFile(path);
    }

    /// <summary>
    /// Persist <paramref name="settings"/>. The JSON goes to a temporary file
    /// that replaces <c>settings.json</c> only once it is complete, so a
    /// failed write leaves the previous settings intact. Returns <c>true</c>
    /// on success.
    /// </summary>
    public static bool TrySave(string localAppDataDirectory, AppSettings settings)
    {
        var path = Path.Combine(localAppDataDirectory, FileName);
        var temp = path + ".tmp";
        try
        {
            Directory.CreateDirectory(localAppDataDirectory);
            using (var stream = File.Create(temp))
            {
                JsonSerializer.Serialize(stream, settings, AppSettingsJsonContext.Default.AppSettings);
            }
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            try { File.Delete(temp); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            return false;
        }
    }

    private static bool KeepCorruptFile(string path)
    {
        try
        {
            var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
            var aside = Path.Combine(Path.GetDirectoryName(path)!, $"settings.corrupt-{stamp}.json");
            File.Move(path, aside, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
