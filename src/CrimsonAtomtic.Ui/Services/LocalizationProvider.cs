using CrimsonAtomtic.RustInterop;

namespace CrimsonAtomtic.Ui.Services;

/// <summary>
/// Application-level service that owns the loaded iteminfo bridge +
/// per-language PALOC catalogs and exposes a single
/// <see cref="ResolveItemName"/> entry point.
///
/// Bootstrap (called once from <see cref="App.OnFrameworkInitializationCompleted"/>):
/// <list type="number">
///   <item>locate a Crimson Desert install via <c>IPlatformPaths.GameInstallRoot</c>;</item>
///   <item>PAZ-extract <c>iteminfo.pabgb</c> from group <c>0008</c> →
///         <c>NativeItemInfoCatalog</c>;</item>
///   <item>PAZ-extract <c>stringinfo.pabgb</c> (same group) →
///         <c>NativeStringInfoCatalog</c> for resolving icon-path
///         hashes harvested from iteminfo;</item>
///   <item>discover every available localization language by probing
///         <c>localizationstring_&lt;code&gt;.paloc</c> across the
///         well-known group range <c>0019..0050</c>;</item>
///   <item>eagerly load the English (<c>eng</c>) PALOC; lazy-load any
///         additional language on demand.</item>
/// </list>
///
/// Degrades cleanly when no install is found (probe gracefully fails;
/// the editor continues to function without resolved names).
/// </summary>
public sealed partial class LocalizationProvider : IDisposable
{
    /// <summary>The primary language. Always loaded when available.</summary>
    public const string DefaultLanguage = "eng";

    // Table stems only. Crimson Desert 2.01 renamed the gamedata directory
    // AND every extension (.pabgb/.pabgh -> .staticinfobody/.staticinfoheader)
    // without changing one byte of content, so the concrete directory and
    // filenames come from the layout resolved against the live install at
    // bootstrap (see GameDataLayout) rather than being spelled out here.
    private const string ItemInfoTable = "iteminfo";
    private const string StringInfoTable = "stringinfo";
    // Sibling tables in the same group-0008 gamedata directory.
    private const string MissionInfoTable     = "missioninfo";
    private const string QuestInfoTable       = "questinfo";
    private const string StageInfoTable       = "stageinfo";
    private const string KnowledgeInfoTable   = "knowledgeinfo";
    private const string QuestGaugeInfoTable  = "questgaugeinfo";
    private const string GimmickInfoTable     = "gimmickinfo";
    private const string CharacterInfoTable   = "characterinfo";
    private const string SubLevelInfoTable    = "sublevelinfo";
    private const string SkillTable           = "skill";
    // Three dye gamedata tables, each a body + index pair in the same
    // group 0008 directory. Drive the Dye editor's color-group /
    // material dropdowns + per-prefab slot-count lookup.
    private const string DyeColorGroupTable = "dyecolorgroupinfo";
    private const string DyeTexturePalleteTable = "partprefabdyetexturepalleteinfo";
    private const string DyeSlotInfoTable = "partprefabdyeslotinfo";
    // storeinfo: two-file load (body + index, custom 6-byte shape).
    // Resolves StoreKey -> internal template name; drives the Vendor
    // Buyback dialog.
    private const string StoreInfoTable  = "storeinfo";
    // 14 niche name-only bridges, all in group 0008 next to iteminfo.
    // Order matches the new-session brief table. Four stems drop the
    // "info" suffix (royalsupply, globalgameevent, globalgameeventgroup,
    // reserveslot) - copy literally.
    private const string FactionNodeTable            = "factionnode";
    private const string FactionInfoTable            = "faction";
    private const string FactionRelationGroupTable   = "factionrelationgroup";
    private const string HouseInfoTable              = "houseinfo";
    private const string RoyalSupplyTable            = "royalsupply";
    private const string CraftToolInfoTable          = "crafttoolinfo";
    private const string CraftToolGroupInfoTable     = "crafttoolgroupinfo";
    private const string TriggerRegionInfoTable      = "triggerregioninfo";
    private const string GamePlayVariableInfoTable   = "gameplayvariableinfo";
    private const string GlobalGameEventTable        = "globalgameevent";
    private const string GlobalGameEventGroupTable   = "globalgameeventgroup";
    private const string GameAdviceInfoTable         = "gameadviceinfo";
    private const string GameAdviceGroupInfoTable    = "gameadvicegroupinfo";
    private const string ReserveSlotTable            = "reserveslot";
    private const string RegionInfoTable             = "regioninfo";
    private const string ItemGroupInfoTable          = "itemgroupinfo";

    /// <summary>
    /// Which archive naming the live install ships. Resolved once per
    /// bootstrap; defaults to the newest so a probe against a missing
    /// install still has a well-defined answer (every caller bails on the
    /// absent PAMT before it matters).
    /// </summary>
    private GameDataLayout _layout = GameDataLayout.Modern;

    /// <summary>
    /// Known PALOC language codes the game ships, each one checked to
    /// extract from its <c>localizationstring_&lt;code&gt;.paloc</c>.
    /// Order is by group
    /// number so the probe's first-pass discovery hits in the order the
    /// game stores them. Discovery probes each of these against every
    /// group in <see cref="PalocGroupRange"/>; codes that resolve are
    /// surfaced via <see cref="AvailableLanguages"/>.
    /// </summary>
    private static readonly string[] KnownLanguageCodes =
    [
        "kor",      // group 0019 — Korean
        "eng",      // group 0020 — English (the default)
        "jpn",      // group 0021 — Japanese
        "rus",      // group 0022 — Russian
        "tur",      // group 0023 — Turkish
        "spa-es",   // group 0024 — Spanish (Spain)
        "spa-mx",   // group 0025 — Spanish (Mexico, Latin America)
        "fre",      // group 0026 — French (note: "fre", NOT "fra")
        "ger",      // group 0027 — German
        "ita",      // group 0028 — Italian
        "pol",      // group 0029 — Polish
        "por-br",   // group 0030 — Portuguese (Brazil)
        "zho-tw",   // group 0031 — Chinese (Traditional)
        "zho-cn",   // group 0032 — Chinese (Simplified)
    ];

    /// <summary>
    /// Inclusive group range to probe for PALOC files. The highest
    /// language group the game has used is 0032 (zho-cn); probing up to
    /// 0050 leaves room for a language a patch adds.
    /// </summary>
    private static readonly (int Lo, int Hi) PalocGroupRange = (19, 50);

    private readonly IPazExtractor _paz;

    /// <summary>For each discovered language code, the manifest plus the
    /// archive directory and filename(s) holding it. One file through 2.00;
    /// 2.01 split each language into one file per namespace inside a
    /// per-language directory. The base install comes first, then one source
    /// per DLC that ships the language (2.04). Populated by Bootstrap.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, List<(string Pamt, string Directory, IReadOnlyList<string> Files)>> _languageSources =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Loaded catalogs, keyed by language code. Owns them.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, IPalocCatalog> _catalogs =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The same catalogs kept as their concrete parts, NOT owned (the
    /// entry in <see cref="_catalogs"/> owns them). The
    /// <c>*_lookup_display_name</c> bridges each take one PALOC <i>native
    /// handle</i>, so a language split across files — every language from
    /// 2.01 on — has to be offered to them one part at a time. See
    /// <see cref="FirstDisplayName"/>.
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, NativePalocCatalog[]> _palocParts =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Pre-built <c>(typeByte, key) → name</c> map per loaded language.
    /// Built once when a language's PALOC catalog loads by walking every
    /// entry and keeping the records whose type byte sits in
    /// <see cref="NameTypeBytes"/>. PALOC's <c>string_key</c> is a
    /// decimal-formatted u64 where bits 63..32 are the namespace key and
    /// bits 7..0 are a type byte (0x70 == item, 0x30 == character /
    /// faction). The middle 24 bits aren't predictable, so the only
    /// reliable lookup path is to scan once and key the resulting dict
    /// by (typeByte, upper32).
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Dictionary<(byte TypeByte, uint Key), string>> _namesByLang =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Type byte for the item-name flavour of a PALOC entry.</summary>
    private const byte ItemNameTypeByte = 0x70;

    /// <summary>
    /// Type byte for in-world interactable / scenery names — the home
    /// of <c>GimmickInfoKey</c>. Confirmed against 1.06: every
    /// harvested GimmickInfo key value (1002143 → "Grindstone", 1004966
    /// → "Anvil", 1007815 → "Skybridge Gate", 1003226 → "Abyss Nexus",
    /// …) resolves cleanly here, and high-numbered keys only have
    /// 0x00 entries (no namespace collision).
    /// </summary>
    private const byte GimmickNameTypeByte = 0x00;

    /// <summary>Type bytes captured by <see cref="BuildNameMap"/>.</summary>
    private static readonly HashSet<byte> NameTypeBytes =
    [
        ItemNameTypeByte,
        GimmickNameTypeByte,
    ];

    /// <summary>
    /// Maps a save-schema <c>TypeName</c> (the string the Rust decoder
    /// emits on each field, e.g. "ItemKey") to the PALOC type byte that
    /// holds the localized name for that namespace. Add a row here to
    /// extend coverage — no other code changes required.
    ///
    /// <para>
    /// <c>MissionKey</c> / <c>QuestKey</c> / <c>StageKey</c> /
    /// <c>KnowledgeKey</c> / <c>QuestGaugeKey</c> / <c>SkillKey</c> /
    /// <c>CharacterKey</c> are resolved through dedicated
    /// <c>*.pabgb</c> bridges in the new table-driven path (see
    /// <see cref="ResolveViaKeyTable"/>) — they don't sit at a single
    /// PALOC type byte and are routed by schema TypeName, not by
    /// integer namespace. <c>CharacterKey</c> in particular: the
    /// bridge strips a "cat byte" (hi-byte) the raw byte path can't,
    /// so leaving it on the byte path would surface wrong-namespace
    /// matches for FieldNPC spawn rows.
    /// </para>
    /// <para>
    /// <c>FactionKey</c> must never map here. Byte 0x30 is
    /// <c>character.paloc</c>'s: factions and
    /// characters share the 1,000,000+ key range, so <c>FactionKey
    /// 1000000</c> (Faction_Graymane, the player's faction) read as
    /// <c>CharacterKey 1000000</c> "Hernandian Guard" and six factions read
    /// as "Dusksong". Faction rows carry no localized name at all; the
    /// <c>faction</c> table bridge resolves the internal name.
    /// </para>
    /// </summary>
    private static readonly Dictionary<string, byte> TypeNameToTypeByte =
        new(StringComparer.Ordinal)
        {
            ["ItemKey"]                        = ItemNameTypeByte,
            ["GimmickInfoKey"]                 = GimmickNameTypeByte,
            // Scene-object gimmicks (discovered interactables in the
            // open world) live at the same 0x00 byte as GimmickInfo.
            // Confirmed against 1.06: every harvested
            // LevelGimmickSceneObjectInfoKey (1000003 → "Circus Pillar",
            // 1000043 → "Skybridge Gate", 1000109 → "Chair",
            // 1000121 → "Oak Barrel", …) cleanly resolves here.
            ["LevelGimmickSceneObjectInfoKey"] = GimmickNameTypeByte,
        };

    /// <summary>
    /// Schema TypeNames that resolve through the dedicated key-table
    /// bridges instead of (or before) a PALOC type byte scan. Routed by
    /// <see cref="ResolveViaKeyTable"/> — each entry corresponds to a
    /// <c>Native*InfoCatalog</c> field below. Resolution preference:
    /// PALOC-localized title (when the bridge ships
    /// <c>LookupDisplayName</c>) → internal name fallback → if both
    /// produce nothing AND the TypeName is also in
    /// <see cref="TypeNameToTypeByte"/>, fall through to the PALOC-byte
    /// path. The PALOC fallback matters specifically for
    /// <c>GimmickInfoKey</c> / <c>LevelGimmickSceneObjectInfoKey</c>:
    /// the new <c>gimmickinfo.pabgb</c> bridge covers most rows but
    /// not the legacy scene-object 0x00 slice, and we want both
    /// resolutions to reach the column.
    /// </summary>
    private static readonly HashSet<string> TableDrivenKeyTypes = new(StringComparer.Ordinal)
    {
        "MissionKey",
        "QuestKey",
        "StageKey",
        "KnowledgeKey",
        "QuestGaugeKey",
        "SkillKey",
        "GimmickInfoKey",
        "LevelGimmickSceneObjectInfoKey",
        "SubLevelKey",
        "CharacterKey",
        // Dye color group: bridge is already loaded for the Dye editor's
        // dropdown; routing it here lights up the resolved-name column
        // for ItemDyeSaveData._dyeColorGroupInfoKey (and any future
        // fields typed the same way).
        "DyeColorGroupInfoKey",
        // StoreKey: storeinfo.pabgb internal template name
        // ("Store_Her_General", "Store_BlackMarket", …). Lights up
        // StoreDataSaveData._storeKey rows in the resolved-name column +
        // labels the Vendor Buyback dialog's per-store header.
        "StoreKey",
        // StringInfoKey scalars: pre-computed Jenkins hashes. The
        // already-loaded stringinfo bridge reverses them in one hop —
        // covers UseItemReserveSlotElementSaveData._specialNameKey,
        // FactionNodeSubInnerEnableElementSaveData._levelNameKey, etc.
        // (Dynamic-array StringInfoKey fields like _usedTagList stay on
        // their original raw-array display path; only scalar fields
        // route through here.)
        "StringInfoKey",
        // 13 niche name-only bridges (impl_name_only_bridge!) — each
        // resolves the save-side key to the row's internal template name
        // ("DefaultHouse_Lv1", "Region_Pywel", "ItemGroup_Category_Equipment", …).
        // No PALOC chain on any of these; secondary-language column
        // intentionally mirrors English (matches QuestGauge / Skill convention).
        "HouseKey",                  // 4 rows
        "RoyalSupplyKey",            // 4 rows
        "CraftToolKey",              // 17 rows
        "CraftToolGroupKey",         // 10 rows
        "TriggerRegionKey",          // 12 rows
        "GamePlayVariableKey",       // 47 rows
        "GlobalGameEventInfoKey",    // 103 rows
        "GlobalGameEventGroupKey",   // 7 rows
        "GameAdviceInfoKey",         // 461 rows; PALOC chain deferred
        "GameAdviceGroupKey",        // 8 rows
        "ReserveSlotKey",            // 27 rows; PALOC chain deferred
        "RegionKey",                 // 1,004 rows
        "ItemGroupKey",              // 1,500 rows
        "FactionNodeKey",            // 1,158 rows — faction-stronghold node names
        "FactionKey",                // 135 rows (2.06) — "Faction_Graymane", …; no PALOC chain
        "FactionRelationGroupKey",   // 5 rows — Graymane / FriendlyCombat / HostileCombat / NPC_Common / Monster_Common
    };

    /// <summary>
    /// Hardcoded labels for the 18 <c>InventoryKey</c> containers the
    /// game ships. InventoryKey doesn't have a PALOC namespace — the
    /// small u16 values (1, 2, …, 20) collide with every other table
    /// that uses small integers — so the only honest resolution is a
    /// manually-maintained table.
    ///
    /// First-pass guesses (named by container content) were corrected
    /// by the user based on in-game knowledge: several "X items"
    /// containers are actually named after the camp upgrade / chest
    /// that holds them (Kuku Pot, Enhanced Kuku Cooler, Gatherables
    /// Chest, etc.). Run <c>Probe_InventoryKeyContainers</c> in the
    /// test project against a new save / patch to surface new keys;
    /// the *labels* themselves need an in-game check to get right.
    /// </summary>
    private static readonly Dictionary<uint, string> InventoryContainerLabels =
        new()
        {
            [1]  = "Camp & Contributions",
            [2]  = "Backpack",
            [5]  = "Quest Artifacts",
            [8]  = "Private Storage",
            [9]  = "Camp Trading Goods",
            [10] = "Valuables",
            [13] = "Kuku Pot",
            // 14 — observed to hold "Ordinary Gloves" in slot0; user
            // confirms it is NOT an equipment container (their gear
            // lives elsewhere). Leave un-labelled until identified.
            [16] = "Enhanced Kuku Cooler",
            [19] = "Gatherables Chest",
            [20] = "Collectibles",
        };

    /// <summary>The inventory containers that have a label, by <c>InventoryKey</c>.</summary>
    public static IReadOnlyDictionary<uint, string> InventoryContainers => InventoryContainerLabels;

    private NativeItemInfoCatalog? _itemInfo;
    private NativeStringInfoCatalog? _stringInfo;

    /// <summary>
    /// Each DLC's own iteminfo / stringinfo (2.04). Lookups fall back to them
    /// after a base miss. An install without DLC leaves both empty.
    /// </summary>
    private readonly List<NativeItemInfoCatalog> _dlcItemInfo = [];
    private readonly List<NativeStringInfoCatalog> _dlcStringInfo = [];

    /// <summary>
    /// Items only a DLC defines, in load order, enumerated after the base
    /// table. 242 DLC rows repeat a base key and stay out, so no item is
    /// listed twice.
    /// </summary>
    private readonly List<(uint ItemKey, string StringKey)> _dlcOnlyItems = [];

    /// <summary>The DLC (e.g. <c>dlc_01</c>) defining each item in
    /// <see cref="_dlcOnlyItems"/>.</summary>
    private readonly Dictionary<uint, string> _dlcOnlyItemSource = [];

    /// <summary>Owns each DLC's key-table bridges.</summary>
    private readonly List<IDisposable> _dlcBridges = [];

    /// <summary>The DLC defining each faction the base game lacks.</summary>
    private readonly Dictionary<uint, string> _dlcFactionSource = [];

    /// <summary>The DLC defining each faction node the base game lacks.</summary>
    private readonly Dictionary<uint, string> _dlcFactionNodeSource = [];

    /// <summary>(DLC name, table stem) pairs merged into their base bridge.</summary>
    private readonly HashSet<(string Dlc, string Table)> _mergedDlcTables = [];

    /// <summary>
    /// By field TypeName, one resolver per DLC table: <c>(key, PALOC parts of
    /// the asked language) → name</c>. Asked after the base bridge misses.
    /// </summary>
    private readonly Dictionary<string, List<Func<uint, NativePalocCatalog[]?, string?>>> _dlcKeyResolvers =
        new(StringComparer.Ordinal);
    private NativeMissionInfoCatalog? _missionInfo;
    private NativeQuestInfoCatalog? _questInfo;
    private NativeStageInfoCatalog? _stageInfo;
    private NativeKnowledgeInfoCatalog? _knowledgeInfo;
    private NativeQuestGaugeInfoCatalog? _questGaugeInfo;
    private NativeSkillInfoCatalog? _skillInfo;
    private NativeGimmickInfoCatalog? _gimmickInfo;
    private NativeCharacterInfoCatalog? _characterInfo;
    private NativeSubLevelInfoCatalog? _subLevelInfo;
    private NativeDyeColorGroupInfoCatalog? _dyeColorGroupInfo;
    private NativePartPrefabDyeTexturePalleteCatalog? _dyeTexturePalleteInfo;
    private NativePartPrefabDyeSlotInfoCatalog? _dyeSlotInfo;
    private NativeItemPartPrefabCatalog? _itemPartPrefab;
    private NativeStoreInfoCatalog? _storeInfo;
    // 13 niche name-only bridges, group 0008 (impl_name_only_bridge!).
    private NativeFactionNodeInfoCatalog? _factionNodeInfo;
    private NativeFactionInfoCatalog? _factionInfo;
    private NativeFactionRelationGroupCatalog? _factionRelationGroupInfo;
    private NativeHouseInfoCatalog? _houseInfo;
    private NativeRoyalSupplyInfoCatalog? _royalSupplyInfo;
    private NativeCraftToolInfoCatalog? _craftToolInfo;
    private NativeCraftToolGroupInfoCatalog? _craftToolGroupInfo;
    private NativeTriggerRegionInfoCatalog? _triggerRegionInfo;
    private NativeGamePlayVariableInfoCatalog? _gamePlayVariableInfo;
    private NativeGlobalGameEventInfoCatalog? _globalGameEventInfo;
    private NativeGlobalGameEventGroupInfoCatalog? _globalGameEventGroupInfo;
    private NativeGameAdviceInfoCatalog? _gameAdviceInfo;
    private NativeGameAdviceGroupInfoCatalog? _gameAdviceGroupInfo;
    private NativeReserveSlotInfoCatalog? _reserveSlotInfo;
    private NativeRegionInfoCatalog? _regionInfo;
    private NativeItemGroupInfoCatalog? _itemGroupInfo;
    private string? _gameRoot;
    private string? _secondaryLanguage;

    /// <summary>
    /// Item-icon resolver. Always non-null; <see cref="IconProvider.IsAvailable"/>
    /// tells the UI whether to bother rendering the icon column at all.
    /// Default instance points at a placeholder path that never exists —
    /// real wiring happens via <see cref="ConfigureIconProvider"/> at
    /// app startup once the platform paths are known.
    /// </summary>
    public IconProvider Icons { get; private set; } = new(string.Empty);

    /// <summary>
    /// NPC portrait resolver, lazy + on-demand. Always non-null;
    /// <see cref="PortraitProvider.IsAvailable"/> tells the UI whether
    /// to bother rendering a portrait column. Default instance points
    /// at a placeholder path — real wiring happens via
    /// <see cref="ConfigurePortraitProvider"/> at app startup once the
    /// platform paths AND the characterinfo bridge are bootstrapped.
    /// </summary>
    public PortraitProvider Portraits { get; private set; }

    public LocalizationProvider(IPazExtractor paz)
    {
        ArgumentNullException.ThrowIfNull(paz);
        _paz = paz;
        // Stub portrait provider; replaced in ConfigurePortraitProvider
        // after the platform paths and game install are known. Using a
        // stub keeps Portraits non-null so callers don't need to
        // null-guard the property itself.
        Portraits = new PortraitProvider(string.Empty, paz, this, null);
    }

    /// <summary>
    /// Re-seed the icon provider at <paramref name="rootDirectory"/>.
    /// Called once during bootstrap (with <c>%LOCALAPPDATA%\CrimsonAtomtic\IconCache\</c>)
    /// and again after Tools → Extract Icons so the Bitmap cache is
    /// dropped and the FileCount snapshot refreshes against the
    /// freshly-written .webp files.
    /// </summary>
    /// <returns>
    /// The provider that was displaced (the previous <see cref="Icons"/>),
    /// for the caller to dispose —
    /// it must NOT be disposed until any UI bound to its cached Bitmaps has
    /// rebuilt against the new provider, or live Image elements would
    /// reference a disposed Bitmap.
    /// </returns>
    public IconProvider ConfigureIconProvider(string rootDirectory)
    {
        var previous = Icons;
        Icons = new IconProvider(rootDirectory);
        return previous;
    }

    /// <summary>
    /// Re-seed the portrait provider at <paramref name="cacheRootDirectory"/>.
    /// Called once during bootstrap (with
    /// <c>%LOCALAPPDATA%\CrimsonAtomtic\PortraitCache\</c>) and again
    /// if the game install changes (Tools → Set Game Install Folder)
    /// so the new install's PAMT becomes the source for cold-path
    /// extraction. Disk-cached portraits from a previous game-root
    /// stay valid across the swap (filename keys on CharacterKey, not
    /// install path).
    /// </summary>
    /// <returns>
    /// The displaced portrait provider (previous <see cref="Portraits"/>),
    /// for the caller to dispose,
    /// deferring that until no UI is bound to its cached Bitmaps.
    /// </returns>
    public PortraitProvider ConfigurePortraitProvider(string cacheRootDirectory)
    {
        var previous = Portraits;
        Portraits = new PortraitProvider(cacheRootDirectory, _paz, this, _gameRoot);
        // Portraits refill on demand, so images from another game build are dropped.
        CacheStamp.ClearIfStale(Portraits.Root, CacheStamp.For(GameDataVersion?.DisplayString));
        return previous;
    }

    /// <summary>True when the iteminfo bridge AND the English PALOC are loaded.</summary>
    public bool IsLoaded => _itemInfo is not null && _catalogs.ContainsKey(DefaultLanguage);

    /// <summary>
    /// Crimson Desert install root the provider was bootstrapped against,
    /// or <c>null</c> when bootstrap didn't find one. Exposed so the
    /// icon-extraction action can resolve <c>0012/0.pamt</c> without
    /// re-running platform-path discovery.
    /// </summary>
    public string? GameRoot => _gameRoot;

    /// <summary>
    /// Parsed <c>meta/0.paver</c> for the bootstrapped install — the
    /// authoritative game-data version. <c>null</c> when no install
    /// root was detected OR the paver file couldn't be read, which
    /// <see cref="IsGameVersionUnreadable"/> tells apart.
    /// </summary>
    public GameDataVersion? GameDataVersion { get; private set; }

    /// <summary>
    /// True when <see cref="GameDataVersion"/> is null although the install
    /// has a version stamp: it could not be read, or its layout is unknown.
    /// </summary>
    public bool IsGameVersionUnreadable { get; private set; }

    /// <summary>The <see cref="CacheStamp"/> of the installed game, or null when unknown.</summary>
    public string? AssetCacheStamp => CacheStamp.For(GameDataVersion?.DisplayString);

    /// <summary>
    /// PAZ extractor the provider was constructed with. Exposed so
    /// downstream actions (icon extraction, future asset operations)
    /// can reuse the same instance instead of allocating a new one.
    /// </summary>
    public IPazExtractor Paz => _paz;

    /// <summary>Number of entries in the English PALOC, or 0 when not loaded.</summary>
    public int EntryCount =>
        _catalogs.TryGetValue(DefaultLanguage, out var cat) ? cat.EntryCount : 0;

    /// <summary>Number of items in the iteminfo bridge, or 0 when not loaded.</summary>
    public int ItemCount => (_itemInfo?.EntryCount ?? 0) + _dlcOnlyItems.Count;

    /// <summary>
    /// The DLC that defines <paramref name="itemKey"/> (e.g. <c>dlc_01</c>),
    /// or <c>null</c> for a base item or an unknown key.
    /// </summary>
    public string? ItemDlcName(uint itemKey) => _dlcOnlyItemSource.GetValueOrDefault(itemKey);

    /// <summary>
    /// Language codes discovered in the game install (e.g. <c>"eng"</c>,
    /// <c>"zho-tw"</c>, …). Always includes <see cref="DefaultLanguage"/>
    /// when bootstrap succeeded.
    /// </summary>
    public IReadOnlyCollection<string> AvailableLanguages => _languageSources.Keys.ToArray();

    /// <summary>
    /// User-selected secondary language code. <c>null</c> when only
    /// English should be displayed. Setting this triggers a lazy
    /// load (and disposes the previously-active secondary catalog if
    /// no other reference holds it — but currently we keep all loaded
    /// catalogs in memory for snappy switching).
    /// </summary>
    public string? SecondaryLanguage
    {
        get => _secondaryLanguage;
        set
        {
            // Normalise: empty / "eng" / same-as-default means "no secondary".
            var normalised = string.IsNullOrWhiteSpace(value)
                             || value.Equals(DefaultLanguage, StringComparison.OrdinalIgnoreCase)
                ? null
                : value;
            if (normalised is not null && !_languageSources.ContainsKey(normalised))
            {
                // Reject unknown codes silently — keep the previous value.
                return;
            }
            var previous = _secondaryLanguage;
            _secondaryLanguage = normalised;
            if (normalised is not null)
            {
                TryLoadCatalog(normalised);
            }
            if (previous is not null && previous != normalised)
            {
                ReleaseLanguage(previous);
            }
        }
    }

    /// <summary>
    /// The tables that failed to load during the last bootstrap and later
    /// loads, as "where: what" lines. Each failure degrades a feature
    /// (fewer names, no icons) rather than stopping the app, so this is the
    /// only place it shows.
    /// </summary>
    public IReadOnlyList<string> LoadFailures
    {
        get
        {
            lock (_loadFailures)
            {
                return _loadFailures.ToArray();
            }
        }
    }

    private readonly List<string> _loadFailures = new();

    private void NoteLoadFailure(Exception ex, [System.Runtime.CompilerServices.CallerMemberName] string where = "")
    {
        var code = ex is CrimsonSaveException cse ? $" ({CrimsonErrorCode.Name(cse.ErrorCode)})" : string.Empty;
        lock (_loadFailures)
        {
            _loadFailures.Add($"{where}: {ex.Message}{code}");
        }
        AppLog.Write("gamedata", $"{where}: {ex.Message}{code}");
    }

    /// <summary>
    /// The iteminfo table holding <paramref name="itemKey"/>: the base table
    /// when it has the row (242 DLC rows repeat a base key), else the first
    /// DLC that does. Falls back to the base table so a miss reads as one.
    /// </summary>
    private NativeItemInfoCatalog? ItemInfoFor(uint itemKey)
    {
        if (_dlcItemInfo.Count == 0 || _itemInfo?.LookupMaxStackCount(itemKey) is not null)
        {
            return _itemInfo;
        }
        foreach (var dlc in _dlcItemInfo)
        {
            if (dlc.LookupMaxStackCount(itemKey) is not null)
            {
                return dlc;
            }
        }
        return _itemInfo;
    }

    /// <summary>Resolve a StringInfoKey hash, base table first.</summary>
    private string? LookupStringInfo(uint hash)
    {
        if (_stringInfo?.LookupByHash(hash) is { } value)
        {
            return value;
        }
        foreach (var dlc in _dlcStringInfo)
        {
            if (dlc.LookupByHash(hash) is { } dlcValue)
            {
                return dlcValue;
            }
        }
        return null;
    }

    /// <summary>
    /// Item-name lookup. Kept for callers that already know they're
    /// dealing with an item ID. Forwards to <see cref="LookupName"/>
    /// at type byte 0x70.
    /// </summary>
    public string? LookupItemName(uint itemId, string langCode) =>
        LookupName(ItemNameTypeByte, itemId, langCode);

    /// <summary>
    /// iteminfo's internal identifier for the item (e.g.
    /// <c>"Pyeonjeon_Arrow"</c>). Useful as a fallback display when
    /// no PALOC entry exists.
    /// </summary>
    public string? ItemInfoStringKey(uint itemId) => ItemInfoFor(itemId)?.LookupStringKey(itemId);

    /// <summary>
    /// Enumerate one known item by index: the base iteminfo rows first,
    /// then the items only a DLC defines (see <see cref="ItemDlcName"/>).
    /// Returns <c>null</c> when the index is out of range. Used by the
    /// Item Picker dialog to walk every known item without re-extracting
    /// iteminfo.
    /// </summary>
    public (uint ItemKey, string StringKey)? GetItem(int index)
    {
        var baseCount = _itemInfo?.EntryCount ?? 0;
        if (index < baseCount)
        {
            return _itemInfo?.GetEntry(index);
        }
        index -= baseCount;
        return index >= 0 && index < _dlcOnlyItems.Count ? _dlcOnlyItems[index] : null;
    }

    /// <summary>
    /// Number of entries in the loaded <c>characterinfo.pabgb</c>.
    /// <c>0</c> when the bridge isn't loaded.
    /// </summary>
    public int CharacterCount => _characterInfo?.EntryCount ?? 0;

    /// <summary>
    /// Get the <c>(CharacterKey, InternalName)</c> pair at insertion
    /// index <paramref name="index"/>. Returns <c>null</c> when the
    /// bridge isn't loaded or <paramref name="index"/> is out of range.
    /// Drives the Browse Characters dialog. The key is the lo24 row
    /// key; save-side <c>_characterKey</c> values with a cat-byte
    /// still need the strip before they'll match.
    /// </summary>
    public (uint CharacterKey, string InternalName)? GetCharacter(int index) =>
        _characterInfo?.GetEntry(index);

    /// <summary>
    /// Number of entries in the loaded <c>knowledgeinfo.pabgb</c>.
    /// <c>0</c> when the bridge isn't loaded.
    /// </summary>
    public int KnowledgeCount => _knowledgeInfo?.EntryCount ?? 0;

    /// <summary>
    /// Get the <c>(KnowledgeKey, InternalName)</c> pair at insertion
    /// index <paramref name="index"/>. Returns <c>null</c> when the
    /// bridge isn't loaded or <paramref name="index"/> is out of range.
    /// Drives the Abyss-Gate bulk-unlock scan.
    /// </summary>
    public (uint KnowledgeKey, string InternalName)? GetKnowledge(int index) =>
        _knowledgeInfo?.GetEntry(index);

    /// <summary>
    /// Number of entries in the loaded <c>gimmickinfo.pabgb</c>.
    /// <c>0</c> when the bridge isn't loaded.
    /// </summary>
    public int GimmickCount => _gimmickInfo?.EntryCount ?? 0;

    // ── Dye gamedata bridges ────────────────────────────────────────────────
    //
    // Exposed for the Dye editor: color-group dropdown (10 named
    // groups) + material dropdown (11 palette tiers × 2-3 sub-records)
    // + (future) per-prefab slot-count lookup. All three are loaded
    // alongside the other catalogs in TryBootstrapDyeGamedata.

    /// <summary>
    /// Get the <c>(GimmickInfoKey, InternalName)</c> pair at insertion
    /// index <paramref name="index"/>. Returns <c>null</c> when the
    /// bridge isn't loaded or <paramref name="index"/> is out of range.
    /// </summary>
    public (uint GimmickInfoKey, string InternalName)? GetGimmick(int index) =>
        _gimmickInfo?.GetEntry(index);

    /// <summary>
    /// Enumerate every loaded gimmick entry whose internal name
    /// contains <b>any</b> of <paramref name="substrings"/>
    /// (case-insensitive). Returns an empty sequence when the bridge
    /// isn't loaded. Substring match (not prefix) — gimmick internal
    /// names are descriptive (e.g. <c>gimmick_abyssone_bridge_gate_01</c>)
    /// so substring catches more than prefix would.
    /// </summary>
    public IEnumerable<(uint GimmickInfoKey, string InternalName)>
        EnumerateGimmicksByNameContains(params string[] substrings)
    {
        if (_gimmickInfo is null || substrings is null || substrings.Length == 0)
        {
            yield break;
        }
        var count = _gimmickInfo.EntryCount;
        for (var i = 0; i < count; i++)
        {
            var entry = _gimmickInfo.GetEntry(i);
            if (entry is not { } e || string.IsNullOrEmpty(e.Name))
            {
                continue;
            }
            foreach (var s in substrings)
            {
                if (e.Name.Contains(s, StringComparison.OrdinalIgnoreCase))
                {
                    yield return e;
                    break;
                }
            }
        }
    }

    /// <summary>
    /// Enumerate every loaded knowledge entry whose internal name
    /// matches at least one of <paramref name="namePrefixes"/>
    /// (case-insensitive ordinal). Returns an empty sequence when
    /// the bridge isn't loaded. Used by the Abyss-Gate bulk-unlock
    /// flow to harvest every <c>AbyssGate_*</c> /
    /// <c>Knowledge_AbyssRuins_HyperSpace_*</c> /
    /// <c>Knowledge_LevelGimmickIcon_AbyssGate*</c> key from
    /// <c>knowledgeinfo.pabgb</c> without vendoring a JSON pack.
    /// </summary>
    public IEnumerable<(uint KnowledgeKey, string InternalName)>
        EnumerateKnowledgeByNamePrefix(params string[] namePrefixes)
    {
        if (_knowledgeInfo is null || namePrefixes is null || namePrefixes.Length == 0)
        {
            yield break;
        }
        var count = _knowledgeInfo.EntryCount;
        for (var i = 0; i < count; i++)
        {
            var entry = _knowledgeInfo.GetEntry(i);
            if (entry is not { } e || string.IsNullOrEmpty(e.Name))
            {
                continue;
            }
            foreach (var prefix in namePrefixes)
            {
                if (e.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    yield return e;
                    break;
                }
            }
        }
    }

    /// <summary>
    /// Look up the localized display name for a <c>CharacterKey</c>
    /// against the language whose PALOC is loaded under
    /// <paramref name="langCode"/>. Returns <c>null</c> when:
    /// <list type="bullet">
    ///   <item>characterinfo.pabgb wasn't loaded;</item>
    ///   <item>the language's PALOC isn't loaded;</item>
    ///   <item>the key has no PALOC entry at <c>lo32 = 0x30</c>.</item>
    /// </list>
    /// </summary>
    public string? LookupCharacterDisplayName(uint characterKey, string langCode)
    {
        if (_characterInfo is null) return null;
        var bridge = _characterInfo;
        return FirstDisplayName(langCode, paloc => bridge.LookupDisplayName(characterKey, paloc));
    }

    /// <summary>
    /// Internal name (string_key) for a <c>CharacterKey</c> from
    /// <c>characterinfo.pabgb</c> — e.g. <c>"Damian"</c>,
    /// <c>"Riding_Horse_Tiuta_Unique_2050_kliff"</c>,
    /// <c>"NHM_Unique_Shane_OneHandBow_410"</c>. Useful as a fallback
    /// label when the display PALOC misses, and as a category signal
    /// (the Riding_*/Animal_*/NHM_*/NOM_* prefixes correspond to the
    /// in-game mount / vehicle / wild-animal / NPC taxonomy).
    ///
    /// Returns <c>null</c> when the characterinfo bridge isn't loaded
    /// or the key isn't in the catalog.
    /// </summary>
    public string? LookupCharacterInternalName(uint characterKey) =>
        _characterInfo?.LookupStringKey(characterKey);

    /// <summary>
    /// Mount / vehicle / animal template-name prefixes that the editor
    /// treats as "player-controlled" when the strict
    /// <see cref="ItemRecordFlags.IsPlayerOwned"/> flag misses (i.e.
    /// the enclosing mercenary has <c>_ownedCharacterKey</c> absent).
    /// Pearl Abyss uses these consistently across 1.05–1.07; sanity-
    /// check against a fresh save after a new patch.
    /// </summary>
    /// <remarks>
    /// Source: <c>vendor/crimson-rs/docs/dye-editor-scope.md</c>
    /// §"C# editor — IS_PLAYER_OWNED widening recipe".
    /// </remarks>
    private static readonly string[] PlayerMountNamePrefixes =
    {
        "Riding_",   // Tiuta horses, balloons, wagons, …
        "Animal_",   // tamed wild animals (Black Horse, Stefano, …)
        "Vehicle_",  // generic vehicle templates
    };

    /// <summary>
    /// Decide whether an <see cref="ItemRecord"/> from
    /// <see cref="ISaveLoader.ListAllItems"/> should be exposed in the
    /// editor's equipment-related UI tabs (dye / gem socket / item
    /// edit / search).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Fast path: the strict
    /// <see cref="ItemRecordFlags.IsPlayerOwned"/> flag covers the
    /// common case (619 / 829 records on the slot103 baseline).
    /// </para>
    /// <para>
    /// Slow path: for mercenary kinds without the flag set, resolve
    /// the owner's template name via <see cref="LookupCharacterInternalName"/>
    /// and admit any whose name starts with
    /// <c>Riding_*</c> / <c>Animal_*</c> / <c>Vehicle_*</c>. This
    /// widens the slot103 acceptance from 619 to 627 records (the
    /// 3 Tiuta_kliff equip items + 5 Stefano equip items). NPC
    /// mercenaries still get rejected because their template names
    /// start with <c>NHM_*</c> / <c>NHW_*</c> / <c>NDM_*</c>.
    /// </para>
    /// <para>
    /// The C ABI does NOT promote
    /// <see cref="ItemRecordFlags.IsPlayerOwned"/> automatically for
    /// these mounts because doing so would couple the all-items hot
    /// path to a characterinfo.pabgb load on every refresh — keeping
    /// the widening on the C# side preserves the enumerator as a
    /// gamedata-free, no-allocation operation.
    /// </para>
    /// </remarks>
    public bool IsPlayerEditableItem(ItemRecord record)
    {
        if (record.IsPlayerOwned)
        {
            return true;
        }
        // Slow path only matters for mercenary kinds — active kinds
        // always carry the strict flag.
        if (record.Container != ContainerKind.MercenaryEquip &&
            record.Container != ContainerKind.MercenaryInventory)
        {
            return false;
        }
        var name = LookupCharacterInternalName(record.OwnerCharacterKey);
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }
        foreach (var prefix in PlayerMountNamePrefixes)
        {
            if (name.StartsWith(prefix, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Friendly source label for an <see cref="ItemRecord"/> — drives
    /// the "Bag" / "Equipped" / "Mount: …" column in the item-list
    /// editors (sockets / dye / future search). Single source of
    /// truth so both editors render consistently.
    /// </summary>
    /// <remarks>
    /// Inventory rows resolve through
    /// <see cref="ResolveByFieldTypeName"/> against the record's
    /// <see cref="ItemRecord.InventoryKey"/> (the actual
    /// <c>_inventoryKey</c> value, NOT the list position); mercenary
    /// rows resolve the owner via <see cref="LookupCharacterInternalName"/>.
    /// </remarks>
    public string FormatItemSourceLabel(ItemRecord record)
    {
        switch (record.Container)
        {
            case ContainerKind.Inventory:
                var bagLabel = ResolveByFieldTypeName("InventoryKey", record.InventoryKey);
                return string.IsNullOrEmpty(bagLabel)
                    ? $"InventoryKey {record.InventoryKey}"
                    : bagLabel;
            case ContainerKind.ActiveEquip:
                return UiText.Get("SourceEquipped", "Equipped");
            case ContainerKind.ActiveUseReserve:
                return UiText.Get("SourceQuickUseReserve", "Quick-Use Reserve");
            case ContainerKind.MercenaryEquip:
            case ContainerKind.MercenaryInventory:
                var ownerName = LookupCharacterInternalName(record.OwnerCharacterKey)
                                ?? $"CharacterKey {record.OwnerCharacterKey}";
                var suffix = record.Container == ContainerKind.MercenaryEquip
                    ? UiText.Get("SourceEquipped", "Equipped")
                    : UiText.Get("SourceInventory", "Inventory");
                return record.OwnerIsMainMercenary
                    ? $"{ownerName} (Main, {suffix})"
                    : $"{ownerName} ({suffix})";
            default:
                return $"ContainerKind {(uint)record.Container}";
        }
    }

    /// <summary>
    /// Game-defined max_stack_count for an item. Returns <c>null</c>
    /// when the iteminfo bridge isn't loaded or the key isn't known.
    /// Drives the "Set to max stack" UX in the edit panel.
    /// </summary>
    public ulong? GetItemMaxStackCount(uint itemKey) =>
        ItemInfoFor(itemKey)?.LookupMaxStackCount(itemKey);

    /// <summary>
    /// One-shot static-metadata snapshot for <paramref name="itemKey"/>.
    /// Returns <c>null</c> when iteminfo isn't loaded yet or the key
    /// isn't in the table. The detail pane in FindItemsWindow drives
    /// off this — pair with <see cref="LookupItemName"/> + the existing
    /// stack / icon / socket helpers to render a complete item card.
    /// </summary>
    public ItemInfoSummary? LookupItemInfoSummary(uint itemKey) =>
        ItemInfoFor(itemKey)?.LookupSummary(itemKey);

    /// <summary>
    /// <c>StringInfoKey</c> (u32 hash) of each of an item's icons, in
    /// the order the item lists them. Pair with
    /// <see cref="ResolveStringInfoHash(uint)"/> to get the underlying
    /// texture filename. Empty when the iteminfo bridge isn't loaded or
    /// the item has no icon.
    /// </summary>
    public IReadOnlyList<uint> GetItemIconPathHashes(uint itemKey) =>
        ItemInfoFor(itemKey)?.LookupIconPathHashes(itemKey) ?? [];

    /// <summary>
    /// Catalog <c>MissionKey</c> (u32) the iteminfo entry's
    /// <c>look_detail_mission_info</c> field points at. Returns
    /// <c>null</c> when the bridge isn't loaded OR the item has no
    /// mission link (the field is 0 — vanilla items).
    /// </summary>
    /// <remarks>
    /// Quest-reward items (the Sealed Abyss Artifact series) point at
    /// the catalog mission key of the challenge that rewards them.
    /// Drives the "Mark Challenge Complete" button's gating predicate
    /// — only enables when an item with this mission link is currently
    /// in the player's inventory.
    /// </remarks>
    public uint? GetItemLookDetailMissionInfo(uint itemKey) =>
        ItemInfoFor(itemKey)?.LookupLookDetailMissionInfo(itemKey);

    /// <summary>Whether a character can be married, or null when the game data does not say.</summary>
    public bool? IsMarriageable(uint characterKey) => _characterInfo?.LookupMarriageable(characterKey);

    /// <summary>
    /// True when the stringinfo bridge is loaded. Lets the icon-extraction
    /// pipeline gate its action UI cheaply — without this, the only
    /// signal would be a null return from <see cref="ResolveStringInfoHash"/>
    /// for every probe.
    /// </summary>
    public bool HasStringInfo => _stringInfo is not null;

    /// <summary>
    /// Resolve a <c>StringInfoKey</c> hash (u32) to its underlying string
    /// value — most often a texture filename like
    /// <c>cd_icon_arrow_basic.dds</c> referenced from iteminfo's
    /// <c>icon_path</c> field. Returns <c>null</c> when the bridge
    /// isn't loaded or the hash doesn't appear in
    /// <c>stringinfo.pabgb</c>.
    /// </summary>
    public string? ResolveStringInfoHash(uint hash) =>
        LookupStringInfo(hash);

    /// <summary>
    /// Internal ASCII identifier for <paramref name="missionKey"/>
    /// (e.g. <c>Challenge_SealedArtifact_Vehicle_II</c> or
    /// <c>Mission_Intro_Tutorial_I</c>). <c>null</c> when the
    /// missioninfo bridge isn't loaded or the key isn't in the table —
    /// engine-internal negative-encoded keys (<c>0xFFFFxxxx</c>) always
    /// miss because they live outside the catalog namespace.
    /// </summary>
    public string? MissionInfoStringKey(uint missionKey) =>
        _missionInfo?.LookupStringKey(missionKey);

    /// <summary>
    /// Reverse lookup: missioninfo internal name → catalog
    /// <c>MissionKey</c>. Returns <c>null</c> when the bridge isn't
    /// loaded or the name isn't in the table.
    /// </summary>
    /// <remarks>
    /// Driven by the per-row "Mark Challenge Complete" recipe: given a
    /// catalog challenge name (e.g.
    /// <c>Challenge_SealedArtifact_Mastery_Shield_II</c>), the recipe
    /// looks up the corresponding <c>_2</c> follow-up sub-mission key
    /// (<c>Challenge_SealedArtifact_Mastery_Shield_II_2</c>) via this
    /// method to populate the new <c>MissionStateData</c> entry it
    /// creates. The reverse map is built lazily on first call (one
    /// pass over <see cref="NativeCatalog.EntryCount"/>
    /// entries — a few thousand u32→string pairs, ~10 ms one-time)
    /// and cached for subsequent lookups.
    /// </remarks>
    public uint? LookupMissionKeyByInternalName(string internalName)
    {
        ArgumentException.ThrowIfNullOrEmpty(internalName);
        var bridge = _missionInfo;
        if (bridge is null)
        {
            return null;
        }
        var map = _missionNameToKey ??= BuildMissionNameToKeyMap(bridge);
        return map.TryGetValue(internalName, out var k) ? k : null;
    }

    private Dictionary<string, uint>? _missionNameToKey;

    private static Dictionary<string, uint> BuildMissionNameToKeyMap(
        NativeMissionInfoCatalog bridge)
    {
        var n = bridge.EntryCount;
        var map = new Dictionary<string, uint>(n, StringComparer.Ordinal);
        for (var i = 0; i < n; i++)
        {
            var entry = bridge.GetEntry(i);
            if (entry is { } e && !string.IsNullOrEmpty(e.Name))
            {
                // First-wins on duplicate names (anchor-scan parser may
                // emit names containing U+FFFD — see the GetEntry
                // caveat in NativeKeyInfoCatalogs).
                map.TryAdd(e.Name, e.Key);
            }
        }
        return map;
    }

    /// <summary>
    /// Walk every iteminfo entry and return the <c>(itemKey, stringKey)</c>
    /// pairs whose <c>stringKey</c> starts with <paramref name="prefix"/>
    /// (ordinal). Empty result when the iteminfo bridge isn't loaded.
    /// O(n) over <see cref="ItemCount"/> — used by the bulk-edit
    /// "drop all Sealed Abyss Artifacts" path to harvest the artifact
    /// itemKey universe in one pass.
    /// </summary>
    public IReadOnlyList<(uint ItemKey, string StringKey)>
        EnumerateItemsByStringKeyPrefix(string prefix)
    {
        ArgumentException.ThrowIfNullOrEmpty(prefix);
        var list = new List<(uint, string)>();
        var count = ItemCount;
        for (var i = 0; i < count; i++)
        {
            var entry = GetItem(i);
            if (entry is { } e
                && e.StringKey is { Length: > 0 } sk
                && sk.StartsWith(prefix, StringComparison.Ordinal))
            {
                list.Add((e.ItemKey, sk));
            }
        }
        return list;
    }

    /// <summary>
    /// Every item (base, then DLC-only) whose iteminfo
    /// <c>category_info</c> equals <paramref name="category"/>, in
    /// enumeration order. Empty when iteminfo isn't loaded.
    /// </summary>
    public IReadOnlyList<uint> EnumerateItemsByCategory(ushort category)
    {
        var list = new List<uint>();
        var count = ItemCount;
        for (var i = 0; i < count; i++)
        {
            if (GetItem(i) is { } e
                && LookupItemInfoSummary(e.ItemKey) is { } s
                && s.CategoryInfo == category)
            {
                list.Add(e.ItemKey);
            }
        }
        return list;
    }

    /// <summary>
    /// True when <paramref name="itemKey"/> is in the engine's canonical gem
    /// set (iteminfo <c>item_type</c> 74 and <c>category_info</c> 2501, in the
    /// base table or a DLC's), which is what a socket accepts. Null when
    /// iteminfo is not loaded.
    /// </summary>
    public bool? IsGem(uint itemKey)
    {
        if (_itemInfo is not { } info)
        {
            return null;
        }
        var gems = _canonicalGems;
        if (gems is null)
        {
            gems = [];
            foreach (var table in _dlcItemInfo.Prepend(info))
            {
                for (var i = 0; table.GetCanonicalGemKey(i) is { } k; i++)
                {
                    gems.Add(k);
                }
            }
            _canonicalGems = gems;
        }
        return gems.Contains(itemKey);
    }

    // Built on first use from the loaded iteminfo; cleared with it.
    private HashSet<uint>? _canonicalGems;

    /// <summary>
    /// An item's English and secondary-language names. English falls back to
    /// the iteminfo internal name, then the key itself, so a cell never goes
    /// blank; secondary is null without a secondary language or a name in it.
    /// </summary>
    public (string English, string? Secondary) ItemNames(uint itemKey) =>
        (LookupItemName(itemKey, DefaultLanguage)
            ?? ItemInfoStringKey(itemKey)
            ?? itemKey.ToString(System.Globalization.CultureInfo.InvariantCulture),
         string.IsNullOrEmpty(SecondaryLanguage) ? null : LookupItemName(itemKey, SecondaryLanguage));

    /// <summary>The two sides as one label: <c>"Gold / 黃金"</c>.</summary>
    public static string FormatPair((string? English, string? Secondary) pair)
    {
        var hasEn = !string.IsNullOrEmpty(pair.English);
        var hasSec = !string.IsNullOrEmpty(pair.Secondary);
        if (!hasEn && !hasSec) return string.Empty;
        if (!hasSec) return pair.English!;
        if (!hasEn) return pair.Secondary!;
        // Tables that carry only an internal name answer the same in every language.
        if (string.Equals(pair.English, pair.Secondary, StringComparison.Ordinal)) return pair.English!;
        return $"{pair.English} / {pair.Secondary}";
    }

    public void Dispose()
    {
        ReleaseTables();
        // Release the decoded icon / portrait Bitmap caches (native Skia
        // memory). Safe to dispose eagerly here: Dispose runs at app exit
        // when the UI is already torn down, so no Image is still bound to
        // a cached Bitmap.
        Icons.Dispose();
        Portraits.Dispose();
    }
}
