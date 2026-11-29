using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;

namespace CrimsonAtomtic.Ui.ViewModels;

/// <summary>
/// View-model for the Tools → Edit Item Sockets dialog. Surfaces
/// every socket-capable item across all five container kinds (active
/// equip / reserve / inventory / mercenary equip / mercenary
/// inventory) via <see cref="ISaveLoader.ListAllItems"/>, one row
/// per socket slot (both <b>empty</b> and <b>filled</b>).
/// </summary>
/// <remarks>
/// <para>
/// v2 scope (2026-05-16): Fill / Change / Clear per-slot. Per-row
/// Change-and-Fill open a gem-filtered <see cref="ItemPickerViewModel"/>;
/// the picked <see cref="ItemPickerRow.ItemKey"/> goes into the slot
/// via the appropriate FFI:
/// <list type="bullet">
///   <item><b>Fill</b> (empty → gem): both <c>_currentEndurance</c> +
///     <c>_itemKey</c> promoted absent → present via
///     <see cref="ISaveLoader.SetScalarFieldsPresentBatch"/>. Endurance
///     is the gem's own <c>iteminfo.max_endurance</c> — see
///     <see cref="ResolveGemEndurance"/>.</item>
///   <item><b>Change</b> (filled → different gem): in-place
///     <see cref="ISaveLoader.SetScalarField"/> on <c>_itemKey</c> +
///     <c>_currentEndurance</c> reset to the new gem's max (durability
///     fix for greater gems — v1 left the old slot's worn value in
///     place).</item>
///   <item><b>Clear</b> (filled → empty): both fields demoted to
///     absent via <see cref="ISaveLoader.SetScalarFieldsPresentBatch"/>.</item>
/// </list>
/// Every Fill first makes sure the slot is actually <i>open</i> — see
/// <see cref="TryEnsureSocketOpened"/>, which raises
/// <c>_validSocketCount</c> or promotes it from absent, and aborts the
/// gem write if it can't. Within that window the dialog lets you fill
/// <i>any</i> slot up to the underlying <c>_socketSaveDataList</c>'s
/// actual capacity (the engine pre-allocates 5 slots for socket-capable
/// items) regardless of the gamedata-defined limit, so CE-bypassed
/// slots are accepted.
/// </para>
/// <para>
/// Out of scope: socket-count unlock for items that ship with
/// <c>_maxSocketCount = 0</c> (zero-record list). CRIMSON-DESERT-SAVE-EDITOR
/// hard-warned "0→positive on a zero-record list may crash" because
/// it requires length-changing the list itself — different mutation
/// surface than the in-place fill v2 uses.
/// </para>
/// </remarks>
public sealed partial class SocketEditorViewModel : ObservableObject
{
    private const string SocketListFieldName = SaveSchemaNames.SocketSaveDataList;
    private const string ItemKeyFieldName = SaveSchemaNames.ItemKey;

    /// <summary>
    /// Field name carrying the durability for greater (durability-
    /// bearing) gems. u16; reset to the gem's own
    /// <c>iteminfo.max_endurance</c> on every Fill / Change so a fresh
    /// gem doesn't inherit the previous slot's worn value.
    /// </summary>
    private const string EnduranceFieldName = SaveSchemaNames.CurrentEndurance;

    /// <summary>
    /// u8 field on the parent <c>ItemSaveData</c> capturing how many of
    /// the slot list's entries are currently "open" (usable in-game).
    /// <b>Absent</b> — not 0 — is how the game encodes "none opened
    /// yet", so opening the first socket is a presence promotion.
    /// Filling a slot whose index is &gt;= this value raises it; see
    /// <see cref="TryEnsureSocketOpened"/>.
    /// </summary>
    private const string ValidSocketCountFieldName = SaveSchemaNames.ValidSocketCount;

    /// <summary>
    /// Fallback "fresh gem" endurance, used only when the gem key is
    /// absent from <c>iteminfo</c> (CE-invented keys) or the iteminfo
    /// bridge isn't loaded. Normally the value comes from
    /// <see cref="ResolveGemEndurance"/>.
    /// </summary>
    /// <remarks>
    /// 65535 is <b>not</b> a generic "fresh gem" sentinel — it is
    /// simply what <c>max_endurance</c> happens to be for the
    /// durability-less gems. Every socket the game itself writes
    /// carries <c>_currentEndurance == iteminfo.max_endurance</c> of
    /// the gem: 65535 for durability-less gems, but <b>100</b> for the
    /// "AbyssGear_*_Special" family (item keys 1002862 / 1002969..
    /// 1002982). Verified across all 734 filled sockets (54 distinct
    /// gems) in four live saves — the mapping is 1:1 with zero
    /// exceptions, and no gem ever mixes 65535 with a real durability
    /// value. Writing a
    /// blanket 65535 puts a durability gem above its own cap, which the
    /// engine rejects: the whole item's socket block reads back as
    /// not-yet-opened in-game.
    /// </remarks>
    public const ushort DefaultGemEndurance = 0xFFFF;

    /// <summary>
    /// String-key prefixes that identify gem items in 1.06 iteminfo.
    /// "AbyssGear" is the engine-internal name for what's localized as
    /// "gem" in-game; gems split into stat-modifier gems
    /// (<c>Item_Stat_AbyssGear_*</c>) and skill-bestowing gems
    /// (<c>Item_Skill_AbyssGear_*</c>). 100% of CRIMSON-DESERT-SAVE-EDITOR's
    /// curated 189-entry gem list falls under one of these
    /// two prefixes in the 1.06 baseline dump.
    /// </summary>
    public static readonly IReadOnlyList<string> GemStringKeyPrefixes =
    [
        "Item_Stat_AbyssGear_",
        "Item_Skill_AbyssGear_",
    ];

    /// <summary>
    /// Non-zero while a <see cref="ISaveLoader.RunDeferred"/> batch is
    /// open. Inside one, a presence promotion leaves the promoted
    /// field's decoded byte range stale until the commit re-decodes, so
    /// <see cref="TryEnsureSocketOpened"/> has to avoid the in-place
    /// scalar setter for a field it promoted in the same batch.
    /// </summary>
    private int _deferredDepth;

    /// <summary>
    /// The loader's mutation version as of the snapshot every
    /// <see cref="SocketRow"/> was built from, kept in step with this
    /// dialog's own writes. See <see cref="IsSnapshotStale"/>.
    /// </summary>
    private ulong _snapshotVersion;

    private readonly ISaveLoader _loader;
    private readonly LocalizationProvider _localization;
    private readonly ChangeJournal _journal;
    private readonly string _savePath;

    /// <summary>
    /// Localization handle exposed for child dialogs (e.g. the gem
    /// picker that the Sockets editor opens via
    /// <see cref="ChangeGemRequested"/>). Held by reference — the
    /// editor doesn't take ownership.
    /// </summary>
    public LocalizationProvider Localization => _localization;

    [ObservableProperty]
    private string? _statusMessage;

    /// <summary>
    /// Currently-visible socket rows. Filtered subset of
    /// <see cref="_allSockets"/> when <see cref="SearchText"/> is
    /// non-empty; otherwise the whole set. DataGrid binds to this.
    /// </summary>
    public ObservableCollection<SocketRow> Sockets { get; } = new();

    /// <summary>
    /// Full unfiltered snapshot — built once during
    /// <see cref="TryCreate"/>. <see cref="ApplyFilter"/> walks this
    /// list and republishes the matches into <see cref="Sockets"/>.
    /// Kept as <see cref="List{T}"/> (not observable) so filter passes
    /// don't fire CollectionChanged on the snapshot side.
    /// </summary>
    private readonly List<SocketRow> _allSockets = new();

    /// <summary>
    /// Live filter input — bound to a TextBox above the DataGrid. A
    /// substring match (case-insensitive) against
    /// <see cref="SocketRow.BagLabel"/>,
    /// <see cref="SocketRow.ItemNameEnglish"/>,
    /// <see cref="SocketRow.ItemNameSecondary"/>,
    /// <see cref="SocketRow.ItemKeyText"/>,
    /// <see cref="SocketRow.DisplayGemName"/> and
    /// <see cref="SocketRow.DisplayGemKeyText"/> filters the visible
    /// rows down. Empty / whitespace = show everything.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilterCountText))]
    private string? _searchText;

    partial void OnSearchTextChanged(string? value) => ApplyFilter();

    /// <summary>
    /// When true (the default), only items that can actually be worn
    /// are listed — see <see cref="SocketRow.IsEquippable"/>.
    /// </summary>
    /// <remarks>
    /// The save hands a full 5-entry <c>_socketSaveDataList</c> to a
    /// great many items that are not equipment at all, so the raw list
    /// is dominated by gold bars, cups, arrows, water, carrots, cooking
    /// oil, horse feed and other props — on the maintainer's slot101,
    /// 789 of 1,543 socket-bearing rows. None of them can carry a gem
    /// in any meaningful sense, and they bury the gear you came for.
    /// <para>
    /// Kept as a toggle rather than a hard rule, because "gamedata says
    /// no but the engine accepts it" is a real and supported case here
    /// — rings can't legitimately be socketed and force-modding them
    /// works fine. The filter is about signal-to-noise, not permission,
    /// so nothing it hides becomes unreachable.
    /// </para>
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilterCountText))]
    private bool _equippableOnly = true;

    partial void OnEquippableOnlyChanged(bool value) => ApplyFilter();

    /// <summary>Status-bar text reflecting filter state.</summary>
    public string FilterCountText
    {
        get
        {
            var total = _allSockets.Count;
            if (total == 0)
            {
                return string.Empty;
            }
            // Any active filter — text or equippable-only — makes the
            // "N of M" form the honest one; saying "3,510 slot(s)" while
            // showing 754 is what made the old readout misleading.
            if (Sockets.Count == total)
            {
                return $"{total} slot(s).";
            }
            return $"{Sockets.Count} of {total} slot(s) shown.";
        }
    }

    /// <summary>
    /// Recompute <see cref="Sockets"/> from <see cref="_allSockets"/>
    /// using <see cref="SearchText"/>. Two-pass:
    /// <list type="number">
    ///   <item>Pass 1 finds every <i>item</i> (identified by
    ///     <see cref="SocketRow.ItemIdentity"/>) whose identity
    ///     fields match (bag / item name / item key). Every slot
    ///     of those items is included — so empty Fill-able slots
    ///     surface alongside the filled ones when the user is
    ///     searching for an item by name.</item>
    ///   <item>Pass 2 also includes any individual slot whose gem
    ///     name / gem key matches, even if its parent item didn't
    ///     match — so searching for a specific gem still works
    ///     across items.</item>
    /// </list>
    /// Called whenever <see cref="SearchText"/> changes. Synchronous
    /// — the snapshot is in-memory and even very generous saves cap
    /// at a few thousand rows.
    /// </summary>
    private void ApplyFilter()
    {
        Sockets.Clear();
        var needle = SearchText;
        var hasNeedle = !string.IsNullOrWhiteSpace(needle);

        // Pass 1: collect item identities whose parent matches the
        // needle, so every slot of a matching item surfaces (including
        // the empty, fillable ones).
        HashSet<(int, int, int, int, int)>? matchedItems = null;
        if (hasNeedle)
        {
            matchedItems = new HashSet<(int, int, int, int, int)>();
            foreach (var row in _allSockets)
            {
                if (row.MatchesItemFilter(needle!))
                {
                    matchedItems.Add(row.ItemIdentity);
                }
            }
        }

        // Pass 2: emit the survivors, collecting the visible items as we
        // go so the Apply-Set dropdown narrows in lockstep with the grid.
        var visibleItems = new HashSet<(int, int, int, int, int)>();
        foreach (var row in _allSockets)
        {
            if (EquippableOnly && !row.IsEquippable)
            {
                continue;
            }
            if (hasNeedle
                && !matchedItems!.Contains(row.ItemIdentity)
                && !row.MatchesSocketFilter(needle!))
            {
                continue;
            }
            Sockets.Add(row);
            visibleItems.Add(row.ItemIdentity);
        }
        PublishApplySetTargets(visibleItems);
        OnPropertyChanged(nameof(FilterCountText));
    }

    /// <summary>
    /// Republish <see cref="ApplySetTargets"/> from
    /// <see cref="_allApplySetTargets"/>, keeping only the items in
    /// <paramref name="visibleItems"/> (pass <c>null</c> for "no filter
    /// — show everything").
    /// </summary>
    /// <remarks>
    /// The dropdown has to track the grid's filter: with 702 items in a
    /// generous save, picking the one you just filtered down to means
    /// scrolling past every other item, which defeats the filter. If the
    /// current <see cref="SelectedTarget"/> falls outside the new list it
    /// is cleared, so Apply can never run against an item the user can't
    /// see.
    /// </remarks>
    private void PublishApplySetTargets(HashSet<(int, int, int, int, int)>? visibleItems)
    {
        ApplySetTargets.Clear();
        foreach (var t in _allApplySetTargets)
        {
            if (visibleItems is null || visibleItems.Contains(t.ItemIdentity))
            {
                ApplySetTargets.Add(t);
            }
        }
        if (SelectedTarget is { } sel
            && !ApplySetTargets.Contains(sel))
        {
            SelectedTarget = null;
        }
    }

    /// <summary>
    /// Distinct items present in the editor — drives the Apply-Set
    /// "target item" dropdown. Each entry collapses every SocketRow
    /// that belongs to the same physical item into a single picker
    /// option so the user picks an item, not a slot.
    /// </summary>
    public ObservableCollection<GemSetTargetItem> ApplySetTargets { get; } = new();

    /// <summary>
    /// Unfiltered snapshot behind <see cref="ApplySetTargets"/>, built
    /// once in <see cref="BuildApplySetState"/>.
    /// <see cref="PublishApplySetTargets"/> republishes the visible
    /// subset from it on every filter change.
    /// </summary>
    private readonly List<GemSetTargetItem> _allApplySetTargets = new();

    /// <summary>Full gem-set catalog (built-in + user-custom).</summary>
    public ObservableCollection<GemSetOption> AvailableGemSets { get; } = new();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyGemSetCommand))]
    private GemSetTargetItem? _selectedTarget;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyGemSetCommand))]
    private GemSetOption? _selectedSet;

    /// <summary>
    /// Becomes true after the first successful Apply. The hosting
    /// MainWindowViewModel reads this on dialog close to flip its own
    /// dirty flag so the user gets a "*" in the title until Save.
    /// </summary>
    public bool IsDirty { get; private set; }

    /// <summary>
    /// Raised when a row's Change Gem button is clicked. The hosting
    /// MainWindow code-behind handles the gem-picker presentation and
    /// drives the result back into <see cref="ApplyGemPick"/> when the
    /// user makes a selection.
    /// </summary>
    public event Action<SocketRow>? ChangeGemRequested;

    private SocketEditorViewModel(
        ISaveLoader loader,
        LocalizationProvider localization,
        ChangeJournal journal,
        string savePath)
    {
        _loader = loader;
        _localization = localization;
        _journal = journal;
        _savePath = savePath;
    }

    /// <summary>
    /// Build the view-model against a loaded save. Returns null when the
    /// save has no socket rows at all, filled or empty — the caller
    /// surfaces an alert rather than opening an empty window.
    /// </summary>
    public static SocketEditorViewModel? TryCreate(
        ISaveLoader loader,
        LocalizationProvider localization,
        ChangeJournal journal,
        string savePath,
        IReadOnlyList<CustomGemSet>? customSets = null)
    {
        ArgumentNullException.ThrowIfNull(loader);
        ArgumentNullException.ThrowIfNull(localization);
        ArgumentNullException.ThrowIfNull(journal);
        ArgumentException.ThrowIfNullOrEmpty(savePath);

        var vm = new SocketEditorViewModel(loader, localization, journal, savePath);
        vm.CollectViaAllItems();
        if (vm.Sockets.Count == 0)
        {
            return null;
        }
        vm.BuildApplySetState(customSets);
        // CollectViaAllItems fills Sockets unfiltered; apply the default
        // equippable-only view before anything reads the counts.
        vm.ApplyFilter();
        var filledCount = 0;
        foreach (var r in vm.Sockets) if (r.IsFilled) filledCount++;
        vm.StatusMessage = UiText.Format("SocketHeaderStatus",
            "{0} slot(s) across {1} item(s) ({2} filled).",
            vm.Sockets.Count, CountDistinctItems(vm.Sockets), filledCount)
            + (vm._unreadableBlocks > 0 ? UiText.Format("ScanSkippedBlocks", " ({0} block(s) could not be read and were left out.)", vm._unreadableBlocks) : string.Empty);
        // Publish the initial filter-count text now that _allSockets
        // is populated. ApplyFilter normally raises this when
        // SearchText changes, but we never went through that path
        // during construction.
        vm.OnPropertyChanged(nameof(FilterCountText));
        return vm;
    }

    /// <summary>
    /// Build the Apply-Set dropdown state from the collected sockets +
    /// the user's custom-set persistence. Distinct items become
    /// target dropdown rows; built-in + custom sets become set
    /// dropdown rows (custom sets with empty <c>GemKeys</c> are
    /// skipped as "undefined").
    /// </summary>
    private void BuildApplySetState(IReadOnlyList<CustomGemSet>? customSets)
    {
        // Distinct items: collapse SocketRows sharing the same
        // SocketRow.ItemIdentity into one entry. Preserve insertion
        // order so the dropdown matches the user's mental scroll order
        // in the main DataGrid.
        var seen = new HashSet<(int, int, int, int, int)>();
        foreach (var r in Sockets)
        {
            if (seen.Add(r.ItemIdentity))
            {
                _allApplySetTargets.Add(new GemSetTargetItem(
                    r.BlockIndex, r.InventoryListFieldIdx, r.BagIndex,
                    r.ItemListFieldIdx, r.ItemIndex,
                    DisplayName: $"{r.BagLabel} · {r.ItemName} ({r.MaxSocketCount} slot{(r.MaxSocketCount == 1 ? "" : "s")})",
                    MaxSocketCount: r.MaxSocketCount));
            }
        }
        PublishApplySetTargets(null);
        // Built-in sets.
        foreach (var bi in BuiltInGemSets.All)
        {
            AvailableGemSets.Add(GemSetOption.From(bi, _localization));
        }
        // Custom sets — skip undefined slots.
        AddCustomGemSets(customSets);
    }

    /// <summary>Append the defined custom sets, an unlabelled one named by its size.</summary>
    private void AddCustomGemSets(IReadOnlyList<CustomGemSet>? customSets)
    {
        foreach (var cs in customSets ?? [])
        {
            if (cs.GemKeys is null || cs.GemKeys.Length == 0) continue;
            var label = string.IsNullOrWhiteSpace(cs.Label)
                ? $"Custom Set ({cs.GemKeys.Length} gem{(cs.GemKeys.Length == 1 ? "" : "s")})"
                : cs.Label;
            AvailableGemSets.Add(GemSetOption.From(new GemSet(label, cs.GemKeys), _localization));
        }
    }

    /// <summary>
    /// Re-build the custom-set portion of <see cref="AvailableGemSets"/>
    /// after the user edits / saves them via the custom-set editor
    /// dialog. Keeps the 3 built-in entries in place + replaces every
    /// subsequent entry with the freshly-persisted custom set list.
    /// </summary>
    public void RefreshCustomGemSets(IReadOnlyList<CustomGemSet> customSets)
    {
        // Drop everything past the built-in section.
        while (AvailableGemSets.Count > BuiltInGemSets.All.Count)
        {
            AvailableGemSets.RemoveAt(AvailableGemSets.Count - 1);
        }
        AddCustomGemSets(customSets);
        StatusMessage = UiText.Format("SocketGemSetsRefreshed",
            "Custom gem sets refreshed — {0} set(s) available in the Apply-Set dropdown.", AvailableGemSets.Count);
    }

    /// <summary>
    /// Apply the selected set to the selected target item.
    /// Per-slot routing: empty → Fill, filled-different → Change,
    /// filled-same → no-op. Slots past <c>set.GemKeys.Count</c> are
    /// left alone (per user contract: "1-entry set overwrites slot
    /// 0 only").
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanApplyGemSet))]
    private void ApplyGemSet()
    {
        if (SelectedTarget is not { } target || SelectedSet is not { } set)
        {
            return;
        }
        // Find every SocketRow for this target — iterate in
        // SocketIndex order so the per-slot apply maps cleanly.
        // Walk _allSockets, not the filtered Sockets view. A gem-set
        // apply addresses the whole item, and a filter that hides some
        // of its slots (e.g. searching a gem name, which matches only
        // the filled ones) must not silently reduce the set to the
        // visible slots.
        var rows = new SortedDictionary<int, SocketRow>();
        foreach (var r in _allSockets)
        {
            if (r.ItemIdentity == target.ItemIdentity)
            {
                rows[r.SocketIndex] = r;
            }
        }
        // Gate the whole batch once, up front: inside RunDeferred the
        // version doesn't move, so the per-slot check can't see a
        // concurrent edit that landed before we began.
        if (rows.Count > 0 && RejectIfSnapshotStale(rows.Values.First()))
        {
            return;
        }
        var applyCount = Math.Min(set.GemKeys.Count, target.MaxSocketCount);
        var changed = 0;
        // All or nothing, in one deferred-redecode batch: a slot that fails
        // throws, which rolls the whole batch back (crimson-rs keeps the ops
        // before a failure applied, so returning would commit half a set).
        // The rows are restored to match, and the journal lines wait for
        // the commit.
        var item = _allSockets.Where(r => r.ItemIdentity == target.ItemIdentity).ToList();
        var saved = item.Select(r => r.Capture()).ToList();
        _pendingJournal.Clear();
        SocketRow? failedRow = null;
        try
        {
            _loader.RunDeferred(() =>
            {
                _deferredDepth++;
                try
                {
                    for (var i = 0; i < applyCount; i++)
                    {
                        if (!rows.TryGetValue(i, out var row) || set.GemKeys[i] == 0) continue;
                        if (_localization.IsGem(set.GemKeys[i]) == false)
                        {
                            row.LastError = UiText.Format("SocketNotAGem", "{0} is not a gem.", set.GemKeys[i]);
                            failedRow = row;
                            throw new OperationCanceledException(row.LastError);
                        }
                        switch (ApplyGemPick(row, set.GemKeys[i]))
                        {
                            case GemPickResult.Changed:
                                changed++;
                                break;
                            case GemPickResult.Failed:
                                failedRow = row;
                                throw new OperationCanceledException(row.LastError);
                        }
                    }
                }
                finally
                {
                    _deferredDepth--;
                }
            });
        }
        catch (Exception ex) when (ex is OperationCanceledException or CrimsonSaveException)
        {
            var rowError = failedRow?.LastError;
            for (var i = 0; i < item.Count; i++)
            {
                item[i].Restore(saved[i]);
            }
            if (failedRow is not null)
            {
                failedRow.LastError = rowError;
            }
            _pendingJournal.Clear();
            ResyncSnapshotVersion();
            StatusMessage = UiText.Format("SocketApplySetRolledBack",
                "Apply Set: {0} — nothing written: {1} (code {2}).",
                set.Label,
                failedRow is null ? ex.Message : $"socket {failedRow.SocketIndex}: {rowError}",
                ex is CrimsonSaveException cse ? cse.ErrorCode : 0);
            return;
        }
        ResyncSnapshotVersion();
        if (changed == 0)
        {
            StatusMessage = UiText.Format("SocketApplySetNoChange",
                "Apply Set: {0} — no changes (every targeted slot already matches).", set.Label);
            return;
        }
        IsDirty = true;
        _pendingJournal.Clear();
        _journal.Log(UiText.Get("JournalCatSockets", "Sockets"),
            UiText.Format("JournalSocketApplySet", "Applied set \"{0}\" to {1} — {2} slot(s) changed",
                set.Label, target.DisplayName, changed));
        StatusMessage = UiText.Format("SocketApplySetDone",
            "Applied set \"{0}\" to {1}: {2} slot(s) changed.", set.Label, target.DisplayName, changed);
    }

    private bool CanApplyGemSet =>
        SelectedTarget is not null && SelectedSet is not null;

    private static int CountDistinctItems(IEnumerable<SocketRow> rows)
    {
        var seen = new HashSet<(int, int, int, int, int)>();
        foreach (var r in rows)
        {
            seen.Add(r.ItemIdentity);
        }
        return seen.Count;
    }

    /// <summary>
    /// Collect socket rows via the single-FFI
    /// <see cref="ISaveLoader.ListAllItems"/> enumerator — covers all
    /// five container kinds (active equip / reserve / inventory /
    /// mercenary equip / mercenary inventory) in one walk. Filters by
    /// <see cref="ItemRecordFlags.HasSocketData"/> (skip items with no
    /// socket list) and
    /// <see cref="LocalizationProvider.IsPlayerEditableItem"/> (drop
    /// NPC followers' gear; widen for player-controlled mounts whose
    /// <c>_ownedCharacterKey</c> is absent).
    /// </summary>
    // Blocks the last walk could not read; their items are not listed.
    private int _unreadableBlocks;

    private void CollectViaAllItems()
    {
        var detailsCache = new Dictionary<uint, BlockDetails>();
        // Stamp the snapshot BEFORE the walk, not inside it: an empty
        // item list would otherwise leave _snapshotVersion at 0 and make
        // IsSnapshotStale permanently true.
        var records = _loader.ListAllItems(out var version);
        _snapshotVersion = version;
        var unreadable = new HashSet<uint>();
        foreach (var rec in records)
        {
            if (!rec.HasSocketData) continue;
            if (!_localization.IsPlayerEditableItem(rec)) continue;
            if (unreadable.Contains(rec.BlockIndex)) continue;
            if (!detailsCache.TryGetValue(rec.BlockIndex, out var top))
            {
                try
                {
                    top = _loader.LoadBlockDetails(_savePath, (int)rec.BlockIndex);
                }
                catch (CrimsonSaveException)
                {
                    unreadable.Add(rec.BlockIndex);
                    continue;
                }
                detailsCache[rec.BlockIndex] = top;
            }
            var item = SaveFieldValues.DescendToItem(top, rec);
            if (item is null) continue;
            CollectFromItem(
                blockIndex: (int)rec.BlockIndex,
                firstStepFieldIdx: (int)rec.PathStep0Field,
                firstStepElementIdx: (int)rec.PathStep0Element,
                secondStepFieldIdx: (int)rec.PathStep1Field,
                secondStepElementIdx: (int)rec.PathStep1Element,
                item: item,
                bagLabel: _localization.FormatItemSourceLabel(rec));
        }
        _unreadableBlocks = unreadable.Count;
    }

    private void CollectFromItem(
        int blockIndex,
        int firstStepFieldIdx,
        int firstStepElementIdx,
        int secondStepFieldIdx,
        int secondStepElementIdx,
        BlockDetails item,
        string bagLabel)
    {
        uint itemKey = 0;
        DecodedFieldRow? socketListField = null;
        int validSocketCountFieldIdx = -1;
        byte currentValidSocketCount = 0;
        var validSocketCountPresent = false;
        foreach (var f in item.Fields)
        {
            if (string.Equals(f.Name, ItemKeyFieldName, StringComparison.Ordinal)
                && f.Present
                && SaveFieldValues.TryParseUInt(f.Value, out var ik)
                && ik <= uint.MaxValue)
            {
                itemKey = (uint)ik;
            }
            else if (string.Equals(f.Name, SocketListFieldName, StringComparison.Ordinal))
            {
                socketListField = f;
            }
            else if (string.Equals(f.Name, ValidSocketCountFieldName, StringComparison.Ordinal))
            {
                validSocketCountFieldIdx = f.FieldIndex;
                // The game encodes "no socket has ever been opened" as
                // the field being ABSENT, never as an explicit 0 — the
                // value 0 does not occur once across the 5,556
                // socket-capable items in the reference saves (5,278 of
                // them have it absent). Presence therefore decides
                // whether opening a socket is an in-place scalar write
                // or an absent → present promotion.
                validSocketCountPresent = f.Present;
                if (f.Present
                    && SaveFieldValues.TryParseUInt(f.Value, out var vsc)
                    && vsc <= byte.MaxValue)
                {
                    currentValidSocketCount = (byte)vsc;
                }
            }
        }
        if (socketListField?.Elements is not { Count: > 0 } sockets)
        {
            return;
        }
        // One iteminfo lookup per item, not per slot. Unknown key or an
        // unloaded bridge => treat as equippable so nothing disappears.
        var isEquippable = _localization.LookupItemInfoSummary(itemKey) is not { } gd
                           || gd.EquipTypeInfo != 0;
        var itemNames = _localization.ItemNames(itemKey);
        var (itemNameEn, itemNameSecondary) = itemNames;
        var itemName = LocalizationProvider.FormatPair(itemNames);
        // Capture the per-element field indices once from the first
        // socket — the per-class schema is fixed across siblings.
        var (gemKeyFieldIdx, enduranceFieldIdx) = ResolveSocketFieldIndices(sockets[0]);
        if (gemKeyFieldIdx < 0 || enduranceFieldIdx < 0)
        {
            // Schema drift — the socket element's expected fields are
            // missing; skip the whole item rather than building
            // misaddressed rows.
            return;
        }
        // Add ALL slots (empty + filled). Per user request, no cap by
        // gamedata or by the save's _validSocketCount — every entry in
        // _socketSaveDataList[] is editable.
        for (var s = 0; s < sockets.Count; s++)
        {
            var (isFilled, gemKey) = ReadSocketState(sockets[s], gemKeyFieldIdx);
            var gemName = isFilled
                ? LocalizationProvider.FormatPair(_localization.ItemNames(gemKey))
                : string.Empty;
            var row = new SocketRow(
                vm: this,
                blockIndex: blockIndex,
                inventoryListFieldIdx: firstStepFieldIdx,
                bagIndex: firstStepElementIdx,
                itemListFieldIdx: secondStepFieldIdx,
                itemIndex: secondStepElementIdx,
                socketListFieldIdx: socketListField.FieldIndex,
                socketIndex: s,
                gemKeyFieldIdx: gemKeyFieldIdx,
                enduranceFieldIdx: enduranceFieldIdx,
                validSocketCountFieldIdx: validSocketCountFieldIdx,
                maxSocketCount: sockets.Count,
                currentValidSocketCount: currentValidSocketCount,
                validSocketCountPresent: validSocketCountPresent,
                isEquippable: isEquippable,
                bagLabel: bagLabel,
                itemKey: itemKey,
                itemName: itemName,
                itemNameEnglish: itemNameEn,
                itemNameSecondary: itemNameSecondary,
                isFilled: isFilled,
                currentGemKey: isFilled ? gemKey : 0u,
                currentGemName: gemName);
            _allSockets.Add(row);
            Sockets.Add(row);
        }
    }

    /// <summary>
    /// Per-socket field-index lookup. Returns <c>(-1, -1)</c> when the
    /// socket element doesn't carry the expected schema — caller
    /// skips the whole item in that case.
    /// </summary>
    private static (int GemKeyFieldIdx, int EnduranceFieldIdx)
        ResolveSocketFieldIndices(BlockDetails socket)
    {
        int gemKeyIdx = -1;
        int enduranceIdx = -1;
        foreach (var sf in socket.Fields)
        {
            if (string.Equals(sf.Name, ItemKeyFieldName, StringComparison.Ordinal))
            {
                gemKeyIdx = sf.FieldIndex;
            }
            else if (string.Equals(sf.Name, EnduranceFieldName, StringComparison.Ordinal))
            {
                enduranceIdx = sf.FieldIndex;
            }
        }
        return (gemKeyIdx, enduranceIdx);
    }

    /// <summary>
    /// Read whether a socket slot is filled and (if so) its gem key.
    /// Empty slots have <c>_itemKey</c> absent OR equal to 0.
    /// </summary>
    private static (bool IsFilled, uint GemKey)
        ReadSocketState(BlockDetails socket, int gemKeyFieldIdx)
    {
        if (gemKeyFieldIdx < 0 || gemKeyFieldIdx >= socket.Fields.Count)
        {
            return (false, 0);
        }
        var gemField = socket.Fields[gemKeyFieldIdx];
        if (!gemField.Present
            || !SaveFieldValues.TryParseUInt(gemField.Value, out var keyU64)
            || keyU64 == 0
            || keyU64 > uint.MaxValue)
        {
            return (false, 0);
        }
        return (true, (uint)keyU64);
    }

    /// <summary>
    /// Called by <see cref="SocketRow.ChangeGemCommand"/> — forwards to
    /// the dialog code-behind to open a gem-filtered Item Picker.
    /// </summary>
    internal void RequestChangeGem(SocketRow row) => ChangeGemRequested?.Invoke(row);

    /// <summary>
    /// Apply a user-picked gem to <paramref name="row"/>. Routes by
    /// state: empty → batch-fill (promote endurance + itemkey to
    /// present), filled → in-place change (overwrite itemkey + reset
    /// endurance). Raises <c>_validSocketCount</c> first when the slot
    /// index is past it, so the slot is open in-game; re-picking the gem
    /// already in an unopened slot is how a user repairs it, and counts
    /// as a change. Inside an Apply-Set batch the journal entry waits for
    /// the commit.
    /// </summary>
    public GemPickResult ApplyGemPick(SocketRow row, uint newGemKey)
    {
        if (RejectIfSnapshotStale(row))
        {
            return GemPickResult.Failed;
        }
        var sameGem = row.IsFilled && newGemKey == row.CurrentGemKey;
        // A gem must carry its own gamedata max_endurance. Without
        // iteminfo we cannot know it, and guessing reinstates exactly the
        // above-the-cap value that makes the engine reject the item — so
        // refuse rather than write something plausible-looking. Checked
        // before the socket is opened, so a refusal writes nothing.
        ushort endurance = 0;
        if (!sameGem)
        {
            if (ResolveGemEndurance(newGemKey) is not { } known)
            {
                row.LastError = "iteminfo not loaded — gem durability unknown";
                StatusMessage = UiText.Get("SocketNoIteminfo",
                    "Game data (iteminfo) isn't loaded, so a gem's durability can't be read. "
                    + "Point the editor at the game install and reopen this dialog — writing a "
                    + "guessed durability makes the game reject the item's sockets.");
                return GemPickResult.Failed;
            }
            endurance = known;
        }
        // Open the slot before the gem: a gem at an index the item's
        // _validSocketCount does not cover is a state the game never writes,
        // and the engine re-seals every socket on such an item. Doing the
        // count first means a failure here leaves the save consistent.
        if (!TryEnsureSocketOpened(row, out var opened))
        {
            return GemPickResult.Failed;
        }
        if (sameGem)
        {
            if (!opened)
            {
                StatusMessage = UiText.Get("SocketSameGem", "Same gem as current — no write performed.");
                return GemPickResult.NoChange;
            }
            row.LastError = null;
            RecordEdit(
                UiText.Format("JournalSocketOpened", "Opened socket {1} on {0}", row.ItemName, row.SocketIndex),
                UiText.Format("SocketOpenedDone", "Opened socket {1} on {0}.", row.ItemName, row.SocketIndex));
            return GemPickResult.Changed;
        }
        var pathToSocket = new[]
        {
            new PathStep((uint)row.InventoryListFieldIdx, (uint)row.BagIndex),
            new PathStep((uint)row.ItemListFieldIdx, (uint)row.ItemIndex),
            new PathStep((uint)row.SocketListFieldIdx, (uint)row.SocketIndex),
        };
        var enduranceBytes = BitConverter.GetBytes(endurance);
        var keyBytes = BitConverter.GetBytes(newGemKey);

        try
        {
            if (!row.IsFilled)
            {
                // Empty → fill. Both fields go absent → present in one
                // batch so the slot transitions atomically; mask flips
                // from [0x00] to [0x03] in one re-emit.
                _loader.SetScalarFieldsPresentBatch(new List<ScalarPresentBatchOp>
                {
                    new(row.BlockIndex, pathToSocket, row.EnduranceFieldIdx, MakePresent: true, enduranceBytes),
                    new(row.BlockIndex, pathToSocket, row.GemKeyFieldIdx, MakePresent: true, keyBytes),
                });
            }
            else
            {
                // Filled → change: key and endurance in one batch, so a
                // swapped gem never keeps the old gem's worn durability.
                _loader.SetScalarFieldsBatch(new List<ScalarBatchOp>
                {
                    new(row.BlockIndex, pathToSocket, row.GemKeyFieldIdx, keyBytes),
                    new(row.BlockIndex, pathToSocket, row.EnduranceFieldIdx, enduranceBytes),
                });
            }
        }
        catch (CrimsonSaveException ex)
        {
            StatusMessage = UiText.Format("SocketApplyFailed",
                "Apply failed ({0}, item {1}, socket {2}): {3}",
                row.BagLabel, row.ItemName, row.SocketIndex, ex.Message);
            row.LastError = ex.Message;
            if (opened)
            {
                // The socket count did change; account for that write.
                RecordEdit(
                    UiText.Format("JournalSocketOpened", "Opened socket {1} on {0}", row.ItemName, row.SocketIndex),
                    StatusMessage);
            }
            return GemPickResult.Failed;
        }
        // Mirror state back so the row UI repaints and a follow-up
        // edit of the same slot routes through the "filled" branch
        // without a reload.
        var newGemName = LocalizationProvider.FormatPair(_localization.ItemNames(newGemKey));
        var wasFilled = row.IsFilled;
        row.AppliedGemKey = newGemKey;
        row.AppliedGemName = newGemName;
        row.SetFilled(newGemKey, newGemName);
        row.LastError = null;
        RecordEdit(
            wasFilled
                ? UiText.Format("JournalSocketSet", "Set gem in {0} socket {1} → {2}",
                    row.ItemName, row.SocketIndex, newGemName)
                : UiText.Format("JournalSocketFilled", "Filled gem in {0} socket {1} → {2}",
                    row.ItemName, row.SocketIndex, newGemName),
            wasFilled
                ? UiText.Format("SocketSetDone", "Set gem in {0} socket {1}: → {2}.",
                    row.ItemName, row.SocketIndex, newGemName)
                : UiText.Format("SocketFilledDone", "Filled gem in {0} socket {1}: → {2}.",
                    row.ItemName, row.SocketIndex, newGemName));
        return GemPickResult.Changed;
    }

    // Journal lines of an open Apply-Set batch; logged once it commits.
    private readonly List<string> _pendingJournal = new();

    /// <summary>
    /// Account for one landed edit: journal it, mark dirty and re-baseline
    /// the snapshot. Inside an Apply-Set batch the journal line waits for
    /// the commit, since a rolled-back batch wrote nothing.
    /// </summary>
    private void RecordEdit(string journalLine, string status)
    {
        StatusMessage = status;
        if (_deferredDepth > 0)
        {
            _pendingJournal.Add(journalLine);
            return;
        }
        _journal.Log(UiText.Get("JournalCatSockets", "Sockets"), journalLine);
        IsDirty = true;
        ResyncSnapshotVersion();
    }

    /// <summary>
    /// Clear a filled socket: both <c>_currentEndurance</c> +
    /// <c>_itemKey</c> are demoted to absent in one batch so the mask
    /// flips from <c>[0x03]</c> back to <c>[0x00]</c>. No-op on
    /// already-empty rows.
    /// </summary>
    internal void ApplyClear(SocketRow row)
    {
        if (!row.IsFilled || RejectIfSnapshotStale(row))
        {
            return;
        }
        var pathToSocket = new[]
        {
            new PathStep((uint)row.InventoryListFieldIdx, (uint)row.BagIndex),
            new PathStep((uint)row.ItemListFieldIdx, (uint)row.ItemIndex),
            new PathStep((uint)row.SocketListFieldIdx, (uint)row.SocketIndex),
        };
        try
        {
            var ops = new List<ScalarPresentBatchOp>
            {
                new ScalarPresentBatchOp(
                    row.BlockIndex, pathToSocket, row.EnduranceFieldIdx,
                    MakePresent: false, Array.Empty<byte>()),
                new ScalarPresentBatchOp(
                    row.BlockIndex, pathToSocket, row.GemKeyFieldIdx,
                    MakePresent: false, Array.Empty<byte>()),
            };
            _loader.SetScalarFieldsPresentBatch(ops);
        }
        catch (CrimsonSaveException ex)
        {
            StatusMessage = UiText.Format("SocketClearFailed",
                "Clear failed ({0}, item {1}, socket {2}): {3}",
                row.BagLabel, row.ItemName, row.SocketIndex, ex.Message);
            row.LastError = ex.Message;
            return;
        }
        var prevName = row.AppliedGemName ?? row.CurrentGemName;
        row.SetEmpty();
        row.LastError = null;
        IsDirty = true;
        _journal.Log(UiText.Get("JournalCatSockets", "Sockets"),
            UiText.Format("JournalSocketCleared", "Cleared gem in {0} socket {1} (was {2})",
                row.ItemName, row.SocketIndex, prevName));
        StatusMessage = UiText.Format("SocketClearDone", "Cleared gem in {0} socket {1} (was {2}).",
            row.ItemName, row.SocketIndex, prevName);
        ResyncSnapshotVersion();
    }

    /// <summary>
    /// True when the save has been mutated by something other than this
    /// dialog since its rows were built, so every row's
    /// <c>(bag, item)</c> element index may now address a different item.
    /// </summary>
    /// <remarks>
    /// The Tools dialogs are non-modal over a live main window sharing
    /// one loader handle, and a length-changing edit there (Remove
    /// Element, or an item clone) shifts every later element index in
    /// the same list. Writing through a stale row would then open a
    /// socket and drop a gem into an item the user never selected — the
    /// exact filled-but-sealed shape this editor exists to avoid, on an
    /// innocent item and with no error raised. So writes are gated
    /// rather than attempted. Required by
    /// vendor/crimson-rs/docs/save-mutation-version.md, which names the
    /// socket editor specifically.
    /// </remarks>
    private bool IsSnapshotStale
    {
        get
        {
            if (_deferredDepth > 0)
            {
                // A deferred batch bumps the version once, at commit, so
                // mid-batch there is nothing new to compare against.
                return false;
            }
            try
            {
                return _loader.GetMutationVersion() != _snapshotVersion;
            }
            catch (InvalidOperationException)
            {
                return false; // save unloaded under us — nothing to guard
            }
        }
    }

    /// <summary>
    /// Re-baseline <see cref="_snapshotVersion"/> after this dialog's own
    /// write, so our mutations don't read as somebody else's.
    /// </summary>
    private void ResyncSnapshotVersion()
    {
        if (_deferredDepth > 0)
        {
            return; // the commit bumps once; resync happens after it
        }
        try
        {
            _snapshotVersion = _loader.GetMutationVersion();
        }
        catch (InvalidOperationException)
        {
            // Save unloaded — leave the baseline alone.
        }
    }

    /// <summary>
    /// Refuse a write against a stale snapshot and tell the user why.
    /// </summary>
    private bool RejectIfSnapshotStale(SocketRow row)
    {
        if (WriteGate.IsBusy)
        {
            row.LastError = StatusMessage = UiText.Get("WriteGateBusy", "Another edit is still running; try again when it finishes.");
            return true;
        }
        if (!IsSnapshotStale)
        {
            return false;
        }
        row.LastError = "save changed elsewhere — reopen this dialog";
        StatusMessage = UiText.Get("SocketSnapshotStale",
            "The save was modified in another window since this list was built, so the "
            + "rows may no longer point at the items they name. Close and reopen "
            + "Tools → Edit Item Sockets before editing.");
        return true;
    }

    /// <summary>
    /// Make sure the parent item's <c>_validSocketCount</c> covers
    /// <paramref name="row"/>'s slot index, so the slot is actually
    /// open in-game. Returns <c>true</c> when the slot is (now) open
    /// and the caller may write the gem.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Two distinct starting states, which need different writes:
    ///
    /// </para>
    /// <list type="bullet">
    ///   <item><b>Field present</b> (the item has had at least one
    ///     socket opened): an in-place
    ///     <see cref="ISaveLoader.SetScalarField"/> raising the u8 is
    ///     enough.</item>
    ///   <item><b>Field ABSENT</b> (a never-socketed item — the game's
    ///     encoding for "zero opened sockets"; it never writes an
    ///     explicit 0): the field has no byte range, so the in-place
    ///     setter fails with <c>NOT_SCALAR (-12)</c> and the count
    ///     stays absent. It has to be promoted absent → present via
    ///     <see cref="ISaveLoader.SetScalarFieldPresent"/>.</item>
    /// </list>
    /// <para>
    /// A gem written into a socket the engine considers unopened is
    /// bad data to the game, and it re-seals every socket on the item.
    /// </para>
    /// </remarks>
    private bool TryEnsureSocketOpened(SocketRow row, out bool wrote)
    {
        wrote = false;
        if (row.ValidSocketCountFieldIdx < 0)
        {
            // Schema doesn't carry the field at all — nothing to
            // maintain, and nothing we can check. Let the write through
            // (matches the pre-existing permissive contract).
            return true;
        }
        // Clamp UP only. The write is absolute, so without the Max a
        // stale mirror (two dialogs open over one loader) could LOWER the
        // count and strand already-installed gems outside the window.
        var needed = (byte)Math.Max(
            row.CurrentValidSocketCount, Math.Min(byte.MaxValue, row.SocketIndex + 1));
        if (row.ValidSocketCountPresent && row.CurrentValidSocketCount >= needed)
        {
            return true;
        }
        var pathToItem = new[]
        {
            new PathStep((uint)row.InventoryListFieldIdx, (uint)row.BagIndex),
            new PathStep((uint)row.ItemListFieldIdx, (uint)row.ItemIndex),
        };
        try
        {
            if (!row.ValidSocketCountPresent)
            {
                _loader.SetScalarFieldPresent(row.BlockIndex, pathToItem,
                    row.ValidSocketCountFieldIdx, makePresent: true, new[] { needed });
            }
            else
            {
                _loader.SetScalarField(row.BlockIndex, pathToItem,
                    row.ValidSocketCountFieldIdx, new[] { needed });
            }
        }
        catch (CrimsonSaveException ex)
        {
            // Hard-fail the whole edit: writing the gem anyway would
            // leave a filled socket outside the opened window, which is
            // exactly the shape the engine rejects.
            row.LastError = ex.Message;
            StatusMessage = UiText.Format("SocketOpenFailed",
                "Could not open socket {0} on {1}: {2} (code {3}). Gem not written.",
                row.SocketIndex, $"{row.BagLabel} · {row.ItemName}", ex.Message, ex.ErrorCode);
            return false;
        }
        // Propagate to every row of the same item so subsequent edits
        // see the new count and don't re-write it. Walk _allSockets,
        // not the filtered Sockets view: with a filter active the
        // hidden rows of this same item would otherwise keep a stale
        // "not present" flag and try to promote an already-present
        // field on the next edit.
        foreach (var r in _allSockets)
        {
            if (r.ItemIdentity == row.ItemIdentity)
            {
                r.CurrentValidSocketCount = needed;
                r.ValidSocketCountPresent = true;
            }
        }
        wrote = true;
        return true;
    }

    /// <summary>
    /// The <c>_currentEndurance</c> a freshly-socketed
    /// <paramref name="gemKey"/> must carry: the gem's own
    /// <c>iteminfo.max_endurance</c>. <c>null</c> means the iteminfo
    /// bridge isn't loaded, so the value is <b>unknowable</b> and the
    /// caller must refuse the write.
    /// </summary>
    /// <remarks>
    /// Not a heuristic — every gem the game itself socketed across the
    /// reference saves carries exactly this value (100 for the
    /// "AbyssGear_*_Special" durability family, 65535 for the rest),
    /// and a worn gem only ever sits <i>below</i> it (99 / 95 observed).
    /// <para>
    /// The null case matters: <c>LookupItemInfoSummary</c> returns null
    /// both for an unknown key <i>and</i> for a catalog that never
    /// loaded (<c>LocalizationProvider.TryBootstrapItemInfo</c> swallows
    /// a parse failure), and the dialog opens either way. Collapsing the
    /// two into <see cref="DefaultGemEndurance"/> would silently
    /// apply a blanket 65535 — on every gem at
    /// once. So the catalog is checked separately, and only a genuinely
    /// unknown key inside a loaded catalog (a CE-invented gem, where
    /// there is no cap to respect) takes the fallback.
    /// </para>
    /// </remarks>
    private ushort? ResolveGemEndurance(uint gemKey)
    {
        if (_localization.ItemCount == 0)
        {
            return null; // iteminfo bridge absent — value unknowable
        }
        return _localization.LookupItemInfoSummary(gemKey)?.MaxEndurance
               ?? DefaultGemEndurance;
    }
}
