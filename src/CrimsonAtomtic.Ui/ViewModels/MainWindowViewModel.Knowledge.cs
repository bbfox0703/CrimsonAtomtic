using CommunityToolkit.Mvvm.Input;
using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.Ui.Services;

namespace CrimsonAtomtic.Ui.ViewModels;

/// <summary>
/// Learning knowledge, including every abyss gate at once.
/// </summary>
public sealed partial class MainWindowViewModel
{
    /// <summary>
    /// Name prefixes the Abyss-Gate bulk-unlock flow harvests from
    /// <c>knowledgeinfo.pabgb</c>. Covers:
    /// <list type="bullet">
    ///   <item><c>AbyssGate_*</c> — per-gate discovery flags.</item>
    ///   <item><c>Knowledge_AbyssRuins_HyperSpace_*</c> — hyperspace ruin
    ///     discovery flags.</item>
    ///   <item><c>Knowledge_LevelGimmickIcon_AbyssGate</c> /
    ///     <c>Knowledge_LevelGimmickIcon_HyperSpace</c> — map-icon header
    ///     entries that CRIMSON-DESERT-SAVE-EDITOR's 398-key pack treats as
    ///     mandatory prelude rows. Without them the map icons stay
    ///     hidden even after the per-gate keys are present.</item>
    /// </list>
    /// </summary>
    private static readonly string[] AbyssGateKnowledgePrefixes =
    [
        "AbyssGate_",
        "Knowledge_AbyssRuins_HyperSpace",
        "Knowledge_LevelGimmickIcon_AbyssGate",
        "Knowledge_LevelGimmickIcon_HyperSpace",
    ];

    /// <summary>
    /// Tools menu: bulk-append every missing abyss-gate knowledge key
    /// into <c>KnowledgeSaveData._list</c>. Touches only the
    /// **discovery flag** layer (gates show up on the map) — the
    /// gate-state layer (whether the bridge is actually crossable in
    /// world) lives on each nested
    /// <c>FieldGimmickSaveData._initStateNameHash</c> and is handled
    /// by the per-gate Edit Abyss Gates dialog.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Mirrors CRIMSON-DESERT-SAVE-EDITOR's "No Map Reveal Abyss Gate
    /// Unlock Only" pack flow (398 hand-curated keys) — but the
    /// keyset is harvested live from <c>knowledgeinfo.pabgb</c> via
    /// <see cref="LocalizationProvider.EnumerateKnowledgeByNamePrefix"/>
    /// so no JSON pack is vendored. The harvested set is intersected
    /// with the user's current <c>_list</c> element keys before
    /// applying; already-discovered gates are left alone.
    /// </para>
    /// <para>
    /// <b>Field shape note:</b> across slots probed from 1.05 / 1.06 /
    /// 1.07 saves, <c>KnowledgeSaveData._list</c> is always an
    /// <c>object_list&lt;KnowledgeElementSaveData&gt;</c> (~1,740
    /// elements per save), <b>not</b> a <c>dynamic_array&lt;u32&gt;</c>.
    /// Each new entry is therefore created by cloning element 0 and
    /// patching <c>_key</c>, <c>_learnedFieldTime</c> and
    /// <c>_isNewMark</c> on the clone; a u32-array setter would read 0
    /// elements and corrupt the save.
    /// </para>
    /// <para>
    /// Cost: a clone and two scalar patches per missing key (the bool
    /// defaults to 0), all inside one deferred batch, so crimson-rs
    /// re-decodes the body once at commit instead of after every
    /// clone.
    /// </para>
    /// </remarks>
    [RelayCommand(CanExecute = nameof(HasSave))]
    private async Task UnlockAllAbyssGatesAsync()
    {
        BulkOpStatus = null;
        var document = _documentNumber;
        if (_loadedPath is null
            || Summary is not { Blocks: { } blocks }
            || ConfirmRequested is not { } ask)
        {
            return;
        }
        if (localization.KnowledgeCount == 0)
        {
            BulkOpStatus = UiText.Get("AbyssNoKnowledgeInfo",
                "Nothing to do — knowledgeinfo.pabgb not loaded (no game install configured).");
            return;
        }

        var service = new KnowledgeService(loader, _loadedPath, blocks);
        var ctx = service.Resolve(out var resolveError);
        if (ctx is null)
        {
            BulkOpStatus = resolveError;
            return;
        }

        // Pre-flight: harvest the matching catalog keys + diff against
        // what's already present. Background thread — the catalog scan
        // walks ~2k entries.
        var preview = await Task.Run(() =>
        {
            var harvested = localization
                .EnumerateKnowledgeByNamePrefix(AbyssGateKnowledgePrefixes)
                .Select(e => e.KnowledgeKey)
                .ToHashSet();
            var alreadyHave = 0;
            var toAdd = new List<uint>(harvested.Count);
            foreach (var k in harvested)
            {
                if (ctx.ExistingKeys.Contains(k)) alreadyHave++;
                else toAdd.Add(k);
            }
            // Sort for deterministic order — keeps the diff against an
            // unedited save minimal regardless of HashSet seed variation.
            toAdd.Sort();
            return (Harvested: harvested.Count, AlreadyHave: alreadyHave, ToAdd: toAdd);
        });

        if (preview.Harvested == 0)
        {
            BulkOpStatus = UiText.Get("AbyssNoEntries",
                "Nothing to do — no abyss-gate knowledge entries found in knowledgeinfo.pabgb.");
            return;
        }
        if (preview.ToAdd.Count == 0)
        {
            BulkOpStatus = UiText.Format("AbyssAllDiscovered",
                "Nothing to do — all {0} abyss-gate knowledge entries already discovered.", preview.Harvested);
            return;
        }

        var msg = UiText.Format("AbyssConfirmBody",
            "Inject {0} abyss-gate knowledge key(s) into {1}._list?\n\n"
            + "Harvested {2} matching keys from knowledgeinfo.pabgb ({3} name prefixes).\n"
            + "{4} already present in your save — left alone.\n"
            + "{0} will be appended.\n\n"
            + "This is the **discovery flag** layer only — abyss gates "
            + "show up on the map after this. To actually unlock gates "
            + "for crossing, use Tools → Edit Abyss Gates… for per-gate "
            + "state changes.\n\n"
            + "Reversible by reloading the save without writing.",
            preview.ToAdd.Count, KnowledgeService.KnowledgeSaveDataClass, preview.Harvested,
            AbyssGateKnowledgePrefixes.Length, preview.AlreadyHave);
        var ok = await ask(UiText.Get("AbyssConfirmTitle", "Unlock all abyss gates (map discovery)?"), msg);
        if (!ok)
        {
            BulkOpStatus = UiText.Get("DialogCancelled", "Cancelled.");
            return;
        }

        // The question left the other windows usable, so the list is read
        // again: a key learned meanwhile must not be added twice.
        using var writeGate = await WriteGate.EnterAsync().ConfigureAwait(true);
        if (document != _documentNumber)
        {
            RefuseForAnotherSave();
            return;
        }
        ctx = service.Resolve(out resolveError);
        if (ctx is null)
        {
            BulkOpStatus = resolveError;
            return;
        }
        var keysToAdd = preview.ToAdd.Where(k => !ctx.ExistingKeys.Contains(k)).ToList();
        if (keysToAdd.Count == 0)
        {
            BulkOpStatus = UiText.Format("AbyssAllDiscovered",
                "Nothing to do — all {0} abyss-gate knowledge entries already discovered.", preview.Harvested);
            return;
        }
        var baselineCount = ctx.BaselineCount;
        BulkOpStatus = UiText.Format("KnowledgeInjecting", "Injecting {0} knowledge key(s)…", keysToAdd.Count);
        var (applied, firstError, firstFailedKey) =
            await Task.Run(() => service.Append(ctx, keysToAdd));

        RefreshSelectedBlockSilently();

        if (firstError is null)
        {
            IsDirty = true;
            Journal.Log(UiText.Get("JournalCatAbyssGates", "Abyss gates"),
                UiText.Format("JournalAbyssAdded",
                    "Bulk-added {0} abyss-gate knowledge key(s) to {1}._list (map discovery)",
                    applied, KnowledgeService.KnowledgeSaveDataClass));
            OnPropertyChanged(nameof(WindowTitle));
            BulkOpStatus = UiText.Format("AbyssDone",
                "Done: added {0} abyss-gate knowledge key(s) ({1} total in {2}._list).",
                applied, baselineCount + applied, KnowledgeService.KnowledgeSaveDataClass);
        }
        else
        {
            if (applied > 0)
            {
                // Partial-success path: some entries did land before
                // the failure. The save is dirty either way — the
                // user needs to decide whether to keep the partial
                // progress or reload.
                IsDirty = true;
                Journal.Log(UiText.Get("JournalCatAbyssGates", "Abyss gates"),
                    UiText.Format("JournalAbyssAddedPartial",
                        "Bulk-added {0} of {1} abyss-gate knowledge key(s) before failure at key 0x{2}",
                        applied, keysToAdd.Count,
                        (firstFailedKey ?? 0u).ToString("X8", System.Globalization.CultureInfo.InvariantCulture)));
                OnPropertyChanged(nameof(WindowTitle));
            }
            BulkOpStatus = UiText.Format("KnowledgeInjectFailed",
                "Failed after {0}/{1}: {2} (code {3}). {4}",
                applied, keysToAdd.Count, ErrorText.Of(firstError), firstError.ErrorCode,
                applied > 0
                    ? UiText.Get("KnowledgeInjectFailedPartial", "Reload the save without writing to revert the partial progress.")
                    : UiText.Get("KnowledgeInjectFailedNone", "No changes written."));
        }
    }

    /// <summary>
    /// The set of knowledge keys already learned in this save
    /// (<c>KnowledgeSaveData._list._key</c>), or <c>null</c> when there's no
    /// save / no knowledge block. Drives the Knowledge editor's
    /// learned/unlearned column.
    /// </summary>
    internal HashSet<uint>? GetLearnedKnowledgeKeys()
    {
        if (_loadedPath is null || Summary is not { Blocks: { } blocks })
        {
            return null;
        }
        return new KnowledgeService(loader, _loadedPath, blocks).Resolve(out _)?.ExistingKeys;
    }

    /// <summary>
    /// Learn (inject) the given knowledge keys into
    /// <c>KnowledgeSaveData._list</c>, skipping any already present. Used by
    /// the Knowledge editor's "Learn selected" / "Learn all in category"
    /// actions. Returns <c>(ok, applied, message)</c>; sets
    /// <see cref="IsDirty"/> + logs on success.
    /// </summary>
    internal async Task<(bool Ok, int Applied, string Message)> LearnKnowledgeAsync(
        IReadOnlyCollection<uint> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (_loadedPath is null || Summary is not { Blocks: { } blocks })
        {
            return (false, 0, UiText.Get("DialogNoSaveLoaded", "No save loaded."));
        }
        var document = _documentNumber;
        // Read inside the gate: a key another edit adds must not be added twice.
        using var writeGate = await WriteGate.EnterAsync().ConfigureAwait(true);
        if (document != _documentNumber)
        {
            return (false, 0, RefuseForAnotherSave());
        }
        var service = new KnowledgeService(loader, _loadedPath, blocks);
        var ctx = service.Resolve(out var error);
        if (ctx is null)
        {
            return (false, 0, error ?? UiText.Get("KnowledgeListUnavailable", "Knowledge list unavailable."));
        }
        var toAdd = keys.Where(k => !ctx.ExistingKeys.Contains(k)).Distinct().ToList();
        if (toAdd.Count == 0)
        {
            return (true, 0, UiText.Get("KnowledgeAllLearned", "All selected knowledge is already learned."));
        }
        toAdd.Sort();

        var (applied, injectError, failedKey) = await Task.Run(() => service.Append(ctx, toAdd));
        RefreshSelectedBlockSilently();

        if (injectError is not null)
        {
            if (applied > 0)
            {
                IsDirty = true;
                Journal.Log(UiText.Get("JournalCatKnowledge", "Knowledge"),
                    UiText.Format("JournalKnowledgePartial",
                        "Learned {0} of {1} knowledge key(s) before failure at 0x{2}",
                        applied, toAdd.Count,
                        (failedKey ?? 0u).ToString("X8", System.Globalization.CultureInfo.InvariantCulture)));
                OnPropertyChanged(nameof(WindowTitle));
            }
            return (false, applied,
                UiText.Format("KnowledgeLearnFailed", "Failed after {0}/{1}: {2} (code {3}).",
                    applied, toAdd.Count, ErrorText.Of(injectError), injectError.ErrorCode));
        }

        IsDirty = true;
        Journal.Log(UiText.Get("JournalCatKnowledge", "Knowledge"),
            UiText.Format("JournalKnowledgeLearned", "Learned {0} knowledge key(s)", applied));
        OnPropertyChanged(nameof(WindowTitle));
        return (true, applied, UiText.Format("KnowledgeLearnDone", "Learned {0} knowledge key(s).", applied));
    }
}
