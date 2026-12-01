using CrimsonAtomtic.RustInterop;

namespace CrimsonAtomtic.Ui.Services;

/// <summary>
/// Faction names, members and relations.
/// </summary>
public sealed partial class LocalizationProvider
{
    /// <summary>
    /// The localized name of <paramref name="factionKey"/>'s faction group
    /// ("Hernand", "Greymanes"), primary and secondary language. Null where
    /// the game has none — faction rows themselves carry no localized name.
    /// </summary>
    public (string? English, string? Secondary) ResolveFactionDisplayName(uint factionKey)
    {
        string? One(string lang)
        {
            _palocParts.TryGetValue(lang, out var parts);
            return DisplayOrFallback(_factionInfo, parts,
                (bridge, part) => bridge.LookupDisplayName(factionKey, part), _ => null);
        }
        var english = One(DefaultLanguage);
        var secondary = _secondaryLanguage is { } lang && lang != DefaultLanguage ? One(lang) : null;
        return (english, secondary);
    }

    /// <summary>
    /// The most common localized names among <paramref name="factionKey"/>'s
    /// members, most frequent first: the primary-language name, the
    /// secondary-language name of the same characters (null without a
    /// secondary language), and how many members carry it. Factions carry no
    /// name of their own; their members' names ("Hernandian Guard",
    /// "Bandit") are what a player recognises. Members without a
    /// primary-language name are skipped.
    /// </summary>
    public IReadOnlyList<(string Name, string? Secondary, int Count)> FactionMemberNames(uint factionKey, int top = 3)
    {
        if (_characterInfo is not { } info || !FactionMembers().TryGetValue(factionKey, out var members))
        {
            return [];
        }
        _palocParts.TryGetValue(DefaultLanguage, out var primary);
        NativePalocCatalog[]? secondary = null;
        if (_secondaryLanguage is { } lang && lang != DefaultLanguage)
        {
            _palocParts.TryGetValue(lang, out secondary);
        }
        var groups = new Dictionary<string, (string? Secondary, int Count)>(StringComparer.Ordinal);
        foreach (var key in members)
        {
            var name = DisplayOrFallback(info, primary, (b, part) => b.LookupDisplayName(key, part), _ => null);
            if (string.IsNullOrEmpty(name))
            {
                continue;
            }
            var g = groups.GetValueOrDefault(name);
            g.Secondary ??= secondary is null
                ? null
                : DisplayOrFallback(info, secondary, (b, part) => b.LookupDisplayName(key, part), _ => null);
            g.Count++;
            groups[name] = g;
        }
        return groups
            .OrderByDescending(kv => kv.Value.Count)
            .ThenBy(kv => kv.Key, StringComparer.Ordinal)
            .Take(top)
            .Select(kv => (kv.Key, kv.Value.Secondary, kv.Value.Count))
            .ToList();
    }

    /// <summary>
    /// A dye theme's name as the game shows it, English and secondary
    /// language: ("Hernandian Dye", "埃爾南德染劑"). (null, null) when the
    /// table or the PALOC lacks it.
    /// </summary>
    public (string? English, string? Secondary) ResolveDyeThemeName(uint colorGroupKey)
    {
        if (_dyeColorGroupInfo is not { } groups)
        {
            return (null, null);
        }
        string? One(string lang)
        {
            _palocParts.TryGetValue(lang, out var parts);
            return DisplayOrFallback(groups, parts, (b, part) => b.LookupDisplayName(colorGroupKey, part), _ => null);
        }
        var english = One(DefaultLanguage);
        var secondary = _secondaryLanguage is { } lang && lang != DefaultLanguage ? One(lang) : null;
        return (english, secondary);
    }

    /// <summary>
    /// The place name of a faction node as the game shows it ("Hernand
    /// Castle" / "埃爾南德城"), primary and secondary language. A node has no
    /// name of its own; it names a knowledge row whose title is the place.
    /// </summary>
    public (string? English, string? Secondary) ResolveFactionNodeName(uint nodeKey)
    {
        if (_factionNodeInfo is not { } nodes || _knowledgeInfo is not { } knowledge)
        {
            return (null, null);
        }
        string? One(string lang)
        {
            _palocParts.TryGetValue(lang, out var parts);
            return DisplayOrFallback(nodes, parts, (b, part) => b.LookupDisplayName(nodeKey, knowledge, part), _ => null);
        }
        var english = One(DefaultLanguage);
        var secondary = _secondaryLanguage is { } lang && lang != DefaultLanguage ? One(lang) : null;
        return (english, secondary);
    }

    /// <summary>
    /// Every faction group's name, English → secondary language (null without
    /// one): "Hernand" → "埃爾南德". In practice the groups are regions, so
    /// this localizes region labels that are keyed by their English name.
    /// </summary>
    public IReadOnlyDictionary<string, string?> FactionGroupNames()
    {
        var names = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (_factionInfo is not { } factions)
        {
            return names;
        }
        for (var i = 0; i < factions.EntryCount; i++)
        {
            if (factions.GetEntryKey(i) is { } key
                && ResolveFactionDisplayName(key) is { English: { } english } pair
                && (!names.TryGetValue(english, out var known) || known is null))
            {
                names[english] = pair.Secondary;
            }
        }
        return names;
    }

    /// <summary>
    /// Whether a faction comes from the base game or a DLC. A DLC's table
    /// repeats many base factions; those count as the base game's.
    /// </summary>
    public GameDataSource FactionSource(uint factionKey) =>
        _dlcFactionSource.TryGetValue(factionKey, out var dlc)
            ? new GameDataSource(true, dlc)
            : new GameDataSource(_factionInfo?.LookupStringKey(factionKey) is not null, null);

    /// <summary>As <see cref="FactionSource"/>, for a faction node.</summary>
    public GameDataSource FactionNodeSource(uint nodeKey) =>
        _dlcFactionNodeSource.TryGetValue(nodeKey, out var dlc)
            ? new GameDataSource(true, dlc)
            : new GameDataSource(_factionNodeInfo?.LookupStringKey(nodeKey) is not null, null);

    /// <summary>
    /// What two relation groups are to each other by default — the stance a
    /// faction takes toward another when the save has no relation row between
    /// them: War or BloodAlly (game data). Null for an
    /// unknown group or a group with itself.
    /// </summary>
    public FactionRelation? GroupRelation(uint groupA, uint groupB) =>
        _factionRelationGroupInfo?.LookupRelation(groupA, groupB) is { } r ? (FactionRelation)(int)r : null;

    /// <summary>
    /// A label a player recognises for <paramref name="factionKey"/>: its most
    /// common member name ("Hernandian Guard / 埃爾南德警衛隊"), else its
    /// internal row name, else the key.
    /// </summary>
    public string ResolveFactionLabel(uint factionKey)
    {
        if (FactionMemberNames(factionKey, 1) is [var top])
        {
            return top.Secondary is null || top.Secondary == top.Name ? top.Name : $"{top.Name} / {top.Secondary}";
        }
        var internalName = _factionInfo?.LookupStringKey(factionKey);
        return string.IsNullOrEmpty(internalName)
            ? factionKey.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : internalName;
    }

    private Dictionary<uint, List<uint>>? _factionMembers;

    /// <summary>FactionKey → member CharacterKeys, built once from characterinfo (DLC rows merged in).</summary>
    private Dictionary<uint, List<uint>> FactionMembers()
    {
        if (_factionMembers is { } cached)
        {
            return cached;
        }
        var map = new Dictionary<uint, List<uint>>();
        if (_characterInfo is { } info)
        {
            for (var i = 0; i < info.EntryCount; i++)
            {
                if (info.GetEntry(i) is { } e && info.LookupFactionKey(e.Key) is { } f and not 0)
                {
                    if (!map.TryGetValue(f, out var list))
                    {
                        map[f] = list = [];
                    }
                    list.Add(e.Key);
                }
            }
        }
        return _factionMembers = map;
    }

    /// <summary>
    /// Characters (base, plus each installed DLC's) that belong to <paramref name="factionKey"/>.
    /// This, not the faction's name, tells which faction a place's NPCs
    /// follow (Hernand's guards: Faction_Celeste_Hernand, 66). 0 without
    /// characterinfo.
    /// </summary>
    public int FactionMemberCount(uint factionKey) => _characterInfo?.FactionMemberCount(factionKey) ?? 0;
}
