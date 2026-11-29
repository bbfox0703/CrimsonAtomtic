using CrimsonAtomtic.RustInterop;

namespace CrimsonAtomtic.Ui.Services;

/// <summary>
/// From a save field's key to a name.
/// </summary>
public sealed partial class LocalizationProvider
{
    /// <summary>
    /// True when the given save-schema field <c>TypeName</c> has a
    /// name-resolution path — PALOC-backed (item / gimmick),
    /// table-driven (mission / quest / stage / knowledge / character / faction /
    /// gauge / skill), or hardcoded (InventoryKey). Lets callers
    /// cheaply gate UI work without trying a lookup that's bound to
    /// come back empty.
    /// </summary>
    public static bool CanResolveTypeName(string? typeName) =>
        typeName is not null
        && (TypeNameToTypeByte.ContainsKey(typeName)
            || TableDrivenKeyTypes.Contains(typeName)
            || typeName == "InventoryKey");

    /// <summary>
    /// Convenience: look up the same key in English and (if set) the
    /// user's secondary language. English-side ItemKey lookups fall
    /// back to the iteminfo internal name so users always see
    /// *something* for known items. The secondary language returns
    /// <c>null</c> on miss — duplicating the iteminfo string in both
    /// columns would just be noise. For non-item type bytes (faction,
    /// character) there's no equivalent fallback.
    /// </summary>
    public (string? English, string? Secondary) ResolveItemName(uint itemId) =>
        ResolveAt(ItemNameTypeByte, itemId);

    /// <summary>
    /// Same as <see cref="ResolveItemName"/> but pre-formatted as a
    /// single display string. Returns the empty string when neither
    /// language resolves. Shape:
    /// <list type="bullet">
    ///   <item>English only: <c>"Gold"</c></item>
    ///   <item>English + secondary: <c>"Gold / 黃金"</c></item>
    ///   <item>Secondary only (rare): <c>"黃金"</c></item>
    ///   <item>Neither: empty string.</item>
    /// </list>
    /// Both the per-field DataGrid wrapper and the per-element
    /// DataGrid wrapper route through this so the column formatting
    /// stays consistent.
    /// </summary>
    public string ResolveItemNameFormatted(uint itemId) =>
        FormatPair(ResolveAt(ItemNameTypeByte, itemId));

    /// <summary>
    /// Resolve a key whose schema TypeName indicates a known name
    /// namespace (<c>ItemKey</c> / <c>FactionKey</c> / <c>CharacterKey</c>
    /// / gimmick / <c>InventoryKey</c>, see <see cref="TypeNameToTypeByte"/>
    /// and <see cref="InventoryContainerLabels"/>). Returns the empty
    /// string when <paramref name="typeName"/> isn't a resolvable
    /// namespace, or when the key has no entry. The VM-side wrappers
    /// route every name column through this single entry point.
    /// </summary>
    public string ResolveByFieldTypeName(string? typeName, uint key)
    {
        if (typeName == "InventoryKey")
        {
            // InventoryKey lives outside PALOC entirely — labels are
            // a hardcoded table sourced from inspecting live saves.
            return InventoryContainerLabels.GetValueOrDefault(key, string.Empty);
        }
        return FormatPair(ResolveByFieldTypeNamePair(typeName, key));
    }

    /// <summary>
    /// <see cref="ResolveByFieldTypeName"/> as its two sides, English and
    /// the secondary language, for callers that match or show them apart.
    /// (null, null) when nothing resolves.
    /// </summary>
    public (string? English, string? Secondary) ResolveByFieldTypeNamePair(string? typeName, uint key)
    {
        if (typeName == "InventoryKey")
        {
            var label = InventoryContainerLabels.GetValueOrDefault(key);
            return (label, null);
        }
        // Table-driven Key bridges (Mission/Quest/Stage/Knowledge/Gauge/
        // Skill/Gimmick/SubLevel) resolve through their dedicated
        // .pabgb files. Tried first because some of these (e.g.
        // MissionKey) numerically collide with item keys at PALOC 0x70 —
        // routing through the table-driven path avoids leaking the
        // wrong-namespace answer through.
        if (typeName is not null && TableDrivenKeyTypes.Contains(typeName))
        {
            var bridgeResult = ResolveViaKeyTable(typeName, key);
            if (!string.IsNullOrEmpty(bridgeResult.English) || !string.IsNullOrEmpty(bridgeResult.Secondary))
            {
                return bridgeResult;
            }
            // Bridge didn't cover this value. For GimmickInfoKey /
            // LevelGimmickSceneObjectInfoKey, the legacy PALOC-byte-0x00
            // path may still resolve (scene-object slice). Fall through
            // to the byte-map check below — for TypeNames that aren't
            // in TypeNameToTypeByte (Mission/Quest/Stage/Knowledge/…),
            // the fall-through returns empty, same as before.
        }
        if (typeName is null
            || !TypeNameToTypeByte.TryGetValue(typeName, out var typeByte))
        {
            return (null, null);
        }
        return ResolveAt(typeByte, key);
    }

    /// <summary>
    /// High-level: resolve a <c>CharacterKey</c> to its best-scoring
    /// NPC portrait DDS path against <paramref name="portraitListBuffer"/>
    /// (the raw NUL-separated buffer from
    /// <see cref="IPazExtractor.ListNpcPortraits"/>). Returns
    /// <c>null</c> when:
    /// <list type="bullet">
    ///   <item>characterinfo.pabgb wasn't loaded (no game install);</item>
    ///   <item>the default-language PALOC wasn't loaded;</item>
    ///   <item>the bridge couldn't match the key to any portrait.</item>
    /// </list>
    /// The English PALOC drives the match because the bridge's
    /// fuzzy scorer needs the English display name to compare against
    /// the English-name-derived portrait filenames Pearl Abyss ships.
    /// </summary>
    public (string Path, int Score)? ResolvePortraitForCharacter(
        uint characterKey, ReadOnlySpan<byte> portraitListBuffer)
    {
        if (_characterInfo is null)
        {
            return null;
        }
        if (!_palocParts.TryGetValue(DefaultLanguage, out var parts))
        {
            return null;
        }
        // Best score across the language's parts. Pre-2.01 that is a
        // single part, so this reduces to the old single call.
        (string Path, int Score)? best = null;
        foreach (var part in parts)
        {
            var hit = _characterInfo.ResolvePortrait(characterKey, part, portraitListBuffer);
            if (hit is { } h && (best is null || h.Score > best.Value.Score))
            {
                best = h;
            }
        }
        return best;
    }

    /// <summary>
    /// Resolve a Key value through its dedicated <c>*.pabgb</c> bridge
    /// (Mission / Quest / Stage / Knowledge / Gauge / Skill). Each entry
    /// in <see cref="TableDrivenKeyTypes"/> routes here; the dispatch
    /// picks the right bridge by TypeName.
    ///
    /// <para>Resolution preference, per bridge:</para>
    /// <list type="bullet">
    ///   <item>If the bridge supports the hash-hop chain (Mission /
    ///   Quest / Stage / Knowledge), try <c>LookupDisplayName</c>
    ///   against the loaded PALOC — that's the localized title.</item>
    ///   <item>On miss (or for bridges without a PALOC chain — Gauge
    ///   and Skill), fall back to <c>LookupStringKey</c>, the internal
    ///   ASCII identifier from the <c>.pabgb</c> row.</item>
    ///   <item>If neither lookup hits, the column blanks. Showing
    ///   nothing is better than misattributing a value to the wrong
    ///   namespace (the bug the table-driven path is designed to
    ///   avoid).</item>
    /// </list>
    /// </summary>
    private (string? English, string? Secondary) ResolveViaKeyTable(string typeName, uint key)
    {
        var english = ResolveKeyTableOne(typeName, key, DefaultLanguage);
        var secondaryLanguage = _secondaryLanguage;
        var secondary = secondaryLanguage is null
            ? null
            : ResolveKeyTableOne(typeName, key, secondaryLanguage);
        return (english, secondary);
    }

    private string? ResolveKeyTableOne(string typeName, uint key, string langCode)
    {
        _palocParts.TryGetValue(langCode, out var paloc);
        var name = ResolveBaseKeyTable(typeName, key, paloc);
        if (!string.IsNullOrEmpty(name) || !_dlcKeyResolvers.TryGetValue(typeName, out var resolvers))
        {
            return name;
        }
        foreach (var resolve in resolvers)
        {
            if (resolve(key, paloc) is { Length: > 0 } dlcName)
            {
                return dlcName;
            }
        }
        return name;
    }

    private string? ResolveBaseKeyTable(string typeName, uint key, NativePalocCatalog[]? paloc)
    {
        return typeName switch
        {
            "MissionKey"    => DisplayOrFallback(_missionInfo, paloc,
                                                (bridge, part) => bridge.LookupDisplayName(key, part),
                                                bridge => bridge.LookupStringKey(key)),
            "QuestKey"      => DisplayOrFallback(_questInfo, paloc,
                                                (bridge, part) => bridge.LookupDisplayName(key, part),
                                                bridge => bridge.LookupStringKey(key)),
            "StageKey"      => DisplayOrFallback(_stageInfo, paloc,
                                                (bridge, part) => bridge.LookupDisplayName(key, part),
                                                bridge => bridge.LookupStringKey(key)),
            "KnowledgeKey"  => DisplayOrFallback(_knowledgeInfo, paloc,
                                                (bridge, part) => bridge.LookupDisplayName(key, part),
                                                bridge => bridge.LookupStringKey(key)),
            // Gauge + Skill: no PALOC chain. Internal name only, same
            // value across all languages (so secondary-language columns
            // intentionally echo the English one — the alternative is a
            // blank secondary cell next to a populated primary cell,
            // which reads as "missing data").
            "QuestGaugeKey" => _questGaugeInfo?.LookupStringKey(key),
            "SkillKey"      => _skillInfo?.LookupStringKey(key),
            // Gimmick: hash hop at lo32=0x200. Same dispatch shape as
            // Mission/Quest/Stage/Knowledge. If the bridge returns
            // nothing, ResolveByFieldTypeName falls through to the
            // legacy PALOC-byte-0x00 path (the scene-object slice).
            "GimmickInfoKey"                 => DisplayOrFallback(_gimmickInfo, paloc,
                                                (bridge, part) => bridge.LookupDisplayName(key, part),
                                                bridge => bridge.LookupStringKey(key)),
            "LevelGimmickSceneObjectInfoKey" => DisplayOrFallback(_gimmickInfo, paloc,
                                                (bridge, part) => bridge.LookupDisplayName(key, part),
                                                bridge => bridge.LookupStringKey(key)),
            // SubLevel: Pattern A only — internal name is the label.
            "SubLevelKey"   => _subLevelInfo?.LookupStringKey(key),
            // Character: lo24 cat-byte strip + PALOC chain at lo32=0x30
            // (NO hash hop unlike Mission/Quest/Stage/Knowledge). Bridge
            // does the strip internally; we pass the raw u32 in.
            "CharacterKey"  => DisplayOrFallback(_characterInfo, paloc,
                                                (bridge, part) => bridge.LookupDisplayName(key, part),
                                                bridge => bridge.LookupStringKey(key)),
            // Store: internal name only — no PALOC chain yet for stores.
            // Same convention as QuestGauge / Skill (secondary language
            // intentionally echoes English).
            "StoreKey"      => _storeInfo?.LookupStringKey(key),
            // Dye color group: internal name only. Same across all
            // languages, so the secondary column intentionally mirrors
            // the primary (matches QuestGauge / Skill convention).
            "DyeColorGroupInfoKey" => _dyeColorGroupInfo?.LookupName(key),
            // StringInfoKey scalar: u32 Jenkins hash → reversed via the
            // already-loaded stringinfo bridge. Internal name only —
            // stringinfo doesn't ship localized titles.
            "StringInfoKey" => LookupStringInfo(key),
            // Niche bridges — internal name only (no PALOC chain).
            // Same convention as Store / QuestGauge / Skill: secondary
            // language intentionally echoes the English column.
            "FactionNodeKey"          => _factionNodeInfo?.LookupStringKey(key),
            "FactionKey"              => _factionInfo?.LookupStringKey(key),
            "FactionRelationGroupKey" => _factionRelationGroupInfo?.LookupStringKey(key),
            "HouseKey"                => _houseInfo?.LookupStringKey(key),
            "RoyalSupplyKey"          => _royalSupplyInfo?.LookupStringKey(key),
            "CraftToolKey"            => _craftToolInfo?.LookupStringKey(key),
            "CraftToolGroupKey"       => _craftToolGroupInfo?.LookupStringKey(key),
            "TriggerRegionKey"        => _triggerRegionInfo?.LookupStringKey(key),
            "GamePlayVariableKey"     => _gamePlayVariableInfo?.LookupStringKey(key),
            "GlobalGameEventInfoKey"  => _globalGameEventInfo?.LookupStringKey(key),
            "GlobalGameEventGroupKey" => _globalGameEventGroupInfo?.LookupStringKey(key),
            "GameAdviceInfoKey"       => _gameAdviceInfo?.LookupStringKey(key),
            "GameAdviceGroupKey"      => _gameAdviceGroupInfo?.LookupStringKey(key),
            "ReserveSlotKey"          => _reserveSlotInfo?.LookupStringKey(key),
            "RegionKey"               => _regionInfo?.LookupStringKey(key),
            "ItemGroupKey"            => _itemGroupInfo?.LookupStringKey(key),
            _               => null,
        };
    }

    /// <summary>
    /// Apply the "display-name preferred, internal-name fallback" rule
    /// generically. The PALOC parts may be null (catalog for
    /// the language wasn't loaded); in that case the display-name probe
    /// is skipped and only the internal-name fallback runs.
    /// </summary>
    private static string? DisplayOrFallback<TBridge>(
        TBridge? bridge,
        NativePalocCatalog[]? palocParts,
        Func<TBridge, NativePalocCatalog, string?> displayLookup,
        Func<TBridge, string?> internalLookup)
        where TBridge : class
    {
        if (bridge is null)
        {
            return null;
        }
        if (palocParts is not null)
        {
            foreach (var part in palocParts)
            {
                var display = displayLookup(bridge, part);
                if (!string.IsNullOrEmpty(display))
                {
                    return display;
                }
            }
        }
        return internalLookup(bridge);
    }

    /// <summary>
    /// Run <paramref name="lookup"/> against each PALOC part of
    /// <paramref name="langCode"/> in load order and return the first
    /// non-empty answer.
    ///
    /// <para>
    /// The <c>*_lookup_display_name</c> C ABI bridges take a single PALOC
    /// native handle, so a language the install splits across files (2.01
    /// onwards) cannot be handed over as one object. Namespaces don't
    /// overlap, so at most one part answers; pre-2.01 there is only one
    /// part and this is the old single call.
    /// </para>
    /// </summary>
    private string? FirstDisplayName(string langCode, Func<NativePalocCatalog, string?> lookup)
    {
        if (!_palocParts.TryGetValue(langCode, out var parts))
        {
            return null;
        }
        foreach (var part in parts)
        {
            var hit = lookup(part);
            if (!string.IsNullOrEmpty(hit))
            {
                return hit;
            }
        }
        return null;
    }

    /// <summary>
    /// Shared lookup core: returns (english, secondary) for one
    /// (typeByte, key) pair. The iteminfo fallback only kicks in for
    /// the item-name byte — there's no equivalent table for characters
    /// or factions.
    /// </summary>
    private (string? English, string? Secondary) ResolveAt(byte typeByte, uint key)
    {
        var english = LookupName(typeByte, key, DefaultLanguage);
        if (string.IsNullOrEmpty(english) && typeByte == ItemNameTypeByte)
        {
            english = ItemInfoStringKey(key);
        }
        var secondaryLanguage = _secondaryLanguage;
        var secondary = secondaryLanguage is null
            ? null
            : LookupName(typeByte, key, secondaryLanguage);
        return (english, secondary);
    }
}
