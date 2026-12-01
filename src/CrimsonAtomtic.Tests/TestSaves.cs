namespace CrimsonAtomtic.Tests;

/// <summary>
/// The real save files the tests read: the snapshots in the private fixtures
/// repo, <c>crimson-rs-private/saves/crimsonatomtic/&lt;game version&gt;/&lt;name&gt;/save.save</c>
/// (its README says what each one is), newest game version first.
///
/// <para>
/// A game slot is played on, so what a test found in it yesterday can be gone
/// today; a snapshot stays. After a game patch the pool needs a save written
/// by that version, or a save-body drift reaches the editor before any test
/// sees it: docs/dev-workflow.md, "Test saves".
/// </para>
///
/// <para>
/// The repo is looked for next to this one, or where <c>CRIMSON_FIXTURES_DIR</c>
/// points (its <c>saves</c> folder). Without it, or with
/// <c>CRIMSON_TEST_LIVE_SAVES=1</c>, the game's own slots are read instead, most
/// recently written first. The list is taken once per run, and tests only read
/// these files; writes go to temp paths or scratch copies.
/// </para>
/// </summary>
internal static class TestSaves
{
    private const string PoolFolder = "crimsonatomtic";

    private static readonly Lazy<string[]> Saves = new(Discover);

    /// <summary>
    /// Every save, newest first. Empty when the machine has neither the
    /// fixtures repo nor a save folder (CI, fresh clone) — callers skip.
    /// </summary>
    public static IReadOnlyList<string> All() => Saves.Value;

    /// <summary>The first of <see cref="All"/>, or <c>null</c> when there is none.</summary>
    public static string? Newest() => Saves.Value.Length > 0 ? Saves.Value[0] : null;

    /// <summary>
    /// One save of the fixtures repo by its folder under <c>saves</c>, e.g.
    /// <c>2.06.01/marriage/6-divorced</c>, or <c>null</c> when it is not there.
    /// </summary>
    public static string? Fixture(string folder) =>
        FixturesRoot() is { } root && Path.Combine(root, folder, "save.save") is var path && File.Exists(path)
            ? path
            : null;

    /// <summary>Label for failure messages: where the save sits and the day it was written.</summary>
    public static string Describe(string path)
    {
        var folder = Path.GetDirectoryName(path);
        return $"{Path.GetFileName(Path.GetDirectoryName(folder))}/{Path.GetFileName(folder)} "
            + $"({File.GetLastWriteTime(path):yyyy-MM-dd})";
    }

    private static string[] Discover() =>
        Environment.GetEnvironmentVariable("CRIMSON_TEST_LIVE_SAVES") != "1" && Pool() is { Length: > 0 } pool
            ? pool
            : Live();

    private static string[] Pool()
    {
        if (FixturesRoot() is not { } root || Path.Combine(root, PoolFolder) is var pool && !Directory.Exists(pool))
        {
            return [];
        }
        return Directory.EnumerateDirectories(pool)
            .OrderByDescending(VersionOf)
            .ThenBy(dir => dir, StringComparer.Ordinal)
            .SelectMany(dir => Directory.EnumerateDirectories(dir).Order(StringComparer.Ordinal))
            .Select(dir => Path.Combine(dir, "save.save"))
            .Where(File.Exists)
            .ToArray();
    }

    /// <summary>The game version a pool folder is named after; a name that is no version sorts last.</summary>
    private static Version VersionOf(string folder) =>
        Version.TryParse(Path.GetFileName(folder), out var version) ? version : new Version(0, 0);

    private static string? FixturesRoot()
    {
        if (Environment.GetEnvironmentVariable("CRIMSON_FIXTURES_DIR") is { Length: > 0 } set)
        {
            return Directory.Exists(set) ? set : null;
        }
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "CrimsonAtomtic.slnx")))
            {
                var saves = Path.Combine(dir.FullName, "..", "crimson-rs-private", "saves");
                return Directory.Exists(saves) ? Path.GetFullPath(saves) : null;
            }
        }
        return null;
    }

    private static string[] Live()
    {
        var local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (string.IsNullOrEmpty(local))
        {
            return [];
        }
        var root = Path.Combine(local, "Pearl Abyss", "CD", "save");
        if (!Directory.Exists(root))
        {
            return [];
        }
        return Directory.EnumerateDirectories(root)
            .SelectMany(user => Directory.EnumerateDirectories(user))
            .Select(slot => Path.Combine(slot, "save.save"))
            .Where(path => File.Exists(path))
            .OrderByDescending(path => File.GetLastWriteTimeUtc(path))
            .ThenBy(path => path, StringComparer.Ordinal)
            .ToArray();
    }
}
