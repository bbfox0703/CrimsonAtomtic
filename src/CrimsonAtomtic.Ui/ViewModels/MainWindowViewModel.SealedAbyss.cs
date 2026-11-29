using CommunityToolkit.Mvvm.Input;
using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.Ui.Services;

namespace CrimsonAtomtic.Ui.ViewModels;

/// <summary>
/// Sealed Abyss Artifact challenges: which are completable, and the
/// Pattern B writes that complete one or all of them.
/// </summary>
public sealed partial class MainWindowViewModel
{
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
            return $"{prefix} {skipReason ?? UiText.Get("UnknownReason", "(unknown reason)")}";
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
        BulkOpStatus = null;
        var readAt = CurrentMutationVersion();
        if (!TryReadCurrentChallengeContext(out var ctx, out _)
            || ConfirmRequested is not { } ask
            || SealedAbyss() is not { } service)
        {
            return;
        }

        var farTagsAfter = SealedAbyssService.MergeTags(ctx.FarUsedTagList, SealedAbyssService.VisibleTagHash).Length;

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

        // The question left the other windows usable, and the context holds
        // element indices: after another write they may not be this challenge.
        using var writeGate = await WriteGate.EnterAsync().ConfigureAwait(true);
        if (CurrentMutationVersion() != readAt)
        {
            BulkOpStatus = UiText.Get("SaveChangedMeanwhile",
                "The save was changed in another window meanwhile. Nothing was written; try again.");
            NotifyMarkChallengeStateChanged();
            return;
        }

        BulkOpStatus = UiText.Get("MarkApplying", "Applying Pattern B v1 (FAR tracker + X_2 sub-mission)…");
        // Compute timestamp watermark — engine-natural completions
        // always sort after older ones.
        if (await Task.Run(service.MaxCompletedTime) is not { } maxCt)
        {
            BulkOpStatus = UiText.Get("MarkFailedWatermark",
                "Mark failed: a quest block could not be read, so the completion time cannot be placed after the existing ones.");
            return;
        }
        var newCt = maxCt == 0UL ? 1UL : maxCt + 1UL;
        var newElementIdx = ctx.MissionStateListCount; // append index (= old count)

        var lookup = service.TryReadFarKeyFieldIdx(ctx);
        if (lookup.Error is { } lookupErr)
        {
            BulkOpStatus = UiText.Format("MarkFailedReadFar",
                "Mark failed (could not re-read FAR tracker): {0}", ErrorText.Of(lookupErr));
            return;
        }
        if (lookup.FarKeyFieldIdx < 0)
        {
            BulkOpStatus = UiText.Get("MarkFailedNoKey",
                "Mark failed: FAR tracker lacks a _key field — recipe can't continue.");
            return;
        }

        var error = await Task.Run(() => service.Complete(ctx, newCt, lookup.FarKeyFieldIdx));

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
                "Mark failed: {0}. Nothing was changed.",
                ErrorText.Of(error));
        }
        NotifyMarkChallengeStateChanged();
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
    internal SealedAbyssService.BulkSaPreview ScanSealedArtifactCandidates(bool includeNonSealedArtifact = false)
    {
        if (_loadedPath is null
            || Summary is not { Blocks: { } blocks }
            || localization.ItemCount == 0)
        {
            return new SealedAbyssService.BulkSaPreview(
                0, Array.Empty<SealedAbyssService.CurrentChallengeContext>(), 0, 0, 0, 0,
                Array.Empty<(uint, string?, string)>());
        }
        return new SealedAbyssService(loader, localization, _loadedPath, blocks).Scan(includeNonSealedArtifact);
    }

    /// <summary>
    /// Apply Pattern B v1 to the given Sealed Abyss challenge contexts
    /// (the checked rows from the preview dialog), with progress, journal and
    /// status. Returns (applied, firstError, firstErrorKey).
    /// </summary>
    internal async Task<(int Applied, CrimsonSaveException? Err, uint ErrKey)>
        ApplySealedArtifactChallengesAsync(IReadOnlyList<SealedAbyssService.CurrentChallengeContext> contexts)
    {
        using var writeGate = await WriteGate.EnterAsync().ConfigureAwait(true);
        if (SealedAbyss() is not { } service || contexts.Count == 0)
        {
            return (0, null, 0u);
        }

        // Ticks go back to the UI thread so the status footer moves during
        // the sweep.
        var totalCandidates = contexts.Count;
        BulkOpStatus = UiText.Format("BulkMarkProgress", "Applying Pattern B v1: {0} / {1}…", 0, totalCandidates);
        if (await Task.Run(service.MaxCompletedTime) is not { } baseCt)
        {
            BulkOpStatus = UiText.Get("MarkFailedWatermark",
                "Mark failed: a quest block could not be read, so the completion time cannot be placed after the existing ones.");
            return (0, new CrimsonSaveException(CrimsonErrorCode.BodyParse, BulkOpStatus), 0u);
        }
        var newCt = baseCt == 0UL ? 1UL : baseCt + 1UL;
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
        var (applied, firstError, firstErrorKey) =
            await Task.Run(() => service.CompleteAll(contexts, newCt, progress));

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
                firstErrorKey, applied, contexts.Count, ErrorText.Of(firstError));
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

    /// <summary>The challenge service over the loaded save, or null without one.</summary>
    private SealedAbyssService? SealedAbyss() =>
        _loadedPath is { } path && Summary is { Blocks: { } blocks }
            ? new SealedAbyssService(loader, localization, path, blocks)
            : null;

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
        out SealedAbyssService.CurrentChallengeContext ctx, out string? skipReason)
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
        if (SealedAbyss() is not { } service)
        {
            skipReason = "no save loaded";
            return false;
        }
        return service.TryBuildContext(
            topBlock.Index, (int)pathStep.FieldIndex, (int)pathStep.ElementIndex,
            out ctx, out skipReason);
    }
}
