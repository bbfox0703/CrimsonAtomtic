using System.Globalization;
using CrimsonAtomtic.RustInterop;

namespace CrimsonAtomtic.Ui.Services;

/// <summary>
/// PALOC languages: which exist, loading one, and raw lookups in it.
/// </summary>
public sealed partial class LocalizationProvider
{
    private void DiscoverLanguages(string gameRoot)
    {
        _languageSources.Clear();
        foreach (var (code, source) in ProbeLanguages(gameRoot))
        {
            _languageSources[code] = [source];
        }
        // A DLC only extends a language the base install ships.
        foreach (var dlc in GameDataLayout.DlcNames(gameRoot))
        {
            var dlcRoot = Path.Combine(gameRoot, GameDataLayout.DlcDirectory, dlc);
            foreach (var (code, source) in ProbeLanguages(dlcRoot))
            {
                if (_languageSources.TryGetValue(code, out var sources))
                {
                    sources.Add(source);
                }
            }
        }
    }

    private Dictionary<string, (string Pamt, string Directory, IReadOnlyList<string> Files)>
        ProbeLanguages(string root)
    {
        var found = new Dictionary<string, (string, string, IReadOnlyList<string>)>(
            StringComparer.OrdinalIgnoreCase);
        for (var n = PalocGroupRange.Lo; n <= PalocGroupRange.Hi; n++)
        {
            var pamt = Path.Combine(root, $"{n:D4}", "0.pamt");
            if (!File.Exists(pamt))
            {
                continue;
            }
            foreach (var code in KnownLanguageCodes)
            {
                if (found.ContainsKey(code))
                {
                    continue; // first hit wins
                }
                // Probe by listing rather than extracting: the resolver
                // reports whichever layout this install ships (one blob per
                // language through 2.00, one file per namespace from 2.01)
                // and returns null when the language isn't in this group.
                // We deliberately do NOT read the bytes here — caching all
                // 14 language catalogs eagerly would consume ~350 MB; they
                // are extracted lazily on first request in TryLoadCatalog.
                // A manifest that cannot be read (a broken DLC) costs that
                // group's languages, not the bootstrap.
                try
                {
                    if (GameDataLayout.ResolvePalocFiles(_paz, pamt, code) is { } files)
                    {
                        found[code] = (pamt, files.Directory, files.Files);
                    }
                }
                catch (CrimsonSaveException ex)
                {
                    NoteLoadFailure(ex);
                    break;
                }
            }
        }
        return found;
    }

    private bool TryLoadCatalog(string langCode)
    {
        if (_catalogs.ContainsKey(langCode))
        {
            return true;
        }
        if (_gameRoot is null || !_languageSources.TryGetValue(langCode, out var sources))
        {
            return false;
        }
        try
        {
            var loaded = new List<NativePalocCatalog>();
            try
            {
                for (var s = 0; s < sources.Count; s++)
                {
                    var src = sources[s];
                    var before = loaded.Count;
                    try
                    {
                        foreach (var file in src.Files)
                        {
                            var bytes = _paz.ExtractFile(src.Pamt, src.Directory, file);
                            loaded.Add(NativePalocCatalog.LoadFromBytes(bytes));
                        }
                    }
                    catch (Exception ex) when (s > 0 && ex is CrimsonSaveException or IOException)
                    {
                        // A DLC source (index > 0) that fails to load is
                        // dropped on its own; the base language still loads.
                        loaded.Skip(before).ToList().ForEach(p => p.Dispose());
                        loaded.RemoveRange(before, loaded.Count - before);
                    }
                }
            }
            catch
            {
                // Partial load: nothing is registered yet, so the handles
                // opened so far would leak. Close them before rethrowing
                // into the per-language degrade-gracefully catches below.
                loaded.ForEach(p => p.Dispose());
                throw;
            }
            var parts = loaded.ToArray();
            // A single-file language is its own catalog; a split one is
            // queried part by part. Either way _catalogs owns the result.
            IPalocCatalog cat = parts.Length == 1 ? parts[0] : new MultiPalocCatalog(parts);
            _catalogs[langCode] = cat;
            _palocParts[langCode] = parts;
            // Pre-walk the catalog to build the (typeByte, key) → name
            // map for the type bytes we care about. One-time per-language
            // cost; turns every subsequent name resolution into an O(1)
            // dictionary lookup.
            _namesByLang[langCode] = BuildNameMap(cat);
            return true;
        }
        catch (CrimsonSaveException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// Walk every entry in <paramref name="cat"/>, keep the ones whose
    /// decoded <c>string_key</c> is a u64 with a type byte in
    /// <see cref="NameTypeBytes"/>, and build a <c>(typeByte, key) → value</c>
    /// map. Duplicate (typeByte, key) pairs resolve by last-wins. ~180k
    /// entries on the English table; the walk costs ~1-2 s per language
    /// on SSD.
    /// </summary>
    private static Dictionary<(byte, uint), string> BuildNameMap(IPalocCatalog cat)
    {
        // Each captured type byte contributes ~6k entries in 1.06's
        // English table; capacity hint stays generous to avoid rehash
        // during the walk.
        var map = new Dictionary<(byte, uint), string>(
            capacity: Math.Max(1, cat.EntryCount / 8));
        for (var i = 0; i < cat.EntryCount; i++)
        {
            var entry = cat.GetEntry(i);
            if (entry is null)
            {
                continue;
            }
            if (!ulong.TryParse(entry.Value.Key, NumberStyles.Integer,
                                CultureInfo.InvariantCulture, out var sid))
            {
                // Non-numeric keys exist for non-item entries (e.g. UI
                // strings); skip silently.
                continue;
            }
            var typeByte = (byte)(sid & 0xFFul);
            if (!NameTypeBytes.Contains(typeByte))
            {
                continue;
            }
            var upper = (uint)(sid >> 32);
            map[(typeByte, upper)] = entry.Value.Value;
        }
        return map;
    }

    /// <summary>
    /// Resolve <paramref name="key"/> against a specific loaded catalog,
    /// defaulting to <see cref="DefaultLanguage"/> when
    /// <paramref name="langCode"/> is null. Returns <c>null</c> when the
    /// requested catalog isn't loaded or the key is absent.
    /// </summary>
    public string? Lookup(string? key, string? langCode = null)
    {
        if (string.IsNullOrEmpty(key))
        {
            return null;
        }
        var code = langCode ?? DefaultLanguage;
        return _catalogs.TryGetValue(code, out var cat) ? cat.Lookup(key) : null;
    }

    /// <summary>
    /// Browse-localization helper — returns the <paramref name="index"/>th
    /// entry of a specific catalog (English by default). Lets the
    /// Browse Localization dialog enumerate the secondary catalog
    /// without poking at the raw native handle.
    /// </summary>
    public (string Key, string Value)? GetEntry(int index, string? langCode = null)
    {
        var code = langCode ?? DefaultLanguage;
        return _catalogs.TryGetValue(code, out var cat) ? cat.GetEntry(index) : null;
    }

    /// <summary>
    /// Number of entries in a given catalog (English by default).
    /// 0 when the catalog isn't loaded.
    /// </summary>
    public int EntryCountFor(string? langCode = null) =>
        _catalogs.TryGetValue(langCode ?? DefaultLanguage, out var cat) ? cat.EntryCount : 0;

    /// <summary>
    /// Low-level lookup: resolve <paramref name="key"/> at a specific
    /// PALOC <paramref name="typeByte"/> in the given language. Returns
    /// <c>null</c> when no entry exists. Callers usually want
    /// <see cref="ResolveByFieldTypeName"/> instead.
    /// </summary>
    public string? LookupName(byte typeByte, uint key, string langCode) =>
        _namesByLang.TryGetValue(langCode, out var map)
        && map.TryGetValue((typeByte, key), out var name)
            ? name
            : null;

    /// <summary>
    /// Drop one secondary language's tables. Removed from the maps at once,
    /// so no new lookup starts on them; disposed a little later, so a lookup
    /// already running on another thread finishes first.
    /// </summary>
    private void ReleaseLanguage(string lang)
    {
        if (lang == DefaultLanguage)
        {
            return;
        }
        _namesByLang.TryRemove(lang, out _);
        _palocParts.TryRemove(lang, out var parts);
        if (_catalogs.TryRemove(lang, out var cat))
        {
            _ = Task.Delay(TimeSpan.FromSeconds(30)).ContinueWith(_ =>
            {
                cat.Dispose();
                foreach (var part in parts ?? [])
                {
                    part.Dispose();
                }
            }, TaskScheduler.Default);
        }
    }
}
