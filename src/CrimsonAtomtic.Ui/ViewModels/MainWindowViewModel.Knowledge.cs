using CommunityToolkit.Mvvm.Input;
using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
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
    /// Class name of the top-level block carrying the player's
    /// knowledge / discovery list. One per save.
    /// </summary>
    private const string KnowledgeSaveDataClass = SaveSchemaNames.KnowledgeSaveData;

    /// <summary>
    /// Object-list field on <see cref="KnowledgeSaveDataClass"/> that
    /// holds the player's known-knowledge entries. Each element is a
    /// <c>KnowledgeElementSaveData</c> with scalar fields
    /// <c>_key</c> (u32), <c>_level</c> (u8),
    /// <c>_learnedFieldTime</c> (u64) and <c>_isNewMark</c> (bool).
    /// </summary>
    private const string KnowledgeListFieldName = SaveSchemaNames.List;

    /// <summary>Scalar field names on a <c>KnowledgeElementSaveData</c> element.</summary>
    private const string KnowledgeElemKeyField = SaveSchemaNames.Key;
    private const string KnowledgeElemLearnedTimeField = SaveSchemaNames.LearnedFieldTime;
    private const string KnowledgeElemIsNewMarkField = SaveSchemaNames.IsNewMark;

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

        var ctx = ResolveKnowledgeList(blocks, out var resolveError);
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
            preview.ToAdd.Count, KnowledgeSaveDataClass, preview.Harvested,
            AbyssGateKnowledgePrefixes.Length, preview.AlreadyHave);
        var ok = await ask(UiText.Get("AbyssConfirmTitle", "Unlock all abyss gates (map discovery)?"), msg);
        if (!ok)
        {
            BulkOpStatus = UiText.Get("DialogCancelled", "Cancelled.");
            return;
        }

        var keysToAdd = preview.ToAdd;
        var baselineCount = ctx.BaselineCount;
        BulkOpStatus = UiText.Format("KnowledgeInjecting", "Injecting {0} knowledge key(s)…", keysToAdd.Count);
        var (applied, firstError, firstFailedKey) =
            await ApplyKnowledgeInjectAsync(ctx, keysToAdd);

        RefreshSelectedBlockSilently();

        if (firstError is null)
        {
            IsDirty = true;
            Journal.Log(UiText.Get("JournalCatAbyssGates", "Abyss gates"),
                UiText.Format("JournalAbyssAdded",
                    "Bulk-added {0} abyss-gate knowledge key(s) to {1}._list (map discovery)",
                    applied, KnowledgeSaveDataClass));
            OnPropertyChanged(nameof(WindowTitle));
            BulkOpStatus = UiText.Format("AbyssDone",
                "Done: added {0} abyss-gate knowledge key(s) ({1} total in {2}._list).",
                applied, baselineCount + applied, KnowledgeSaveDataClass);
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
                applied, keysToAdd.Count, firstError.Message, firstError.ErrorCode,
                applied > 0
                    ? UiText.Get("KnowledgeInjectFailedPartial", "Reload the save without writing to revert the partial progress.")
                    : UiText.Get("KnowledgeInjectFailedNone", "No changes written."));
        }
    }

    /// <summary>
    /// Resolved handles for appending into <c>KnowledgeSaveData._list</c>:
    /// the owning block, the list field index, the current element count
    /// (= append index), the per-element scalar field indices, and the
    /// set of <c>_key</c> values already present. Shared by the abyss-gate
    /// bulk-unlock and the mount-unlock dragon flow so neither duplicates
    /// the schema-drift guards.
    /// </summary>
    private sealed record KnowledgeListContext(
        int BlockIndex,
        int ListFieldIndex,
        int BaselineCount,
        int KeyFieldIndex,
        int LearnedTimeFieldIndex,
        int IsNewMarkFieldIndex,
        HashSet<uint> ExistingKeys);

    /// <summary>
    /// Locate <c>KnowledgeSaveData._list</c> (an <c>object_list</c>), read
    /// its per-element field indices off element 0, and collect the
    /// <c>_key</c> values already present. Returns <c>null</c> and sets
    /// <paramref name="error"/> on any not-found / schema-drift / empty-list
    /// condition (the same guards the abyss flow shipped with). Requires a
    /// loaded save.
    /// </summary>
    private KnowledgeListContext? ResolveKnowledgeList(
        IReadOnlyList<BlockSummary> blocks, out string? error)
    {
        error = null;
        if (_loadedPath is null)
        {
            error = UiText.Get("DialogNoSaveLoaded", "No save loaded.");
            return null;
        }
        var blockSummary = FindFirstBlockByClassName(blocks, KnowledgeSaveDataClass);
        if (blockSummary is null)
        {
            error = UiText.Format("KnowledgeErrNoBlock",
                "Nothing to do — no {0} block in this save.", KnowledgeSaveDataClass);
            return null;
        }
        BlockDetails details;
        try
        {
            details = loader.LoadBlockDetails(_loadedPath, blockSummary.Index);
        }
        catch (CrimsonSaveException ex)
        {
            error = UiText.Format("KnowledgeErrReadFail", "Could not read {0}: {1}",
                KnowledgeSaveDataClass, ex.Message);
            return null;
        }
        var listField = FindFieldByName(details, KnowledgeListFieldName);
        if (listField is null)
        {
            error = UiText.Format("KnowledgeErrNoField",
                "Schema drift: {0} has no {1} field. Bridge needs a new schema baseline.",
                KnowledgeSaveDataClass, KnowledgeListFieldName);
            return null;
        }
        // Reject the legacy dynamic_array shape — would mean a fresh
        // schema we haven't designed for. The append path is built
        // for object_list elements only.
        if (!string.Equals(listField.Kind, "object_list", StringComparison.Ordinal)
            || listField.Elements is not { } existingElements)
        {
            error = UiText.Format("KnowledgeErrBadKind",
                "Schema drift: {0}.{1} is '{2}', expected object_list. Bridge needs an update.",
                KnowledgeSaveDataClass, KnowledgeListFieldName, listField.Kind);
            return null;
        }
        if (existingElements.Count == 0)
        {
            error = UiText.Format("KnowledgeErrEmptyList",
                "Refusing to bulk-append into an empty {0}._list "
                + "(need at least one template element to clone). "
                + "Discover any knowledge in-game first.", KnowledgeSaveDataClass);
            return null;
        }

        // Discover the per-element field indices from the first existing
        // element — schema is uniform within a list.
        int keyFieldIdx = -1, learnedTimeFieldIdx = -1, isNewMarkFieldIdx = -1;
        foreach (var f in existingElements[0].Fields)
        {
            if (string.Equals(f.Name, KnowledgeElemKeyField, StringComparison.Ordinal))
                keyFieldIdx = f.FieldIndex;
            else if (string.Equals(f.Name, KnowledgeElemLearnedTimeField, StringComparison.Ordinal))
                learnedTimeFieldIdx = f.FieldIndex;
            else if (string.Equals(f.Name, KnowledgeElemIsNewMarkField, StringComparison.Ordinal))
                isNewMarkFieldIdx = f.FieldIndex;
        }
        if (keyFieldIdx < 0)
        {
            error = UiText.Format("KnowledgeErrNoKeyField",
                "Schema drift: KnowledgeElementSaveData has no '{0}' field. Bridge needs an update.",
                KnowledgeElemKeyField);
            return null;
        }

        var existingSet = new HashSet<uint>(existingElements.Count);
        foreach (var elem in existingElements)
        {
            foreach (var f in elem.Fields)
            {
                if (!string.Equals(f.Name, KnowledgeElemKeyField, StringComparison.Ordinal))
                    continue;
                if (SaveFieldValues.TryParseUInt(f.Value, out var k) && k <= uint.MaxValue)
                {
                    existingSet.Add((uint)k);
                }
                break;
            }
        }

        return new KnowledgeListContext(
            blockSummary.Index, listField.FieldIndex, existingElements.Count,
            keyFieldIdx, learnedTimeFieldIdx, isNewMarkFieldIdx, existingSet);
    }

    /// <summary>
    /// Append <paramref name="keysToAdd"/> into <c>KnowledgeSaveData._list</c>
    /// via a deferred clone+patch batch: clone element 0 to the tail, then
    /// patch <c>_key</c> (+ zero <c>_learnedFieldTime</c> / clear
    /// <c>_isNewMark</c> when present). Returns the count applied and the
    /// first error (with its key) on partial failure. Caller is expected to
    /// pass keys NOT already present (use <see cref="KnowledgeListContext"/>
    /// <c>.ExistingKeys</c> to filter). Runs on a background thread.
    /// </summary>
    private async Task<(int Applied, CrimsonSaveException? FirstError, uint? FirstFailedKey)>
        ApplyKnowledgeInjectAsync(KnowledgeListContext ctx, List<uint> keysToAdd)
    {
        using var writeGate = await WriteGate.EnterAsync().ConfigureAwait(true);
        var blockIdx = ctx.BlockIndex;
        var listFieldIdx = ctx.ListFieldIndex;
        var baselineCount = ctx.BaselineCount;
        var keyFieldIdx = ctx.KeyFieldIndex;
        var learnedTimeFieldIdx = ctx.LearnedTimeFieldIndex;
        var isNewMarkFieldIdx = ctx.IsNewMarkFieldIndex;
        var applied = 0;
        CrimsonSaveException? firstError = null;
        uint? firstFailedKey = null;

        await Task.Run(() =>
        {
            // One batch for the whole inject. A key that fails throws, which
            // rolls the batch back (a clone whose _key patch failed would
            // otherwise commit as a duplicate of element 0); the keys before
            // it are then injected again in a second batch.
            var first = InjectKnowledge(ctx, keysToAdd);
            if (first.Error is { } err && first.KeyFailed && first.Done > 0)
            {
                var again = InjectKnowledge(ctx, keysToAdd.Take(first.Done).ToList());
                applied = again.Error is null ? first.Done : 0;
                firstError = again.Error ?? err;
                firstFailedKey = again.Error is null ? first.FailedKey : again.FailedKey;
            }
            else
            {
                applied = first.Error is null ? first.Done : (first.KeyFailed ? first.Done : 0);
                firstError = first.Error;
                firstFailedKey = first.FailedKey;
            }
        });

        return (applied, firstError, firstFailedKey);
    }

    /// <summary>
    /// Append one knowledge element per key to the save's knowledge list
    /// inside one deferred batch: clone element 0, then set <c>_key</c>,
    /// <c>_learnedFieldTime</c> = 0 and <c>_isNewMark</c> = false, promoting
    /// a field the template has absent. The first key that fails throws,
    /// so the batch rolls back and nothing stays; <c>Done</c> counts the
    /// keys before it and <c>KeyFailed</c> is true. A failed commit leaves
    /// nothing, with <c>KeyFailed</c> false.
    /// </summary>
    private (int Done, CrimsonSaveException? Error, uint? FailedKey, bool KeyFailed) InjectKnowledge(
        KnowledgeListContext ctx, List<uint> keys)
    {
        var done = 0;
        uint? current = null;
        try
        {
            loader.RunDeferred(() =>
            {
                for (var i = 0; i < keys.Count; i++)
                {
                    current = keys[i];
                    var newIdx = ctx.BaselineCount + i;
                    loader.ListCloneElement(ctx.BlockIndex, ReadOnlySpan<PathStep>.Empty, ctx.ListFieldIndex,
                        sourceIndex: 0, destinationIndex: newIdx);
                    var newPath = new[] { new PathStep((uint)ctx.ListFieldIndex, (uint)newIdx) };
                    WriteKnowledgeField(ctx.BlockIndex, newPath, ctx.KeyFieldIndex, BitConverter.GetBytes(keys[i]));
                    if (ctx.LearnedTimeFieldIndex >= 0)
                    {
                        WriteKnowledgeField(ctx.BlockIndex, newPath, ctx.LearnedTimeFieldIndex,
                            BitConverter.GetBytes((ulong)0));
                    }
                    if (ctx.IsNewMarkFieldIndex >= 0)
                    {
                        WriteKnowledgeField(ctx.BlockIndex, newPath, ctx.IsNewMarkFieldIndex, [0]);
                    }
                    done++;
                }
                current = null;
            });
        }
        catch (CrimsonSaveException ex)
        {
            return current is { } key ? (done, ex, key, true) : (0, ex, null, false);
        }
        return (done, null, null, false);
    }

    /// <summary>
    /// Write a scalar on a freshly cloned element: in place when the template
    /// had it present, else by promoting it, since an absent field has no
    /// bytes to overwrite (NOT_SCALAR).
    /// </summary>
    private void WriteKnowledgeField(int blockIdx, PathStep[] path, int fieldIdx, byte[] bytes)
    {
        try
        {
            loader.SetScalarField(blockIdx, path, fieldIdx, bytes);
        }
        catch (CrimsonSaveException ex) when (ex.ErrorCode == CrimsonErrorCode.NotScalar)
        {
            loader.SetScalarFieldPresent(blockIdx, path, fieldIdx, makePresent: true, bytes);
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
        if (Summary is not { Blocks: { } blocks })
        {
            return null;
        }
        return ResolveKnowledgeList(blocks, out _)?.ExistingKeys;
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
            return (false, 0, "No save loaded.");
        }
        var ctx = ResolveKnowledgeList(blocks, out var error);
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

        var (applied, injectError, failedKey) = await ApplyKnowledgeInjectAsync(ctx, toAdd);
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
                    applied, toAdd.Count, injectError.Message, injectError.ErrorCode));
        }

        IsDirty = true;
        Journal.Log(UiText.Get("JournalCatKnowledge", "Knowledge"),
            UiText.Format("JournalKnowledgeLearned", "Learned {0} knowledge key(s)", applied));
        OnPropertyChanged(nameof(WindowTitle));
        return (true, applied, UiText.Format("KnowledgeLearnDone", "Learned {0} knowledge key(s).", applied));
    }
}
