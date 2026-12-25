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
    /// exists; missing / unreadable file falls back to "no map — click
    /// Pick Map…". Any image type Avalonia's <c>Bitmap</c> ctor accepts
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
/// first, so the user's choices are not overwritten by the next save.
/// </summary>
public static class AppSettingsStore
{
    public const string FileName = "settings.json";

    private static readonly Lock Sync = new();
    private static readonly Dictionary<string, AppSettings> InMemory = new(StringComparer.OrdinalIgnoreCase);
    private static Task _writes = Task.CompletedTask;

    /// <summary>The settings as they are now; only the first call reads the file.</summary>
    public static AppSettings Current(string localAppDataDirectory)
    {
        lock (Sync)
        {
            if (!InMemory.TryGetValue(localAppDataDirectory, out var settings))
            {
                InMemory[localAppDataDirectory] = settings = Load(localAppDataDirectory);
            }
            return settings;
        }
    }

    /// <summary>
    /// Change the settings. <see cref="Current"/> has the change at once; the
    /// task is the file's write, in order after the earlier ones, and says
    /// whether it succeeded.
    /// </summary>
    public static Task<bool> UpdateAsync(string localAppDataDirectory, Func<AppSettings, AppSettings> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        lock (Sync)
        {
            var updated = change(Current(localAppDataDirectory));
            InMemory[localAppDataDirectory] = updated;
            var write = _writes.ContinueWith(
                _ => TrySave(localAppDataDirectory, updated),
                CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            _writes = write;
            return write;
        }
    }

    /// <summary>Wait for the writes still under way, for the end of the run.</summary>
    public static bool Flush(TimeSpan timeout)
    {
        Task writes;
        lock (Sync)
        {
            writes = _writes;
        }
        return writes.Wait(timeout);
    }

    /// <summary>Load settings from <paramref name="localAppDataDirectory"/>. Never throws.</summary>
    public static AppSettings Load(string localAppDataDirectory)
    {
        var path = Path.Combine(localAppDataDirectory, FileName);
        try
        {
            if (!File.Exists(path))
            {
                return new AppSettings();
            }
            using (var stream = File.OpenRead(path))
            {
                var settings = JsonSerializer.Deserialize(stream, AppSettingsJsonContext.Default.AppSettings);
                if (settings is not null)
                {
                    return settings;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new AppSettings();
        }
        catch (JsonException)
        {
            // Fall through: the file exists but is not settings JSON.
        }
        KeepCorruptFile(path);
        return new AppSettings();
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

    private static void KeepCorruptFile(string path)
    {
        try
        {
            var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
            var aside = Path.Combine(Path.GetDirectoryName(path)!, $"settings.corrupt-{stamp}.json");
            File.Move(path, aside, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
