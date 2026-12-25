using CrimsonAtomtic.RustInterop;

namespace CrimsonAtomtic.Ui.Services;

/// <summary>
/// Loading the game data: every table, each DLC's copies, and what failed.
/// </summary>
public sealed partial class LocalizationProvider
{
    /// <summary>
    /// Bootstrap from a Crimson Desert install root. Returns
    /// <c>true</c> when at least the iteminfo bridge + English PALOC
    /// loaded successfully; <c>false</c> means the editor will run
    /// without name resolution.
    /// </summary>
    public bool TryBootstrapFromGameRoot(string? gameRoot)
    {
        if (string.IsNullOrEmpty(gameRoot))
        {
            return false;
        }
        lock (_loadFailures)
        {
            _loadFailures.Clear();
        }
        ReleaseTables();
        _gameRoot = gameRoot;
        _factionMembers = null; // rebuilt from the characterinfo loaded below
        lock (_itemDyeJoinLock)
        {
            _itemDyeJoin?.Dispose();
            _itemDyeJoin = null;
            _itemDyeJoinTried = false;
        }

        // ── Read meta/0.paver FIRST so the caller (App startup) can
        // surface a warning dialog if the install's game-data version
        // doesn't match what the parser targets. We still proceed with
        // bootstrap regardless — the iteminfo / save-body steps are
        // wrapped in CrimsonSaveException catches so a mismatched parse
        // degrades gracefully rather than crashing the whole app.
        GameDataVersion = NativePaverReader.TryReadFromInstall(gameRoot, out var stampUnreadable);
        IsGameVersionUnreadable = stampUnreadable;

        // ── Resolve which archive naming this install ships BEFORE any
        // extraction. 2.01 renamed the gamedata directory and every file
        // extension without touching the contents, so every bridge below
        // keys off this one probe.
        try
        {
            _layout = GameDataLayout.Resolve(
                _paz, Path.Combine(gameRoot, GameDataLayout.GameDataGroup, "0.pamt"));
        }
        catch (CrimsonSaveException ex)
        {
            // An unreadable gamedata manifest: nothing below can load.
            NoteLoadFailure(ex);
            return false;
        }

        // ── iteminfo bridge (group 0008). Required for any item-name
        // resolution to work. Failure here means we still load PALOC
        // (so the Browse Localization dialog works) but ResolveItemName
        // returns null everywhere.
        TryBootstrapItemInfo(gameRoot);

        // ── stringinfo bridge (also group 0008). Resolves
        // StringInfoKey hashes harvested from iteminfo's icon_path /
        // map_icon_path fields. Optional: when missing, the
        // icon-extraction pipeline degrades but the editor keeps
        // working (the existing IconProvider cache path is unaffected).
        TryBootstrapStringInfo(gameRoot);

        // ── DLC iteminfo / stringinfo (2.04+), the fallback behind both
        // bridges above. Each DLC degrades on its own.
        TryBootstrapDlcItemTables(gameRoot);

        // ── Key-resolver bridges (Mission/Quest/Stage/Knowledge live
        // alongside iteminfo in group 0008's
        // gamedata/binary__/client/bin/). Each is independent — failure
        // of one only blanks the corresponding column. Display-name
        // lookups also need the English PALOC to be loaded below, but
        // the bridge-load step can run before that since
        // LookupDisplayName only needs the paloc handle at call time.
        // 2.06 moved every row's name into the table's header, so each of
        // these loads the header with the body.
        var gameDataPamt = Path.Combine(gameRoot, GameDataLayout.GameDataGroup, "0.pamt");
        TryLoadBridge(gameDataPamt, MissionInfoTable,
            NativeMissionInfoCatalog.LoadFromBytes, ref _missionInfo);
        TryLoadBridge(gameDataPamt, QuestInfoTable,
            NativeQuestInfoCatalog.LoadFromBytes, ref _questInfo);
        TryLoadBridge(gameDataPamt, StageInfoTable,
            NativeStageInfoCatalog.LoadFromBytes, ref _stageInfo);
        TryLoadBridge(gameDataPamt, KnowledgeInfoTable,
            NativeKnowledgeInfoCatalog.LoadFromBytes, ref _knowledgeInfo);
        TryLoadBridge(gameDataPamt, QuestGaugeInfoTable,
            NativeQuestGaugeInfoCatalog.LoadFromBytes, ref _questGaugeInfo);
        TryLoadBridge(gameDataPamt, GimmickInfoTable,
            NativeGimmickInfoCatalog.LoadFromBytes, ref _gimmickInfo);
        TryLoadBridge(gameDataPamt, CharacterInfoTable,
            NativeCharacterInfoCatalog.LoadFromBytes, ref _characterInfo);
        TryLoadBridge(gameDataPamt, SubLevelInfoTable,
            NativeSubLevelInfoCatalog.LoadFromBytes, ref _subLevelInfo);
        TryLoadBridge(gameDataPamt, SkillTable, NativeSkillInfoCatalog.LoadFromBytes, ref _skillInfo);
        TryLoadBridge(gameDataPamt, StoreInfoTable, NativeStoreInfoCatalog.LoadFromBytes, ref _storeInfo);
        TryBootstrapDyeGamedata(gameRoot);
        TryBootstrapNicheBridges(gameRoot);
        // Merge first: a DLC table that merged into its base bridge needs no
        // resolver of its own.
        TryMergeDlcTables(gameRoot);
        TryBootstrapDlcKeyTables(gameRoot);

        // ── Discover available PALOC languages by probing the well-known
        // group range. PAMT parses are fast (a few ms each); the probe
        // exits early on NOT_FOUND so the total cost stays under a
        // second on SSD.
        DiscoverLanguages(gameRoot);

        // ── Eagerly load English (the primary). Other languages load
        // lazily on demand via SecondaryLanguage = "...".
        TryLoadCatalog(DefaultLanguage);

        // A secondary language chosen before a re-bootstrap is reloaded from
        // the new install, or dropped when that install does not ship it.
        if (_secondaryLanguage is { } secondary)
        {
            if (_languageSources.ContainsKey(secondary))
            {
                TryLoadCatalog(secondary);
            }
            else
            {
                _secondaryLanguage = null;
            }
        }

        return IsLoaded;
    }

    private void TryBootstrapItemInfo(string gameRoot)
    {
        var pamt = Path.Combine(gameRoot, GameDataLayout.GameDataGroup, "0.pamt");
        if (!File.Exists(pamt))
        {
            return;
        }
        try
        {
            var bytes = _paz.ExtractFile(pamt, _layout.BinDirectory, _layout.Body(ItemInfoTable));
            var header = _paz.ExtractFile(pamt, _layout.BinDirectory, _layout.Header(ItemInfoTable));
            _itemInfo?.Dispose();
            _canonicalGems = null;
            _itemInfo = NativeItemInfoCatalog.LoadFromBytes(bytes, header);
        }
        catch (CrimsonSaveException ex)
        {
            // ItemInfo missing or malformed — degrade gracefully.
            NoteLoadFailure(ex);
        }
        catch (IOException ex)
        {
            NoteLoadFailure(ex);
        }
    }

    private void TryBootstrapStringInfo(string gameRoot)
    {
        var pamt = Path.Combine(gameRoot, GameDataLayout.GameDataGroup, "0.pamt");
        if (!File.Exists(pamt))
        {
            return;
        }
        try
        {
            var bytes = _paz.ExtractFile(pamt, _layout.BinDirectory, _layout.Body(StringInfoTable));
            _stringInfo?.Dispose();
            _stringInfo = NativeStringInfoCatalog.LoadFromBytes(bytes);
        }
        catch (CrimsonSaveException ex)
        {
            // StringInfo missing or malformed — the icon pipeline
            // degrades to "no extraction" but everything else still
            // works.
            NoteLoadFailure(ex);
        }
        catch (IOException ex)
        {
            NoteLoadFailure(ex);
        }
    }

    private void TryBootstrapDlcItemTables(string gameRoot)
    {
        _dlcItemInfo.ForEach(c => c.Dispose());
        _dlcItemInfo.Clear();
        _dlcStringInfo.ForEach(c => c.Dispose());
        _dlcStringInfo.Clear();
        _dlcOnlyItems.Clear();
        _dlcOnlyItemSource.Clear();
        foreach (var dlc in GameDataLayout.DlcNames(gameRoot))
        {
            var pamt = Path.Combine(
                gameRoot, GameDataLayout.DlcDirectory, dlc, GameDataLayout.GameDataGroup, "0.pamt");
            try
            {
                var stem = GameDataLayout.DlcTableStem(ItemInfoTable, dlc);
                var bytes = _paz.ExtractFile(pamt, _layout.BinDirectory, _layout.Body(stem));
                var header = _paz.ExtractFile(pamt, _layout.BinDirectory, _layout.Header(stem));
                var catalog = NativeItemInfoCatalog.LoadFromBytes(bytes, header);
                _dlcItemInfo.Add(catalog);
                for (var i = 0; i < catalog.EntryCount; i++)
                {
                    if (catalog.GetEntry(i) is { } e
                        && _itemInfo?.LookupMaxStackCount(e.ItemKey) is null
                        && _dlcOnlyItemSource.TryAdd(e.ItemKey, dlc))
                    {
                        _dlcOnlyItems.Add(e);
                    }
                }
            }
            catch (CrimsonSaveException ex) { NoteLoadFailure(ex); }
            catch (IOException ex) { NoteLoadFailure(ex); }
            try
            {
                var bytes = _paz.ExtractFile(pamt, _layout.BinDirectory,
                    _layout.Body(GameDataLayout.DlcTableStem(StringInfoTable, dlc)));
                _dlcStringInfo.Add(NativeStringInfoCatalog.LoadFromBytes(bytes));
            }
            catch (CrimsonSaveException ex) { NoteLoadFailure(ex); }
            catch (IOException ex) { NoteLoadFailure(ex); }
        }
    }

    /// <summary>
    /// Merge each DLC's copy of the faction-node, knowledge, faction and
    /// character tables into the base handles, so DLC rows resolve like base
    /// ones: place names of DLC nodes (most name a DLC knowledge row), DLC
    /// factions, and DLC characters in the faction member counts. Merged rows
    /// are appended, so base indices don't move. Without a DLC folder nothing
    /// changes; a missing or broken DLC table is skipped on its own.
    /// </summary>
    private void TryMergeDlcTables(string gameRoot)
    {
        _mergedDlcTables.Clear();
        _dlcFactionSource.Clear();
        _dlcFactionNodeSource.Clear();
        foreach (var dlc in GameDataLayout.DlcNames(gameRoot))
        {
            var pamt = Path.Combine(
                gameRoot, GameDataLayout.DlcDirectory, dlc, GameDataLayout.GameDataGroup, "0.pamt");
            if (!File.Exists(pamt))
            {
                continue;
            }
            Merge(KnowledgeInfoTable, (b, h) => _knowledgeInfo?.MergeDlcFromBytes(b, h));
            var baseNodes = _factionNodeInfo?.EntryCount ?? 0;
            Merge(FactionNodeTable, (b, h) => _factionNodeInfo?.MergeDlcFromBytes(b, h));
            NoteAddedRows(_factionNodeInfo?.EntryCount ?? 0, baseNodes,
                i => _factionNodeInfo?.GetEntryKey(i), _dlcFactionNodeSource);
            var baseFactions = _factionInfo?.EntryCount ?? 0;
            Merge(FactionInfoTable, (b, h) => _factionInfo?.MergeDlcFromBytes(b, h));
            NoteAddedRows(_factionInfo?.EntryCount ?? 0, baseFactions,
                i => _factionInfo?.GetEntryKey(i), _dlcFactionSource);
            Merge(CharacterInfoTable, (b, h) => _characterInfo?.MergeDlcFromBytes(b, h));

            // A merge appends the rows the table lacked, so these are the DLC's own.
            void NoteAddedRows(int count, int before, Func<int, uint?> keyAt, Dictionary<uint, string> source)
            {
                for (var i = before; i < count; i++)
                {
                    if (keyAt(i) is { } key)
                    {
                        source[key] = dlc;
                    }
                }
            }

            void Merge(string table, Func<byte[], byte[], int?> merge)
            {
                try
                {
                    var stem = GameDataLayout.DlcTableStem(table, dlc);
                    if (merge(_paz.ExtractFile(pamt, _layout.BinDirectory, _layout.Body(stem)),
                              _paz.ExtractFile(pamt, _layout.BinDirectory, _layout.Header(stem))) is not null)
                    {
                        _mergedDlcTables.Add((dlc, table));
                    }
                }
                catch (CrimsonSaveException ex) { NoteLoadFailure(ex); }
                catch (IOException ex) { NoteLoadFailure(ex); }
            }
        }
        _factionMembers = null; // member lists now include DLC characters
    }

    /// <summary>
    /// Load each DLC's copy of the key tables. A DLC table holds only that
    /// DLC's rows, so <see cref="ResolveKeyTableOne"/> asks it after the base
    /// bridge misses. Each table degrades on its own, and a table a DLC ships
    /// no body for simply registers nothing.
    /// </summary>
    private void TryBootstrapDlcKeyTables(string gameRoot)
    {
        _dlcBridges.ForEach(b => b.Dispose());
        _dlcBridges.Clear();
        _dlcKeyResolvers.Clear();
        foreach (var dlc in GameDataLayout.DlcNames(gameRoot))
        {
            var pamt = Path.Combine(
                gameRoot, GameDataLayout.DlcDirectory, dlc, GameDataLayout.GameDataGroup, "0.pamt");
            RegisterDlcKeyTable(pamt, dlc, MissionInfoTable, (b, h) => NativeMissionInfoCatalog.LoadFromBytes(b, h),
                (t, k, p) => t.LookupDisplayName(k, p), (t, k) => t.LookupStringKey(k), "MissionKey");
            RegisterDlcKeyTable(pamt, dlc, QuestInfoTable, (b, h) => NativeQuestInfoCatalog.LoadFromBytes(b, h),
                (t, k, p) => t.LookupDisplayName(k, p), (t, k) => t.LookupStringKey(k), "QuestKey");
            RegisterDlcKeyTable(pamt, dlc, StageInfoTable, (b, h) => NativeStageInfoCatalog.LoadFromBytes(b, h),
                (t, k, p) => t.LookupDisplayName(k, p), (t, k) => t.LookupStringKey(k), "StageKey");
            RegisterDlcKeyTable(pamt, dlc, KnowledgeInfoTable, (b, h) => NativeKnowledgeInfoCatalog.LoadFromBytes(b, h),
                (t, k, p) => t.LookupDisplayName(k, p), (t, k) => t.LookupStringKey(k), "KnowledgeKey");
            RegisterDlcKeyTable(pamt, dlc, GimmickInfoTable, (b, h) => NativeGimmickInfoCatalog.LoadFromBytes(b, h),
                (t, k, p) => t.LookupDisplayName(k, p), (t, k) => t.LookupStringKey(k),
                "GimmickInfoKey", "LevelGimmickSceneObjectInfoKey");
            RegisterDlcKeyTable(pamt, dlc, CharacterInfoTable, (b, h) => NativeCharacterInfoCatalog.LoadFromBytes(b, h),
                (t, k, p) => t.LookupDisplayName(k, p), (t, k) => t.LookupStringKey(k), "CharacterKey");
            RegisterDlcKeyTable(pamt, dlc, QuestGaugeInfoTable, (b, h) => NativeQuestGaugeInfoCatalog.LoadFromBytes(b, h),
                null, (t, k) => t.LookupStringKey(k), "QuestGaugeKey");
            RegisterDlcKeyTable(pamt, dlc, SkillTable, (b, h) => NativeSkillInfoCatalog.LoadFromBytes(b, h),
                null, (t, k) => t.LookupStringKey(k), "SkillKey");
            RegisterDlcKeyTable(pamt, dlc, StoreInfoTable, (b, h) => NativeStoreInfoCatalog.LoadFromBytes(b, h),
                null, (t, k) => t.LookupStringKey(k), "StoreKey");
            RegisterDlcKeyTable(pamt, dlc, FactionNodeTable, (b, h) => NativeFactionNodeInfoCatalog.LoadFromBytes(b, h),
                null, (t, k) => t.LookupStringKey(k), "FactionNodeKey");
            RegisterDlcKeyTable(pamt, dlc, FactionInfoTable, (b, h) => NativeFactionInfoCatalog.LoadFromBytes(b, h),
                null, (t, k) => t.LookupStringKey(k), "FactionKey");
            RegisterDlcKeyTable(pamt, dlc, HouseInfoTable, (b, h) => NativeHouseInfoCatalog.LoadFromBytes(b, h),
                null, (t, k) => t.LookupStringKey(k), "HouseKey");
            RegisterDlcKeyTable(pamt, dlc, GamePlayVariableInfoTable, (b, h) => NativeGamePlayVariableInfoCatalog.LoadFromBytes(b, h),
                null, (t, k) => t.LookupStringKey(k), "GamePlayVariableKey");
            RegisterDlcKeyTable(pamt, dlc, GlobalGameEventTable, (b, h) => NativeGlobalGameEventInfoCatalog.LoadFromBytes(b, h),
                null, (t, k) => t.LookupStringKey(k), "GlobalGameEventInfoKey");
            RegisterDlcKeyTable(pamt, dlc, GlobalGameEventGroupTable, (b, h) => NativeGlobalGameEventGroupInfoCatalog.LoadFromBytes(b, h),
                null, (t, k) => t.LookupStringKey(k), "GlobalGameEventGroupKey");
            RegisterDlcKeyTable(pamt, dlc, GameAdviceInfoTable, (b, h) => NativeGameAdviceInfoCatalog.LoadFromBytes(b, h),
                null, (t, k) => t.LookupStringKey(k), "GameAdviceInfoKey");
            RegisterDlcKeyTable(pamt, dlc, GameAdviceGroupInfoTable, (b, h) => NativeGameAdviceGroupInfoCatalog.LoadFromBytes(b, h),
                null, (t, k) => t.LookupStringKey(k), "GameAdviceGroupKey");
            RegisterDlcKeyTable(pamt, dlc, RegionInfoTable, (b, h) => NativeRegionInfoCatalog.LoadFromBytes(b, h),
                null, (t, k) => t.LookupStringKey(k), "RegionKey");
            RegisterDlcKeyTable(pamt, dlc, ItemGroupInfoTable, (b, h) => NativeItemGroupInfoCatalog.LoadFromBytes(b, h),
                null, (t, k) => t.LookupStringKey(k), "ItemGroupKey");
        }
    }

    private void RegisterDlcKeyTable<T>(
        string pamt,
        string dlc,
        string tableStem,
        Func<byte[], byte[], T> load,
        Func<T, uint, NativePalocCatalog, string?>? displayLookup,
        Func<T, uint, string?> internalLookup,
        params string[] typeNames)
        where T : class, IDisposable
    {
        // Its rows are in the base bridge already, which is asked first; a
        // second copy would never be reached.
        if (_mergedDlcTables.Contains((dlc, tableStem)))
        {
            return;
        }
        try
        {
            var stem = GameDataLayout.DlcTableStem(tableStem, dlc);
            var bridge = load(
                _paz.ExtractFile(pamt, _layout.BinDirectory, _layout.Body(stem)),
                _paz.ExtractFile(pamt, _layout.BinDirectory, _layout.Header(stem)));
            _dlcBridges.Add(bridge);
            foreach (var typeName in typeNames)
            {
                if (!_dlcKeyResolvers.TryGetValue(typeName, out var resolvers))
                {
                    _dlcKeyResolvers[typeName] = resolvers = [];
                }
                resolvers.Add((key, paloc) => displayLookup is null
                    ? internalLookup(bridge, key)
                    : DisplayOrFallback(bridge, paloc,
                        (b, part) => displayLookup(b, key, part),
                        b => internalLookup(b, key)));
            }
        }
        catch (CrimsonSaveException ex) { NoteLoadFailure(ex); }
        catch (IOException ex) { NoteLoadFailure(ex); }
    }

    /// <summary>
    /// Load the three dye gamedata tables. Each is a separate
    /// <c>.pabgb</c> + <c>.pabgh</c> pair in the same group 0008
    /// directory as the other table-driven catalogs. Failures
    /// degrade per-table — losing color-group resolution doesn't
    /// blank material resolution and vice-versa.
    /// </summary>
    private void TryBootstrapDyeGamedata(string gameRoot)
    {
        var pamt = Path.Combine(gameRoot, GameDataLayout.GameDataGroup, "0.pamt");
        if (!File.Exists(pamt))
        {
            return;
        }
        TryLoadBridge(pamt, DyeColorGroupTable,
            NativeDyeColorGroupInfoCatalog.LoadFromBytes, ref _dyeColorGroupInfo);
        TryLoadBridge(pamt, DyeTexturePalleteTable,
            NativePartPrefabDyeTexturePalleteCatalog.LoadFromBytes,
            ref _dyeTexturePalleteInfo);
        TryLoadBridge(pamt, DyeSlotInfoTable,
            NativePartPrefabDyeSlotInfoCatalog.LoadFromBytes, ref _dyeSlotInfo);
        TryLoadItemPartPrefabBridge(pamt);
    }

    /// <summary>
    /// Bootstrap the <c>ItemKey → PartPrefabKey[]</c> join (iteminfo +
    /// stringinfo + partprefabdyeslotinfo). The 4 bytes buffers needed
    /// for the join are re-extracted from the same PAMT — they aren't
    /// kept alive after the individual bridge constructors already
    /// consumed them, so this is a one-time-per-bootstrap re-read.
    /// Failure degrades silently: <see cref="ItemPartPrefab"/> stays
    /// <c>null</c> and the Dye editor's slot-count column shows
    /// "unknown".
    /// </summary>
    private void TryLoadItemPartPrefabBridge(string pamt)
    {
        try
        {
            var iteminfo = _paz.ExtractFile(pamt, _layout.BinDirectory, _layout.Body(ItemInfoTable));
            var stringinfo = _paz.ExtractFile(pamt, _layout.BinDirectory, _layout.Body(StringInfoTable));
            var pabgb = _paz.ExtractFile(pamt, _layout.BinDirectory, _layout.Body(DyeSlotInfoTable));
            var pabgh = _paz.ExtractFile(pamt, _layout.BinDirectory, _layout.Header(DyeSlotInfoTable));
            _itemPartPrefab?.Dispose();
            _itemPartPrefab = NativeItemPartPrefabCatalog.LoadFromBytes(
                iteminfo, stringinfo, pabgb, pabgh);
        }
        catch (CrimsonSaveException ex) { NoteLoadFailure(ex); }
        catch (IOException ex) { NoteLoadFailure(ex); }
    }

    /// <summary>
    /// Load every name-only niche bridge in one pass. Each one is the
    /// same two-file shape (<c>.pabgb</c> body + <c>.pabgh</c> index, both
    /// in group <c>0008</c>'s <c>gamedata/binary__/client/bin/</c>) and
    /// each is independent — failure of one only blanks the corresponding
    /// resolved-name column. We open the group-0008 PAMT once and route
    /// every extraction through <see cref="TryLoadBridge{T}"/>.
    /// </summary>
    private void TryBootstrapNicheBridges(string gameRoot)
    {
        var pamt = Path.Combine(gameRoot, GameDataLayout.GameDataGroup, "0.pamt");
        if (!File.Exists(pamt))
        {
            return;
        }
        TryLoadBridge(pamt, FactionNodeTable,
            NativeFactionNodeInfoCatalog.LoadFromBytes, ref _factionNodeInfo);
        TryLoadBridge(pamt, FactionInfoTable,
            NativeFactionInfoCatalog.LoadFromBytes, ref _factionInfo);
        TryLoadBridge(pamt, FactionRelationGroupTable,
            NativeFactionRelationGroupCatalog.LoadFromBytes, ref _factionRelationGroupInfo);
        TryLoadBridge(pamt, HouseInfoTable,
            NativeHouseInfoCatalog.LoadFromBytes, ref _houseInfo);
        TryLoadBridge(pamt, RoyalSupplyTable,
            NativeRoyalSupplyInfoCatalog.LoadFromBytes, ref _royalSupplyInfo);
        TryLoadBridge(pamt, CraftToolInfoTable,
            NativeCraftToolInfoCatalog.LoadFromBytes, ref _craftToolInfo);
        TryLoadBridge(pamt, CraftToolGroupInfoTable,
            NativeCraftToolGroupInfoCatalog.LoadFromBytes, ref _craftToolGroupInfo);
        TryLoadBridge(pamt, TriggerRegionInfoTable,
            NativeTriggerRegionInfoCatalog.LoadFromBytes, ref _triggerRegionInfo);
        TryLoadBridge(pamt, GamePlayVariableInfoTable,
            NativeGamePlayVariableInfoCatalog.LoadFromBytes, ref _gamePlayVariableInfo);
        TryLoadBridge(pamt, GlobalGameEventTable,
            NativeGlobalGameEventInfoCatalog.LoadFromBytes, ref _globalGameEventInfo);
        TryLoadBridge(pamt, GlobalGameEventGroupTable,
            NativeGlobalGameEventGroupInfoCatalog.LoadFromBytes, ref _globalGameEventGroupInfo);
        TryLoadBridge(pamt, GameAdviceInfoTable,
            NativeGameAdviceInfoCatalog.LoadFromBytes, ref _gameAdviceInfo);
        TryLoadBridge(pamt, GameAdviceGroupInfoTable,
            NativeGameAdviceGroupInfoCatalog.LoadFromBytes, ref _gameAdviceGroupInfo);
        TryLoadBridge(pamt, ReserveSlotTable,
            NativeReserveSlotInfoCatalog.LoadFromBytes, ref _reserveSlotInfo);
        TryLoadBridge(pamt, RegionInfoTable,
            NativeRegionInfoCatalog.LoadFromBytes, ref _regionInfo);
        TryLoadBridge(pamt, ItemGroupInfoTable,
            NativeItemGroupInfoCatalog.LoadFromBytes, ref _itemGroupInfo);
    }

    /// <summary>
    /// Load one two-file table (body + header) from the gamedata group. A
    /// failure is noted and leaves <paramref name="slot"/> empty, which
    /// blanks that table's names and nothing else.
    /// </summary>
    private void TryLoadBridge<T>(
        string pamt, string tableStem,
        Func<ReadOnlySpan<byte>, ReadOnlySpan<byte>, T> loader,
        ref T? slot)
        where T : class, IDisposable
    {
        try
        {
            slot = loader(
                _paz.ExtractFile(pamt, _layout.BinDirectory, _layout.Body(tableStem)),
                _paz.ExtractFile(pamt, _layout.BinDirectory, _layout.Header(tableStem)));
        }
        catch (CrimsonSaveException ex) { NoteLoadFailure(ex); }
        catch (IOException ex) { NoteLoadFailure(ex); }
    }

    /// <summary>
    /// Dispose and forget every loaded table, so a bootstrap against another
    /// install starts from nothing: no PALOC, mission map or merged DLC rows
    /// from the previous one survive.
    /// </summary>
    private void ReleaseTables()
    {
        _itemInfo?.Dispose();
        _itemInfo = null;
        _canonicalGems = null;
        _missionNameToKey = null;
        _namesByLang.Clear();
        _languageSources.Clear();
        _stringInfo?.Dispose();
        _stringInfo = null;
        _dlcItemInfo.ForEach(c => c.Dispose());
        _dlcItemInfo.Clear();
        _dlcStringInfo.ForEach(c => c.Dispose());
        _dlcStringInfo.Clear();
        _dlcOnlyItems.Clear();
        _dlcOnlyItemSource.Clear();
        _dlcBridges.ForEach(b => b.Dispose());
        _dlcBridges.Clear();
        _dlcKeyResolvers.Clear();
        _missionInfo?.Dispose();
        _missionInfo = null;
        _questInfo?.Dispose();
        _questInfo = null;
        _stageInfo?.Dispose();
        _stageInfo = null;
        _knowledgeInfo?.Dispose();
        _knowledgeInfo = null;
        _questGaugeInfo?.Dispose();
        _questGaugeInfo = null;
        _skillInfo?.Dispose();
        _skillInfo = null;
        _gimmickInfo?.Dispose();
        _gimmickInfo = null;
        _characterInfo?.Dispose();
        _characterInfo = null;
        _subLevelInfo?.Dispose();
        _subLevelInfo = null;
        _dyeColorGroupInfo?.Dispose();
        _dyeColorGroupInfo = null;
        _dyeTexturePalleteInfo?.Dispose();
        _dyeTexturePalleteInfo = null;
        _dyeSlotInfo?.Dispose();
        _dyeSlotInfo = null;
        _itemPartPrefab?.Dispose();
        _itemPartPrefab = null;
        lock (_itemDyeJoinLock)
        {
            _itemDyeJoin?.Dispose();
            _itemDyeJoin = null;
        }
        _storeInfo?.Dispose();
        _storeInfo = null;
        // Niche bridges.
        _factionNodeInfo?.Dispose(); _factionNodeInfo = null;
        _factionInfo?.Dispose(); _factionInfo = null;
        _dlcFactionNodeSource.Clear();
        _dlcFactionSource.Clear();
        _factionMembers = null;
        _factionRelationGroupInfo?.Dispose(); _factionRelationGroupInfo = null;
        _houseInfo?.Dispose(); _houseInfo = null;
        _royalSupplyInfo?.Dispose(); _royalSupplyInfo = null;
        _craftToolInfo?.Dispose(); _craftToolInfo = null;
        _craftToolGroupInfo?.Dispose(); _craftToolGroupInfo = null;
        _triggerRegionInfo?.Dispose(); _triggerRegionInfo = null;
        _gamePlayVariableInfo?.Dispose(); _gamePlayVariableInfo = null;
        _globalGameEventInfo?.Dispose(); _globalGameEventInfo = null;
        _globalGameEventGroupInfo?.Dispose(); _globalGameEventGroupInfo = null;
        _gameAdviceInfo?.Dispose(); _gameAdviceInfo = null;
        _gameAdviceGroupInfo?.Dispose(); _gameAdviceGroupInfo = null;
        _reserveSlotInfo?.Dispose(); _reserveSlotInfo = null;
        _regionInfo?.Dispose(); _regionInfo = null;
        _itemGroupInfo?.Dispose(); _itemGroupInfo = null;
        _palocParts.Clear();
        foreach (var cat in _catalogs.Values)
        {
            cat.Dispose();
        }
        _catalogs.Clear();
    }
}
