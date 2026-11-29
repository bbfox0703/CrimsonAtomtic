using CommunityToolkit.Mvvm.Input;
using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;

namespace CrimsonAtomtic.Ui.ViewModels;

/// <summary>
/// Sealed Abyss Artifact challenges: which are completable, and the
/// Pattern B writes that complete one or all of them.
/// </summary>
public sealed partial class MainWindowViewModel
{
    /// <summary>
    /// Magic StringInfoKey hash that marks a Sealed Abyss Artifact
    /// challenge as <b>visible</b> in the in-game UI. Verified universal
    /// across all 12 solved-or-visible SA challenges in slot102 (Shield
    /// II / III / VI; Spear I; Sword III / IV; Bow I / III; Battle V;
    /// Operation VI; Living III; Hunting I; Crime I / VIII;
    /// ChallengeAndChange III). Always appears at <c>_usedTagList[1]</c>
    /// when the engine has discovered the challenge.
    /// </summary>
    private const uint VisibleTagHash = 3938836851u;

    // Note: there's also a "completed" magic tag (4104166156u) that the
    // engine writes to the catalog row's _usedTagList only AFTER the
    // user claims the reward in-game. Pattern B v1 doesn't write the
    // catalog at all, so we don't need that constant here — the engine
    // adds it when it processes the reward pickup.

    /// <summary>
    /// Append <paramref name="addTags"/> to <paramref name="existing"/>,
    /// preserving order and deduping (so repeated Mark-Complete clicks
    /// don't grow the list unbounded). Returns a fresh array suitable
    /// for <see cref="ISaveLoader.DynamicArraySetU32Elements"/>.
    /// </summary>
    private static uint[] MergeTags(IReadOnlyList<uint> existing, params uint[] addTags)
    {
        var seen = new HashSet<uint>(existing.Count + addTags.Length);
        var result = new List<uint>(existing.Count + addTags.Length);
        foreach (var t in existing)
        {
            if (seen.Add(t)) result.Add(t);
        }
        foreach (var t in addTags)
        {
            if (seen.Add(t)) result.Add(t);
        }
        return result.ToArray();
    }

    /// <summary>
    /// True when the current top-of-stack frame is a
    /// <c>MissionStateData</c> catalog row (positive <c>_key</c>,
    /// <c>_state != 5</c>) with an engine-shaped completion infrastructure
    /// in place — adjacent visibility twin at <c>catalog_idx + 1</c> in
    /// "visible" state AND a matching FAR tracker further down the list.
    /// Drives the visibility / CanExecute of the "Mark Challenge Complete"
    /// block-action button.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The FAR tracker is the safety net. Placeholder challenges (never
    /// met in-game, no artifact ever picked up) unlock only when the
    /// engine processes the artifact pickup, which is what creates the
    /// tracker; flipping their catalog state without it leaves the card
    /// hidden. Whether the player still holds an artifact is not checked:
    /// the tracker stays after the item is consumed. <b>This challenge is
    /// not matched to its specific artifact</b> — the user is responsible
    /// for selecting the right catalog row.
    /// </para>
    /// <para>
    /// No string-key category is required: any challenge with the
    /// FAR-tracker shape shows the button, and the user takes
    /// responsibility for the match (the warning dialog says so).
    /// </para>
    /// <para>
    /// Re-evaluated on every property read, which a change notification
    /// triggers from <see cref="NotifyNavigationChanged"/>
    /// and from the post-edit refresh — keeps the UI in sync after the
    /// _state field changes.
    /// </para>
    /// </remarks>
    public bool IsCurrentChallengeMarkable => TryReadCurrentChallengeContext(out _, out _);

    /// <summary>
    /// True when navigation is on a <c>MissionStateData</c> catalog row
    /// (class + path of length 1). Drives the "Mark Challenge Complete"
    /// button's <b>visibility</b> — independent of eligibility, so the
    /// button stays present on every catalog row and grays out (with
    /// tooltip explanation) when the row itself is ineligible.
    /// </summary>
    public bool IsCurrentNavOnMissionStateRow
    {
        get
        {
            if (_navStack.Count == 0
                || _navStack.Peek() is not BlockFrame frame
                || !string.Equals(frame.Block.ClassName, SaveSchemaNames.MissionStateData, StringComparison.Ordinal)
                || SelectedBlock is null
                || frame.Path is not { Count: 1 })
            {
                return false;
            }
            return true;
        }
    }

    /// <summary>
    /// Tooltip text for the "Mark Challenge Complete" button. When the
    /// challenge is eligible, returns the action-description string
    /// (<c>MarkChallengeCompleteTip</c> resource). When the row is on
    /// a <c>MissionStateData</c> catalog but ineligible, returns
    /// "<c>{MarkChallengeSkipReasonPrefix}</c> {skip reason}" so the
    /// user can see <i>why</i> the button is disabled (replaces the
    /// pre-2026-05-17 silent grey-out). Empty string when the button
    /// isn't visible at all.
    /// </summary>
    public string CurrentChallengeMarkTooltip
    {
        get
        {
            if (!IsCurrentNavOnMissionStateRow)
            {
                return string.Empty;
            }
            var markable = TryReadCurrentChallengeContext(out _, out var skipReason);
            if (markable)
            {
                return UiText.Find("MarkChallengeCompleteTip") ?? string.Empty;
            }
            var prefix = UiText.Find("MarkChallengeSkipReasonPrefix") ?? "Disabled:";
            return $"{prefix} {skipReason ?? "(unknown reason)"}";
        }
    }

    /// <summary>
    /// Mark the currently-displayed catalog <c>MissionStateData</c>
    /// challenge as completed using the engine-faithful <b>Pattern B v1</b>
    /// recipe — exactly the shape the engine writes for an in-game
    /// completion that hasn't been claimed yet (verified against the
    /// slot102 → live slot103 Hooves II transition):
    /// <list type="number">
    ///   <item>FAR tracker (negative-keyed entry at <c>_key =
    ///         adjacent_twin._key - 1</c>): <c>_state ← 5</c>,
    ///         <c>_completedTime</c> stamped, <c>_usedTagList</c> grown
    ///         to <c>[base, visible]</c>.</item>
    ///   <item>NEW <c>MissionStateData</c> entry appended to
    ///         <c>_missionStateList</c> with <c>_key = X_2 sub-mission
    ///         catalog key</c> ("Use the sealed Abyss artifact"
    ///         follow-up). Implemented as <c>ListCloneElement</c> of
    ///         the FAR tracker (the clone inherits state=2, branched=
    ///         present, tags=[base] — the right shape) followed by a
    ///         <c>_key</c> + <c>_branchedTime</c> patch.</item>
    ///   <item><b>Catalog row + adjacent twin: NOT TOUCHED.</b> The
    ///         engine writes those (and the alertHistory entry) only
    ///         when the user actually claims the reward in-game (uses
    ///         the artifact item). After this edit + reload, the
    ///         engine sees the pre-completed state and offers the
    ///         user the reward pickup, which then triggers the rest
    ///         of the bookkeeping naturally.</item>
    /// </list>
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Gate</b>: the button only enables when (a) the adjacent twin
    /// is in "visible" state (state=5 + _completedTime present +
    /// tags ≥ 2), and (b) the FAR tracker exists and isn't already at
    /// state=5. Both require the user to have picked up the reward
    /// artifact for this challenge in-game, which is what creates the
    /// FAR tracker; holding it now is not required. Any
    /// MissionStateData row with the right shape is eligible.
    /// </para>
    /// <para>
    /// Pattern B v1 is the result of a long iterative debug. Earlier
    /// patterns (A v1 / v2 / v3) tried to write the post-claim state
    /// directly to the catalog row + adjacent twin + alertHistory; all
    /// three regressed previously-visible challenge cards into the
    /// "unknown / locked" UI state because some piece we couldn't
    /// fully reverse-engineer was missing. Pattern B v1 sidesteps that
    /// by writing only what the engine writes pre-claim and letting
    /// the engine fill in the rest on next load.
    /// </para>
    /// </remarks>
    [RelayCommand(CanExecute = nameof(IsCurrentChallengeMarkable))]
    private async Task MarkCurrentChallengeCompleteAsync()
    {
        using var writeGate = await WriteGate.EnterAsync().ConfigureAwait(true);
        BulkOpStatus = null;
        if (!TryReadCurrentChallengeContext(out var ctx, out _)
            || ConfirmRequested is not { } ask
            || _loadedPath is null)
        {
            return;
        }

        var farTagsAfter = MergeTags(ctx.FarUsedTagList, VisibleTagHash).Length;

        // Localized confirm. The detail block is a format string ({0}..{10})
        // so each language controls its own wording while the placeholders
        // carry the run-time values; the warning block is static. Inline
        // English fallbacks keep this working even if a resource key is
        // missing (the `?? "..."` shape also keeps CA1863/CompositeFormat
        // from firing on string.Format). {10} = the conditional follow-up
        // bullet, itself a localized line that already ends with a newline.
        var updateOrCreate = UiText.Find(
                ctx.FollowUpAlreadyExists ? "MarkChallengeWordUpdate" : "MarkChallengeWordCreate")
            ?? (ctx.FollowUpAlreadyExists ? "update" : "create");
        var followUpLine = UiText.Find(
                ctx.FollowUpAlreadyExists ? "MarkChallengeFollowUpExists" : "MarkChallengeFollowUpNew")
            ?? (ctx.FollowUpAlreadyExists
                ? "  • X_2 sub-mission entry already exists; skipped insert.\n"
                : "  • NEW MissionStateData entry appended (cloned from FAR tracker, "
                  + "_key + _branchedTime patched to the X_2 sub-mission shape).\n");
        var detailFmt = UiText.Find("MarkChallengeConfirmDetail")
            ?? ("Mark this challenge as completed using the Pattern B v1 recipe?\n\n"
                + "  Challenge key: {0}\n"
                + "  Internal name: {1}\n"
                + "  Adjacent visibility twin key: {2}\n"
                + "  FAR tracker: idx {3}, key {4}\n"
                + "  X_2 sub-mission to {5}: key {6} ({7})\n\n"
                + "What this writes:\n"
                + "  • FAR tracker _state ← 5 + _completedTime stamped.\n"
                + "  • FAR tracker _usedTagList: {8} → {9} entries (adds visible magic tag).\n"
                + "{10}"
                + "  • Catalog row + adjacent twin: UNTOUCHED. Engine handles those at reward pickup.\n\n");
        var warnings = UiText.Find("MarkChallengeConfirmWarnings")
            ?? ("[!! HOLD THE MATCHING ARTIFACT] Confirm that the Sealed Abyss Artifact for THIS "
                + "specific challenge is currently in your inventory. The editor does not check "
                + "your inventory, and the in-game reward-claim "
                + "flow on next reload only completes if the matching artifact for this challenge "
                + "is in your bag. Pattern B v1 on its own is not enough — the artifact pickup is "
                + "the engine's gating signal.\n\n"
                + "[!! VERIFIED ON Shield II / Spear I / Hooves II / Slash III IN SLOT102] "
                + "Pattern B v1 is reverse-engineered from the engine's natural Hooves II "
                + "completion (slot102 → live slot103 transition). The recipe writes the "
                + "pre-claim state and lets the engine finish bookkeeping on next load. "
                + "Earlier patterns that tried to write the post-claim state directly all "
                + "corrupted the in-game UI. CONFIRM YOUR SAVE IS BACKED UP before proceeding "
                + "(auto-backup at %LOCALAPPDATA%\\CrimsonAtomtic\\Backups\\ — File → "
                + "Restore from Backup… can roll back).\n\n"
                + "[!! WILL AFFECT GAME PROGRESSION] Forcing the FAR tracker to state=5 tells the "
                + "engine the challenge is complete; downstream content / NPC dialogues that "
                + "depend on this challenge being done will trigger.\n\n"
                + "[!! ACHIEVEMENTS WILL NOT UNLOCK] Steam / platform achievements only fire on "
                + "a real in-game completion. Marking via file edit will not trigger the "
                + "achievement, and once the challenge is in this state the engine won't re-fire "
                + "it on subsequent legitimate completion. Do not use this for challenges you "
                + "intend to complete legitimately later.\n\n"
                + "Proceed?");
        var msg = string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            detailFmt,
            ctx.CatalogKey, ctx.InternalName, ctx.TwinKey, ctx.FarElementIdx, ctx.TwinKey - 1u,
            updateOrCreate, ctx.FollowUpKey, ctx.FollowUpInternalName,
            ctx.FarUsedTagList.Count, farTagsAfter, followUpLine) + warnings;
        var ok = await ask(
            UiText.Find("MarkChallengeConfirmTitle")
                ?? "Mark challenge complete (Pattern B v1)?",
            msg);
        if (!ok)
        {
            BulkOpStatus = UiText.Find("MarkChallengeCancelled") ?? "Mark cancelled.";
            return;
        }

        BulkOpStatus = UiText.Get("MarkApplying", "Applying Pattern B v1 (FAR tracker + X_2 sub-mission)…");
        // Compute timestamp watermark — engine-natural completions
        // always sort after older ones.
        if (await Task.Run(() => ScanMaxMissionCompletedTime()) is not { } maxCt)
        {
            BulkOpStatus = UiText.Get("MarkFailedWatermark",
                "Mark failed: a quest block could not be read, so the completion time cannot be placed after the existing ones.");
            return;
        }
        var newCt = maxCt == 0UL ? 1UL : maxCt + 1UL;
        var newElementIdx = ctx.MissionStateListCount; // append index (= old count)

        var lookup = TryReadFarKeyFieldIdx(ctx);
        if (lookup.Error is { } lookupErr)
        {
            BulkOpStatus = UiText.Format("MarkFailedReadFar",
                "Mark failed (could not re-read FAR tracker): {0}", lookupErr.Message);
            return;
        }
        if (lookup.FarKeyFieldIdx < 0)
        {
            BulkOpStatus = UiText.Get("MarkFailedNoKey",
                "Mark failed: FAR tracker lacks a _key field — recipe can't continue.");
            return;
        }

        // One batch, so a failing step rolls the whole challenge back.
        var error = await Task.Run(() =>
        {
            try
            {
                loader.RunDeferred(() =>
                {
                    if (ApplyPatternBv1Writes(ctx, newCt, newElementIdx, lookup.FarKeyFieldIdx) is { } err)
                    {
                        throw err;
                    }
                });
                return null;
            }
            catch (CrimsonSaveException ex)
            {
                return ex;
            }
        });

        RefreshSelectedBlockSilently();

        if (error is null)
        {
            IsDirty = true;
            Journal.Log(UiText.Get("JournalCatMarkChallenge", "Mark Challenge"),
                UiText.Format("JournalMarkOne",
                    "Marked challenge {0} ({1}) complete (Pattern B v1)", ctx.CatalogKey, ctx.InternalName));
            OnPropertyChanged(nameof(WindowTitle));
            BulkOpStatus = ctx.FollowUpAlreadyExists
                ? UiText.Format("MarkDoneExisting",
                    "Marked {0} ({1}) complete via Pattern B v1 — FAR tracker idx {2} flipped "
                    + "(X_2 sub-mission already existed).",
                    ctx.CatalogKey, ctx.InternalName, ctx.FarElementIdx)
                : UiText.Format("MarkDoneNew",
                    "Marked {0} ({1}) complete via Pattern B v1 — FAR tracker idx {2} flipped, "
                    + "X_2 sub-mission entry created at idx {3}.",
                    ctx.CatalogKey, ctx.InternalName, ctx.FarElementIdx, newElementIdx);
        }
        else
        {
            BulkOpStatus = UiText.Format("MarkFailedGeneric",
                "Mark failed: {0}. Save state may be partial — reload without writing to revert.",
                error.Message);
        }
        NotifyMarkChallengeStateChanged();
    }

    /// <summary>
    /// Look up the FAR tracker's <c>_key</c> field index — needed to
    /// patch the freshly-cloned X_2 entry's key into the right shape.
    /// Returns <c>(-1, ex)</c> on FFI failure, <c>(-1, null)</c> on
    /// schema-shape failure, <c>(idx, null)</c> on success.
    /// </summary>
    private (int FarKeyFieldIdx, CrimsonSaveException? Error) TryReadFarKeyFieldIdx(
        CurrentChallengeContext ctx)
    {
        if (_loadedPath is null) return (-1, null);
        try
        {
            var top = loader.LoadBlockDetails(_loadedPath, ctx.MissionTopBlockIdx);
            var listField = top.Fields[ctx.MissionListFieldIdx];
            var far = listField.Elements![ctx.FarElementIdx];
            foreach (var f in far.Fields)
            {
                if (f.Name == SaveSchemaNames.Key) return (f.FieldIndex, null);
            }
            return (-1, null);
        }
        catch (CrimsonSaveException ex)
        {
            return (-1, ex);
        }
    }

    /// <summary>
    /// Apply Pattern B v1 to <paramref name="contexts"/> in order inside one
    /// deferred batch. The first challenge that fails throws, so the batch
    /// rolls back and nothing of this sweep stays; <c>Done</c> then counts
    /// the challenges before it and <c>ChallengeFailed</c> is true. A failed
    /// commit also leaves nothing, with <c>ChallengeFailed</c> false.
    /// </summary>
    private (int Done, CrimsonSaveException? Error, uint ErrorKey, bool ChallengeFailed) SweepPatternB(
        IReadOnlyList<CurrentChallengeContext> contexts, Dictionary<int, int> startCounts, ulong startCt,
        IProgress<(int Done, int Total, uint CurrentKey)>? reporter)
    {
        var counts = new Dictionary<int, int>(startCounts);
        var ct = startCt;
        var done = 0;
        try
        {
            loader.RunDeferred(() =>
            {
                foreach (var c in contexts)
                {
                    reporter?.Report((done, contexts.Count, c.CatalogKey));
                    var lookup = TryReadFarKeyFieldIdx(c);
                    if (lookup.FarKeyFieldIdx < 0)
                    {
                        throw new ChallengeFailedException(c.CatalogKey, lookup.Error ?? new CrimsonSaveException(0,
                            $"Challenge {c.CatalogKey}: FAR tracker lacks _key field."));
                    }
                    var appendIdx = counts[c.MissionTopBlockIdx];
                    if (ApplyPatternBv1Writes(c, ct, appendIdx, lookup.FarKeyFieldIdx) is { } err)
                    {
                        throw new ChallengeFailedException(c.CatalogKey, err);
                    }
                    if (!c.FollowUpAlreadyExists)
                    {
                        counts[c.MissionTopBlockIdx] = appendIdx + 1;
                    }
                    ct++;
                    done++;
                }
            });
        }
        catch (ChallengeFailedException failed)
        {
            return (done, failed.Error, failed.Key, true);
        }
        catch (CrimsonSaveException commitEx)
        {
            return (0, commitEx, 0u, false);
        }
        reporter?.Report((done, contexts.Count, 0u));
        return (done, null, 0u, false);
    }

    /// <summary>A challenge's Pattern B v1 writes failed; carries its key and the native error.</summary>
    private sealed class ChallengeFailedException(uint key, CrimsonSaveException error)
        : Exception(error.Message, error)
    {
        public uint Key { get; } = key;

        public CrimsonSaveException Error { get; } = error;
    }

    /// <summary>
    /// Apply the Pattern B v1 mutation set for one challenge. Shared
    /// by the per-row "Mark Challenge Complete" button and the bulk
    /// sweep (Tools → Complete Eligible … Sealed Abyss Artifact
    /// Challenges).
    /// Synchronous — wrap in <c>Task.Run</c> at the call site so the
    /// 5–6 length-changing FFI calls don't freeze the UI.
    /// </summary>
    /// <param name="ctx">Pre-built context (catalog row + FAR tracker addressing).</param>
    /// <param name="newCt">Timestamp watermark — must sort after every prior <c>_completedTime</c>.</param>
    /// <param name="appendElementIdx">
    /// Index where the cloned X_2 entry will land. Caller is
    /// responsible for tracking running list size across bulk applies
    /// (each successful apply with <c>!FollowUpAlreadyExists</c> grows
    /// the list by 1).
    /// </param>
    /// <param name="farKeyFieldIdx">
    /// FAR tracker's <c>_key</c> field index — must be looked up via
    /// <see cref="TryReadFarKeyFieldIdx"/> before calling.
    /// </param>
    /// <returns><c>null</c> on success; the failing exception otherwise.</returns>
    private CrimsonSaveException? ApplyPatternBv1Writes(
        CurrentChallengeContext ctx, ulong newCt, int appendElementIdx, int farKeyFieldIdx)
    {
        var ctBytes = BitConverter.GetBytes(newCt);
        var farPath = new[] { new PathStep((uint)ctx.MissionListFieldIdx, (uint)ctx.FarElementIdx) };
        var newPath = new[] { new PathStep((uint)ctx.MissionListFieldIdx, (uint)appendElementIdx) };
        try
        {
            // Phase 1: clone FAR tracker to end of list (only when the
            // X_2 entry doesn't already exist). The clone inherits
            // FAR's CURRENT shape (state=2, branched=present,
            // tags=[base]) — perfect template for the new X_2 sub-
            // mission entry.
            //
            // Each length-changing call (ListCloneElement,
            // SetScalarFieldPresent toggling, DynamicArraySetU32Elements)
            // forces a full body re-decode in crimson-rs — these are
            // the dominant cost (~25ms each on a 5MB body). Trailing
            // scalar setters get batched into one
            // SetScalarFieldsBatch call to cut FFI roundtrips, even
            // though the body re-decode count is unchanged.
            if (!ctx.FollowUpAlreadyExists)
            {
                loader.ListCloneElement(
                    ctx.MissionTopBlockIdx,
                    Array.Empty<PathStep>(),
                    ctx.MissionListFieldIdx,
                    ctx.FarElementIdx,
                    appendElementIdx);
            }

            // Phase 2a: length-changing parts of the FAR tracker
            // update — completedTime presence-promote (when absent)
            // + usedTagList grow.
            if (!ctx.FarCompletedTimeAlreadyPresent)
            {
                loader.SetScalarFieldPresent(
                    ctx.MissionTopBlockIdx, farPath,
                    ctx.FarCompletedTimeFieldIdx,
                    makePresent: true, ctBytes);
            }
            var farTarget = MergeTags(ctx.FarUsedTagList, VisibleTagHash);
            loader.DynamicArraySetU32Elements(
                ctx.MissionTopBlockIdx, farPath,
                ctx.FarUsedTagListFieldIdx, farTarget);

            // Phase 2b + 3: every remaining scalar mutation in one
            // call, up to 3 FFI round trips fewer per challenge. Inside the
            // caller's RunDeferred a failing op leaves the ops before it
            // applied, so the error is returned and the caller throws to
            // roll the whole batch back. Validation fails only on schema
            // drift, which would have errored earlier in this method.
            var batch = new List<ScalarBatchOp>(4)
            {
                new ScalarBatchOp(
                    ctx.MissionTopBlockIdx, farPath,
                    ctx.FarStateFieldIdx, new byte[] { 5 }),
            };
            if (ctx.FarCompletedTimeAlreadyPresent)
            {
                batch.Add(new ScalarBatchOp(
                    ctx.MissionTopBlockIdx, farPath,
                    ctx.FarCompletedTimeFieldIdx, ctBytes));
            }
            if (!ctx.FollowUpAlreadyExists)
            {
                batch.Add(new ScalarBatchOp(
                    ctx.MissionTopBlockIdx, newPath,
                    farKeyFieldIdx, BitConverter.GetBytes(ctx.FollowUpKey)));
                batch.Add(new ScalarBatchOp(
                    ctx.MissionTopBlockIdx, newPath,
                    ctx.FarBranchedTimeFieldIdx, ctBytes));
            }
            loader.SetScalarFieldsBatch(batch);
            return null;
        }
        catch (CrimsonSaveException ex)
        {
            return ex;
        }
    }

    /// <summary>
    /// Pre-flight scan exposed for the Sealed Abyss preview dialog (and
    /// any future caller): enumerate every eligible SA-artifact challenge
    /// context in the loaded save. Pure read — safe to call off the UI
    /// thread (the dialog wraps it in <c>Task.Run</c>). Returns an empty
    /// preview when no save / iteminfo is loaded.
    /// </summary>
    /// <param name="includeNonSealedArtifact">
    /// false (default, strict): only true <c>Challenge_SealedArtifact_*</c>
    /// missions are candidates. true (broad): also include any other mission a
    /// Sealed_Abyss_Artifact item happens to point at (abyss gates, node /
    /// territory, knowledge / discovery, generic missions) — unsupported for
    /// Pattern B v1; the dialog warns before enabling it.
    /// </param>
    internal BulkSaPreview ScanSealedArtifactCandidates(bool includeNonSealedArtifact = false)
    {
        if (_loadedPath is null
            || Summary is not { Blocks: { } blocks }
            || localization.ItemCount == 0)
        {
            return new BulkSaPreview(
                0, Array.Empty<CurrentChallengeContext>(), 0, 0, 0, 0,
                Array.Empty<(uint, string?, string)>());
        }
        return ScanBulkSealedArtifactCandidates(blocks, includeNonSealedArtifact);
    }

    /// <summary>
    /// Apply Pattern B v1 to the given Sealed Abyss challenge contexts
    /// (the checked rows from the preview dialog). Behaviour-preserving
    /// extraction of the former bulk command's apply loop: deferred-
    /// redecode batch, per-challenge progress, partial-success journal +
    /// status. Returns (applied, firstError, firstErrorKey).
    /// </summary>
    internal async Task<(int Applied, CrimsonSaveException? Err, uint ErrKey)>
        ApplySealedArtifactChallengesAsync(IReadOnlyList<CurrentChallengeContext> contexts)
    {
        using var writeGate = await WriteGate.EnterAsync().ConfigureAwait(true);
        if (_loadedPath is null || contexts.Count == 0)
        {
            return (0, null, 0u);
        }

        // Apply loop: read FAR key field per ctx (cheap — mutation_version
        // cache handles repeat block reads), then run Pattern B v1
        // writes on the thread pool. Track running list count across
        // applies so successive X_2 inserts land at the right index.
        //
        // Live progress: each per-challenge write triggers ~3 body
        // re-decodes in crimson-rs (~25ms each on a 5MB body) — the
        // sweep takes ~8–10s for the full 141-artifact set. An
        // IProgress<T> callback marshals "N/total — challenge K"
        // ticks back to the UI thread so the status footer animates
        // instead of looking frozen.
        var totalCandidates = contexts.Count;
        BulkOpStatus = UiText.Format("BulkMarkProgress", "Applying Pattern B v1: {0} / {1}…", 0, totalCandidates);
        if (await Task.Run(() => ScanMaxMissionCompletedTime()) is not { } baseCt)
        {
            BulkOpStatus = UiText.Get("MarkFailedWatermark",
                "Mark failed: a quest block could not be read, so the completion time cannot be placed after the existing ones.");
            return (0, new CrimsonSaveException(CrimsonErrorCode.BodyParse, BulkOpStatus), 0u);
        }
        var newCt = baseCt == 0UL ? 1UL : baseCt + 1UL;
        // Per-block running append index — different QuestSaveData
        // blocks have independent _missionStateList counts.
        var perBlockCount = new Dictionary<int, int>();
        foreach (var c in contexts)
        {
            if (!perBlockCount.ContainsKey(c.MissionTopBlockIdx))
            {
                perBlockCount[c.MissionTopBlockIdx] = c.MissionStateListCount;
            }
        }

        // Progress<T> captures the UI SynchronizationContext at
        // construction (this method runs on the UI thread), so
        // ((IProgress<…>)progress).Report(...) from inside Task.Run
        // posts the lambda back to the UI thread automatically.
        var progress = new Progress<(int Done, int Total, uint CurrentKey)>(p =>
        {
            BulkOpStatus = p.CurrentKey == 0
                ? UiText.Format("BulkMarkProgress", "Applying Pattern B v1: {0} / {1}…", p.Done, p.Total)
                : UiText.Format("BulkMarkProgressKey", "Applying Pattern B v1: {0} / {1} — challenge 0x{2}",
                    p.Done, p.Total, p.CurrentKey.ToString("X8", System.Globalization.CultureInfo.InvariantCulture));
        });
        var reporter = (IProgress<(int Done, int Total, uint CurrentKey)>)progress;

        // The whole sweep runs in one deferred batch (one re-decode). A
        // challenge that fails throws, which rolls the batch back, since the
        // steps before the failure would otherwise commit a half-written
        // challenge; the challenges before it are then applied again in a
        // second batch, so each challenge lands whole or not at all.
        var (applied, firstError, firstErrorKey) = await Task.Run<(int, CrimsonSaveException?, uint)>(() =>
        {
            var first = SweepPatternB(contexts, perBlockCount, newCt, reporter);
            if (first.Error is null || !first.ChallengeFailed || first.Done == 0)
            {
                return first.ChallengeFailed || first.Error is null
                    ? (first.Done, first.Error, first.ErrorKey)
                    : (0, first.Error, 0u);
            }
            var prefix = contexts.Take(first.Done).ToList();
            var again = SweepPatternB(prefix, perBlockCount, newCt, reporter: null);
            return again.Error is null
                ? (first.Done, first.Error, first.ErrorKey)
                : (0, again.Error, again.ErrorKey);
        });

        RefreshSelectedBlockSilently();

        if (firstError is null)
        {
            IsDirty = true;
            Journal.Log(UiText.Get("JournalCatMarkChallenge", "Mark Challenge"),
                UiText.Format("JournalBulkMark",
                    "Bulk-completed {0} Sealed Abyss Artifact challenge(s) (Pattern B v1)", applied));
            OnPropertyChanged(nameof(WindowTitle));
            BulkOpStatus = UiText.Format("BulkMarkDone",
                "Done: bulk-completed {0} of {1} eligible Sealed Abyss Artifact challenge(s) via Pattern B v1.",
                applied, contexts.Count);
        }
        else
        {
            BulkOpStatus = UiText.Format("BulkMarkFailedWhole",
                "Bulk Mark stopped at challenge {0}: {3}. The {1} of {2} challenge(s) before it are complete; "
                + "nothing of challenge {0} was written.",
                firstErrorKey, applied, contexts.Count, firstError.Message);
            // Even partial success counts as dirty so the user sees
            // the title-bar warning + can still Save what landed.
            if (applied > 0)
            {
                IsDirty = true;
                Journal.Log(UiText.Get("JournalCatMarkChallenge", "Mark Challenge"),
                    UiText.Format("JournalBulkMarkPartial",
                        "Bulk-completed {0} Sealed Abyss Artifact challenge(s) (Pattern B v1, partial — failed at {1})",
                        applied, firstErrorKey));
                OnPropertyChanged(nameof(WindowTitle));
            }
        }
        NotifyMarkChallengeStateChanged();
        return (applied, firstError, firstErrorKey);
    }

    /// <summary>
    /// Pre-flight scan for the bulk SA challenge sweep: enumerate
    /// every SA artifact iteminfo carries, map each to its catalog
    /// mission key via
    /// <see cref="LocalizationProvider.GetItemLookDetailMissionInfo"/>,
    /// then walk every <c>QuestSaveData._missionStateList</c> looking
    /// for catalog rows that match. For each match, try to build a
    /// Pattern B v1 context via
    /// <see cref="TryBuildChallengeContextFromCatalogRow"/>; counters
    /// track why each row was skipped so the confirm dialog can show
    /// the breakdown.
    /// </summary>
    private BulkSaPreview ScanBulkSealedArtifactCandidates(IReadOnlyList<BlockSummary> blocks, bool includeNonSealedArtifact = false)
    {
        if (_loadedPath is null)
        {
            return default;
        }
        // 1. Enumerate every Sealed Abyss Artifact item key from
        //    iteminfo and map each to its challenge mission key via the
        //    forward look_detail_mission_info lookup. Whether the player
        //    holds the artifact is deliberately not checked: the
        //    eligibility signal is the FAR tracker in the save, created on
        //    first pickup and kept after the item is consumed or dropped,
        //    so TryBuildChallengeContextFromCatalogRow gates on the
        //    save-side data shape alone.
        var allArtifacts = new HashSet<uint>(
            localization.EnumerateItemsByStringKeyPrefix("Sealed_Abyss_Artifact")
                        .Select(p => p.ItemKey));
        if (allArtifacts.Count == 0)
        {
            return new BulkSaPreview(0, new List<CurrentChallengeContext>(), 0, 0, 0, 0,
                Array.Empty<(uint, string?, string)>());
        }
        var missionKeyToArtifact = new Dictionary<uint, uint>();
        var skippedNoMission = 0;
        foreach (var ik in allArtifacts)
        {
            var mk = localization.GetItemLookDetailMissionInfo(ik);
            if (mk is null)
            {
                skippedNoMission++;
                continue;
            }
            if (!includeNonSealedArtifact)
            {
                // Strict (default): only true Challenge_SealedArtifact_*
                // missions. In 1.10 a Sealed_Abyss_Artifact item can also point
                // at abyss-gate / node / knowledge-discovery / generic missions,
                // which Pattern B v1 must not touch (e.g. Challenge_Discover_*
                // needs KnowledgeSaveData the recipe never writes). The broad
                // scan includes them, behind a dialog warning.
                var name = localization.MissionInfoStringKey(mk.Value);
                if (name is null
                    || !name.StartsWith("Challenge_SealedArtifact_", StringComparison.Ordinal))
                {
                    skippedNoMission++;
                    continue;
                }
            }
            // 1:1 invariant (verified upstream) — collisions shouldn't
            // happen but defend just in case: keep first wins.
            missionKeyToArtifact.TryAdd(mk.Value, ik);
        }
        if (missionKeyToArtifact.Count == 0)
        {
            return new BulkSaPreview(
                allArtifacts.Count, new List<CurrentChallengeContext>(),
                skippedNoMission, 0, 0, 0,
                Array.Empty<(uint, string?, string)>());
        }

        // 2. Walk QuestSaveData blocks to find catalog rows whose
        //    _key is in the artifact-mission-key set. For each match,
        //    try to build a Pattern B v1 context.
        var candidates = new List<CurrentChallengeContext>();
        var skippedNoFar = 0;
        var skippedAlreadyDone = 0;
        var skippedOther = 0;
        // Per-key skip reasons so the dialog can pinpoint exactly which
        // catalog rows were filtered out. Captures (catalog _key,
        // internal name, reason string) for every row that
        // TryBuildChallengeContextFromCatalogRow rejected.
        var skipDetails = new List<(uint Key, string? Name, string Reason)>();
        foreach (var b in blocks)
        {
            if (!string.Equals(b.ClassName, SaveSchemaNames.QuestSaveData, StringComparison.Ordinal))
            {
                continue;
            }
            BlockDetails top;
            try { top = loader.LoadBlockDetails(_loadedPath, b.Index); }
            catch (CrimsonSaveException) { continue; }
            for (var fi = 0; fi < top.Fields.Count; fi++)
            {
                var listField = top.Fields[fi];
                if (!string.Equals(listField.Name, SaveSchemaNames.MissionStateList, StringComparison.Ordinal)
                    || listField.Elements is not { Count: > 0 } siblings)
                {
                    continue;
                }
                for (var ei = 0; ei < siblings.Count; ei++)
                {
                    var row = siblings[ei];
                    if (!string.Equals(row.ClassName, SaveSchemaNames.MissionStateData, StringComparison.Ordinal))
                    {
                        continue;
                    }
                    // Quick filter: pull _key and check membership before
                    // running the full context build.
                    DecodedFieldRow? keyFld = null;
                    DecodedFieldRow? stateFld = null;
                    foreach (var f in row.Fields)
                    {
                        if (keyFld is null && f.Name == SaveSchemaNames.Key) keyFld = f;
                        else if (stateFld is null && f.Name == SaveSchemaNames.State) stateFld = f;
                    }
                    if (keyFld is null
                        || !SaveFieldValues.TryParseUInt(keyFld.Value, out var kU64)
                        || kU64 == 0
                        || kU64 > uint.MaxValue
                        || !missionKeyToArtifact.ContainsKey((uint)kU64))
                    {
                        continue;
                    }
                    // Already done: catalog state=5 is a separate skip
                    // bucket from "context build failed".
                    if (stateFld is not null
                        && SaveFieldValues.TryParseUInt(stateFld.Value, out var stateU64)
                        && stateU64 == 5UL)
                    {
                        skippedAlreadyDone++;
                        continue;
                    }
                    if (!TryBuildChallengeContextFromCatalogRow(
                        b.Index, fi, ei, out var ctx, out var skipReason, out var notPickedUp))
                    {
                        // Not picked up yet (no FAR tracker, or an unfinished
                        // pickup) is counted apart from every other reason.
                        if (notPickedUp) skippedNoFar++;
                        else skippedOther++;
                        // Capture a per-key entry so the dialog can show
                        // exactly which challenges were skipped + why.
                        skipDetails.Add(((uint)kU64,
                            localization.MissionInfoStringKey((uint)kU64),
                            skipReason ?? "(unknown reason)"));
                        continue;
                    }
                    candidates.Add(ctx);
                }
            }
        }
        return new BulkSaPreview(
            allArtifacts.Count, candidates,
            skippedNoMission, skippedNoFar, skippedAlreadyDone, skippedOther,
            skipDetails);
    }

    /// <summary>
    /// Pre-flight result for the bulk SA challenge sweep.
    /// <see cref="KnownArtifactCount"/> is the total number of
    /// <c>Sealed_Abyss_Artifact_*</c> rows iteminfo carries, not the
    /// subset the player holds: eligibility is the save-side data shape
    /// only.
    /// <see cref="SkipDetails"/> carries per-key (catalog _key,
    /// internal name, reason) tuples for every challenge that was
    /// considered but rejected — surfaced in the confirm dialog so
    /// users can see exactly which challenges were skipped and why.
    /// </summary>
    internal readonly record struct BulkSaPreview(
        int KnownArtifactCount,
        IReadOnlyList<CurrentChallengeContext> Candidates,
        int SkippedNoMission,
        int SkippedNoFar,
        int SkippedAlreadyDone,
        int SkippedOther,
        IReadOnlyList<(uint Key, string? Name, string Reason)> SkipDetails);

    /// <summary>
    /// Find the largest <c>_completedTime</c> present across every
    /// <c>MissionStateData</c> entry in the loaded save. Used by the
    /// Pattern B v1 recipe to stamp the FAR tracker with a value that
    /// sorts after every prior engine-natural completion.
    /// </summary>
    private ulong? ScanMaxMissionCompletedTime()
    {
        if (_loadedPath is null || Summary is not { Blocks: { } blocks })
        {
            return 0UL;
        }
        ulong max = 0;
        foreach (var b in blocks)
        {
            if (!string.Equals(b.ClassName, SaveSchemaNames.QuestSaveData, StringComparison.Ordinal))
            {
                continue;
            }
            BlockDetails top;
            try { top = loader.LoadBlockDetails(_loadedPath, b.Index); }
            // A quest block that cannot be read might hold the newest time;
            // stamping below it would sort the new completion before older ones.
            catch (CrimsonSaveException) { return null; }
            foreach (var listField in top.Fields)
            {
                if (!string.Equals(listField.Name, SaveSchemaNames.MissionStateList, StringComparison.Ordinal)
                    || listField.Elements is not { Count: > 0 } missions)
                {
                    continue;
                }
                foreach (var m in missions)
                {
                    foreach (var f in m.Fields)
                    {
                        if (f.Name != SaveSchemaNames.CompletedTime) continue;
                        if (f.Present
                            && SaveFieldValues.TryParseUInt(f.Value, out var v)
                            && v > max)
                        {
                            max = v;
                        }
                        break;
                    }
                }
            }
        }
        return max;
    }

    /// <summary>
    /// Inspect the current top-of-stack <see cref="BlockFrame"/>; when
    /// it's a catalog <c>MissionStateData</c> challenge currently at
    /// <c>_state != 5</c>, populate <paramref name="ctx"/> with the
    /// addressing info needed by
    /// <see cref="MarkCurrentChallengeCompleteAsync"/>.
    /// Returns false (with default <paramref name="ctx"/>) when any
    /// precondition fails.
    /// </summary>
    private bool TryReadCurrentChallengeContext(
        out CurrentChallengeContext ctx, out string? skipReason)
    {
        ctx = default;
        skipReason = null;
        if (_navStack.Count == 0
            || _navStack.Peek() is not BlockFrame frame
            || !string.Equals(frame.Block.ClassName, SaveSchemaNames.MissionStateData, StringComparison.Ordinal)
            || SelectedBlock is not { } topBlock
            // Path must be exactly one step (the missionStateList element).
            || frame.Path is not { Count: 1 } path1)
        {
            skipReason = "navigation not on a MissionStateData catalog row";
            return false;
        }
        var pathStep = path1[0];
        return TryBuildChallengeContextFromCatalogRow(
            topBlock.Index, (int)pathStep.FieldIndex, (int)pathStep.ElementIndex,
            out ctx, out skipReason);
    }

    /// <summary>
    /// Bulk-friendly variant of <see cref="TryReadCurrentChallengeContext"/>
    /// addressed by (topBlockIdx, listFieldIdx, catalogElementIdx)
    /// instead of the nav-stack. Used both by the per-row button
    /// (wrapper above) and the Tools → Bulk Complete Held Sealed
    /// Artifact Challenges sweep.
    /// </summary>
    /// <param name="skipReason">
    /// When the method returns false, set to a human-readable reason
    /// explaining which gate failed (X_2 follow-up lookup failed, FAR
    /// tracker missing, etc.). Bulk sweep surfaces these in the
    /// confirm dialog so the user can see which challenges were
    /// skipped and why. Null when the method returns true.
    /// </param>
    private bool TryBuildChallengeContextFromCatalogRow(
        int topBlockIdx,
        int listFieldIdx,
        int catalogElementIdx,
        out CurrentChallengeContext ctx,
        out string? skipReason)
        => TryBuildChallengeContextFromCatalogRow(topBlockIdx, listFieldIdx, catalogElementIdx,
            out ctx, out skipReason, out _);

    /// <summary>
    /// <see cref="TryBuildChallengeContextFromCatalogRow(int, int, int, out CurrentChallengeContext, out string?)"/>,
    /// and <paramref name="notPickedUp"/> is true when the challenge is
    /// skipped because the artifact has not been picked up in-game yet (no
    /// FAR tracker, or a twin row the pickup has not finished).
    /// </summary>
    private bool TryBuildChallengeContextFromCatalogRow(
        int topBlockIdx,
        int listFieldIdx,
        int catalogElementIdx,
        out CurrentChallengeContext ctx,
        out string? skipReason,
        out bool notPickedUp)
    {
        ctx = default;
        skipReason = null;
        notPickedUp = false;
        if (_loadedPath is null) { skipReason = "no save loaded"; return false; }

        BlockDetails parentTop;
        try
        {
            parentTop = loader.LoadBlockDetails(_loadedPath, topBlockIdx);
        }
        catch (CrimsonSaveException ex)
        {
            skipReason = $"LoadBlockDetails failed: {ex.Message}";
            return false;
        }
        if (listFieldIdx < 0 || listFieldIdx >= parentTop.Fields.Count)
        { skipReason = "listFieldIdx out of range"; return false; }
        var listField = parentTop.Fields[listFieldIdx];
        var siblings = listField.Elements;
        if (siblings is null || catalogElementIdx < 0 || catalogElementIdx >= siblings.Count)
        { skipReason = "catalogElementIdx out of range"; return false; }
        var catalogRow = siblings[catalogElementIdx];
        if (!string.Equals(catalogRow.ClassName, SaveSchemaNames.MissionStateData, StringComparison.Ordinal))
        { skipReason = $"unexpected class '{catalogRow.ClassName}'"; return false; }
        DecodedFieldRow? keyFld = null, stateFld = null;
        foreach (var f in catalogRow.Fields)
        {
            if (keyFld is null && f.Name == SaveSchemaNames.Key) keyFld = f;
            else if (stateFld is null && f.Name == SaveSchemaNames.State) stateFld = f;
        }
        if (keyFld is null || stateFld is null)
        { skipReason = "catalog row missing _key or _state field"; return false; }
        if (!SaveFieldValues.TryParseUInt(keyFld.Value, out var keyU64)
            || keyU64 == 0
            || keyU64 > uint.MaxValue
            || !SaveFieldValues.TryParseUInt(stateFld.Value, out var stateU64))
        { skipReason = "catalog _key/_state could not be parsed"; return false; }
        // Catalog-only: negative-encoded engine-internal keys (0xFFFFxxxx) are
        // out of scope.
        if (keyU64 >= 0xFFFF0000UL)
        { skipReason = "catalog _key is negative-encoded (sub-step row, not a top-level catalog)"; return false; }
        if (stateU64 == 5UL)
        { skipReason = "already complete (catalog _state == 5)"; return false; }
        var name = localization.MissionInfoStringKey((uint)keyU64);
        // The recipe computes the X_2 follow-up sub-mission key from
        // `name + "_2"`, so we need a name.
        if (name is null)
        { skipReason = $"missioninfo bridge has no internal name for key {keyU64}"; return false; }

        // 1. Adjacent twin
        var twinElementIdx = catalogElementIdx + 1;
        if (twinElementIdx >= siblings.Count)
        { skipReason = "no adjacent row (catalog is the last element)"; return false; }
        var twin = siblings[twinElementIdx];
        if (!string.Equals(twin.ClassName, SaveSchemaNames.MissionStateData, StringComparison.Ordinal))
        { skipReason = $"adjacent row class is '{twin.ClassName}', expected MissionStateData"; return false; }
        DecodedFieldRow? twinKeyFld = null, twinStateFld = null, twinCtFld = null, twinTagsFld = null;
        foreach (var f in twin.Fields)
        {
            if (twinKeyFld is null && f.Name == SaveSchemaNames.Key) twinKeyFld = f;
            else if (twinStateFld is null && f.Name == SaveSchemaNames.State) twinStateFld = f;
            else if (twinCtFld is null && f.Name == SaveSchemaNames.CompletedTime) twinCtFld = f;
            else if (twinTagsFld is null && f.Name == SaveSchemaNames.UsedTagList) twinTagsFld = f;
        }
        if (twinKeyFld is null || twinStateFld is null || twinCtFld is null || twinTagsFld is null)
        { skipReason = "adjacent twin missing one of (_key, _state, _completedTime, _usedTagList)"; return false; }
        if (!SaveFieldValues.TryParseUInt(twinKeyFld.Value, out var twinKeyU64)
            || twinKeyU64 < 0xFFFF0000UL
            || twinKeyU64 > uint.MaxValue)
        { skipReason = "adjacent twin _key is not negative-encoded (not an SA-shape twin)"; return false; }
        // Visibility gate: twin must be at state=5 + _completedTime present + 2+ tags.
        // That's the engine's "user has picked up the artifact" marker —
        // without it the recipe is unsafe (likely to leave the card hidden).
        if (!SaveFieldValues.TryParseUInt(twinStateFld.Value, out var twinStateU64) || twinStateU64 != 5UL)
        { skipReason = "adjacent twin _state != 5 (artifact never picked up)"; notPickedUp = true; return false; }
        if (!twinCtFld.Present)
        { skipReason = "adjacent twin _completedTime absent (artifact pickup incomplete)"; notPickedUp = true; return false; }
        var twinKey = (uint)twinKeyU64;
        uint[] twinTags;
        var twinPath = new[] { new PathStep((uint)listFieldIdx, (uint)twinElementIdx) };
        try
        {
            twinTags = loader.DynamicArrayGetU32Elements(
                topBlockIdx, twinPath, twinTagsFld.FieldIndex);
        }
        catch (CrimsonSaveException ex)
        { skipReason = $"twin _usedTagList read failed: {ex.Message}"; return false; }
        if (twinTags.Length < 2)
        { skipReason = $"twin _usedTagList only has {twinTags.Length} entries (need 2: base + visible)"; return false; }

        // 2. X_2 follow-up sub-mission key (catalog name + "_2"). The
        // anchor-scan missioninfo bridge drops negative-keyed rows
        // (0xFFFFxxxx) so multi-objective challenges whose `_2`
        // sub-step lives in that range (Living_*/Cooking series, etc.)
        // can't be located via name-lookup. Pattern B v1 is verified
        // only on linear single-step challenges (Shield II / Spear I /
        // Hooves II / Slash III), so this skip is correct — the
        // diagnostic just makes it visible.
        var followUpName = name + "_2";
        var followUpKeyOpt = localization.LookupMissionKeyByInternalName(followUpName);
        if (followUpKeyOpt is not { } followUpKey)
        {
            skipReason = $"X_2 follow-up '{followUpName}' not in missioninfo bridge "
                + "(likely a multi-objective challenge with negative-keyed sub-steps; "
                + "Pattern B v1 doesn't cover this shape)";
            return false;
        }

        // 3. FAR tracker — walk the list for entry with _key = twinKey - 1
        var farKey = twinKey - 1u;
        int? farElementIdx = null;
        bool followUpExists = false;
        for (var i = 0; i < siblings.Count; i++)
        {
            var sib = siblings[i];
            if (!string.Equals(sib.ClassName, SaveSchemaNames.MissionStateData, StringComparison.Ordinal))
            {
                continue;
            }
            foreach (var f in sib.Fields)
            {
                if (f.Name != SaveSchemaNames.Key) continue;
                if (!f.Present
                    || !SaveFieldValues.TryParseUInt(f.Value, out var k)
                    || k > uint.MaxValue)
                {
                    break;
                }
                if (k == farKey)
                {
                    farElementIdx = i;
                }
                else if (k == followUpKey)
                {
                    followUpExists = true;
                }
                break;
            }
        }
        if (farElementIdx is not { } farIdx)
        { skipReason = $"FAR tracker (key 0x{(twinKey - 1u):X8}) not found in _missionStateList"; notPickedUp = true; return false; }

        // Locate FAR tracker's field indices for the writes we'll do.
        var far = siblings[farIdx];
        DecodedFieldRow? farStateFld = null, farCtFld = null, farTagsFld = null, farBranchedFld = null;
        foreach (var f in far.Fields)
        {
            if (farStateFld is null && f.Name == SaveSchemaNames.State) farStateFld = f;
            else if (farCtFld is null && f.Name == SaveSchemaNames.CompletedTime) farCtFld = f;
            else if (farTagsFld is null && f.Name == SaveSchemaNames.UsedTagList) farTagsFld = f;
            else if (farBranchedFld is null && f.Name == "_branchedTime") farBranchedFld = f;
        }
        if (farStateFld is null || farCtFld is null || farTagsFld is null || farBranchedFld is null)
        { skipReason = "FAR tracker missing one of (_state, _completedTime, _usedTagList, _branchedTime)"; return false; }
        // Skip if FAR is already at state=5 (engine has already marked completion;
        // user just needs to claim the reward in-game to push it to catalog).
        if (SaveFieldValues.TryParseUInt(farStateFld.Value, out var farStateU64) && farStateU64 == 5UL)
        { skipReason = "FAR tracker already at state=5 (challenge engine-completed; claim reward in-game)"; return false; }
        // FAR's _branchedTime must already be present (engine sets it on
        // artifact pickup); the cloned X_2 entry needs this field to
        // exist so we can patch its value to the new ct.
        if (!farBranchedFld.Present)
        { skipReason = "FAR tracker _branchedTime absent (artifact pickup not recorded)"; return false; }

        var farPath = new[] { new PathStep((uint)listFieldIdx, (uint)farIdx) };
        uint[] farTags;
        try
        {
            farTags = loader.DynamicArrayGetU32Elements(
                topBlockIdx, farPath, farTagsFld.FieldIndex);
        }
        catch (CrimsonSaveException ex)
        { skipReason = $"FAR _usedTagList read failed: {ex.Message}"; return false; }

        // No held-artifact check: the engine's eligibility signal is the
        // FAR tracker's presence in the save (created on first artifact
        // pickup, kept after the item is consumed), so current inventory
        // would drop legitimate candidates. The data-shape gates above are
        // the ones that matter.

        ctx = new CurrentChallengeContext(
            CatalogKey: (uint)keyU64,
            InternalName: name,
            MissionTopBlockIdx: topBlockIdx,
            MissionListFieldIdx: listFieldIdx,
            CatalogElementIdx: catalogElementIdx,
            TwinKey: twinKey,
            FarElementIdx: farIdx,
            FarStateFieldIdx: farStateFld.FieldIndex,
            FarCompletedTimeFieldIdx: farCtFld.FieldIndex,
            FarCompletedTimeAlreadyPresent: farCtFld.Present,
            FarUsedTagListFieldIdx: farTagsFld.FieldIndex,
            FarUsedTagList: farTags,
            FarBranchedTimeFieldIdx: farBranchedFld.FieldIndex,
            FollowUpKey: followUpKey,
            FollowUpInternalName: followUpName,
            FollowUpAlreadyExists: followUpExists,
            MissionStateListCount: siblings.Count);
        return true;
    }

    /// <summary>
    /// Addressing info for the in-focus catalog challenge plus its
    /// engine-side completion infrastructure (adjacent visibility twin
    /// at <c>catalog_idx + 1</c>, FAR tracker at
    /// <c>_key = adjacent_twin._key - 1</c>, and the X_2 follow-up
    /// sub-mission catalog key) needed by the Pattern B v1 recipe.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Engine completion shape</b> (verified slot102 → live slot103
    /// engine-natural Hooves II completion + slot102 Shield III static
    /// reference):
    /// </para>
    /// <list type="bullet">
    ///   <item>Catalog row: NEVER touched by completion. Engine writes
    ///         it only when the user CLAIMS the reward (uses the
    ///         artifact item).</item>
    ///   <item>Adjacent twin (<c>catalog_idx + 1</c>, key
    ///         <c>0xFFFFxxxx</c>): set to
    ///         <c>state=5 + _completedTime + tags=[base, visible]</c>
    ///         when the user PICKS UP the artifact (visibility marker).
    ///         Stays at that state through challenge completion.</item>
    ///   <item>FAR tracker (key = <c>adjacent_twin.key - 1</c>, lives
    ///         far away in the list — typically idx 3600-3900 range):
    ///         exists only after artifact pickup. Starts as
    ///         <c>state=2, _branchedTime=present, _usedTagList=[base]</c>;
    ///         on completion the engine flips it to
    ///         <c>state=5 + _completedTime + _usedTagList=[base, visible]</c>.</item>
    ///   <item>NEW <c>MissionStateData</c> with <c>_key = X_2 sub-mission
    ///         catalog key</c> ("Use the sealed Abyss artifact"
    ///         follow-up): inserted at end of <c>_missionStateList</c>
    ///         on engine completion, shape mirrors a fresh FAR-tracker
    ///         template (state=2, branched=now, tags=[base]).</item>
    /// </list>
    /// <para>
    /// <b>Pattern B v1 gate</b>: only enable when the adjacent twin is
    /// in "visible" state (state=5 + _completedTime + tags ≥ 2 items).
    /// That requires the user to have already picked up the reward
    /// artifact in-game — engine-discovery has happened and we just
    /// need to mark progression complete. AND the FAR tracker must
    /// exist (catches edge cases where twin is at state=5 but FAR
    /// wasn't created).
    /// </para>
    /// </remarks>
    internal readonly record struct CurrentChallengeContext(
        uint CatalogKey,
        string InternalName,
        int MissionTopBlockIdx,
        // Path from QuestSaveData top-block to the catalog
        // MissionStateData (one step: list_field_idx + catalog_element_idx).
        int MissionListFieldIdx,
        int CatalogElementIdx,
        // Adjacent twin — only used for visibility validation in the gate.
        uint TwinKey,
        // FAR tracker (engine's progression target).
        int FarElementIdx,
        int FarStateFieldIdx,
        int FarCompletedTimeFieldIdx,
        bool FarCompletedTimeAlreadyPresent,
        int FarUsedTagListFieldIdx,
        IReadOnlyList<uint> FarUsedTagList,
        int FarBranchedTimeFieldIdx,
        // X_2 follow-up sub-mission catalog key + whether it already
        // exists in the list (skip the insert in that case).
        uint FollowUpKey,
        string FollowUpInternalName,
        bool FollowUpAlreadyExists,
        // Total element count so we can address the "insert at end"
        // position without re-fetching after the FAR clone.
        int MissionStateListCount);
}
