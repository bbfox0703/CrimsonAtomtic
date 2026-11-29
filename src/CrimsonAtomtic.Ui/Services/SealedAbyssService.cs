using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;

namespace CrimsonAtomtic.Ui.Services;

/// <summary>
/// Sealed Abyss Artifact challenges: which of them a save has ready to
/// complete, and the writes that complete them (Pattern B v1, described at
/// <see cref="ViewModels.MainWindowViewModel.MarkCurrentChallengeCompleteCommand"/>).
/// Synchronous; callers run it off the UI thread.
/// </summary>
internal sealed class SealedAbyssService(
    ISaveLoader loader, LocalizationProvider localization, string savePath, IReadOnlyList<BlockSummary> blocks)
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
    public const uint VisibleTagHash = 3938836851u;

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
    public static uint[] MergeTags(IReadOnlyList<uint> existing, params uint[] addTags)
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
    /// Pre-flight scan for the bulk SA challenge sweep: enumerate
    /// every SA artifact iteminfo carries, map each to its catalog
    /// mission key via
    /// <see cref="LocalizationProvider.GetItemLookDetailMissionInfo"/>,
    /// then walk every <c>QuestSaveData._missionStateList</c> looking
    /// for catalog rows that match. For each match, try to build a
    /// Pattern B v1 context via
    /// <see cref="TryBuildContext"/>; counters
    /// track why each row was skipped so the confirm dialog can show
    /// the breakdown.
    /// </summary>
    public BulkSaPreview Scan(bool includeNonSealedArtifact = false)
    {
        // 1. Enumerate every Sealed Abyss Artifact item key from
        //    iteminfo and map each to its challenge mission key via the
        //    forward look_detail_mission_info lookup. Whether the player
        //    holds the artifact is deliberately not checked: the
        //    eligibility signal is the FAR tracker in the save, created on
        //    first pickup and kept after the item is consumed or dropped,
        //    so TryBuildContext gates on the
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
        // TryBuildContext rejected.
        var skipDetails = new List<(uint Key, string? Name, string Reason)>();
        foreach (var b in blocks)
        {
            if (!string.Equals(b.ClassName, SaveSchemaNames.QuestSaveData, StringComparison.Ordinal))
            {
                continue;
            }
            BlockDetails top;
            try { top = loader.LoadBlockDetails(savePath, b.Index); }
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
                    if (!TryBuildContext(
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
                            skipReason ?? UiText.Get("UnknownReason", "(unknown reason)")));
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
    /// Find the largest <c>_completedTime</c> present across every
    /// <c>MissionStateData</c> entry in the loaded save. Used by the
    /// Pattern B v1 recipe to stamp the FAR tracker with a value that
    /// sorts after every prior engine-natural completion.
    /// </summary>
    public ulong? MaxCompletedTime()
    {
        ulong max = 0;
        foreach (var b in blocks)
        {
            if (!string.Equals(b.ClassName, SaveSchemaNames.QuestSaveData, StringComparison.Ordinal))
            {
                continue;
            }
            BlockDetails top;
            try { top = loader.LoadBlockDetails(savePath, b.Index); }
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

    private static string NotPickedUp() =>
        UiText.Get("ChallengeNotPickedUp", "its artifact has not been picked up in-game yet");

    // The detail names save fields, for a report rather than for the player.
    private static string Unexpected(string detail) =>
        UiText.Format("ChallengeUnexpectedData", "unexpected save data ({0})", detail);

    /// <summary>
    /// Everything Pattern B v1 needs to complete the challenge whose catalog
    /// row is addressed by (topBlockIdx, listFieldIdx, catalogElementIdx).
    /// </summary>
    /// <param name="skipReason">
    /// When the method returns false, set to a human-readable reason
    /// explaining which gate failed (X_2 follow-up lookup failed, FAR
    /// tracker missing, etc.). Bulk sweep surfaces these in the
    /// confirm dialog so the user can see which challenges were
    /// skipped and why. Null when the method returns true.
    /// </param>
    public bool TryBuildContext(
        int topBlockIdx,
        int listFieldIdx,
        int catalogElementIdx,
        out CurrentChallengeContext ctx,
        out string? skipReason)
        => TryBuildContext(topBlockIdx, listFieldIdx, catalogElementIdx,
            out ctx, out skipReason, out _);

    /// <summary>
    /// <see cref="TryBuildContext(int, int, int, out CurrentChallengeContext, out string?)"/>,
    /// and <paramref name="notPickedUp"/> is true when the challenge is
    /// skipped because the artifact has not been picked up in-game yet (no
    /// FAR tracker, or a twin row the pickup has not finished).
    /// </summary>
    public bool TryBuildContext(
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
        BlockDetails parentTop;
        try
        {
            parentTop = loader.LoadBlockDetails(savePath, topBlockIdx);
        }
        catch (CrimsonSaveException ex)
        {
            skipReason = Unexpected($"LoadBlockDetails failed: {ErrorText.Of(ex)}");
            return false;
        }
        if (listFieldIdx < 0 || listFieldIdx >= parentTop.Fields.Count)
        { skipReason = Unexpected("listFieldIdx out of range"); return false; }
        var listField = parentTop.Fields[listFieldIdx];
        var siblings = listField.Elements;
        if (siblings is null || catalogElementIdx < 0 || catalogElementIdx >= siblings.Count)
        { skipReason = Unexpected("catalogElementIdx out of range"); return false; }
        var catalogRow = siblings[catalogElementIdx];
        if (!string.Equals(catalogRow.ClassName, SaveSchemaNames.MissionStateData, StringComparison.Ordinal))
        { skipReason = Unexpected($"unexpected class '{catalogRow.ClassName}'"); return false; }
        DecodedFieldRow? keyFld = null, stateFld = null;
        foreach (var f in catalogRow.Fields)
        {
            if (keyFld is null && f.Name == SaveSchemaNames.Key) keyFld = f;
            else if (stateFld is null && f.Name == SaveSchemaNames.State) stateFld = f;
        }
        if (keyFld is null || stateFld is null)
        { skipReason = Unexpected("catalog row missing _key or _state field"); return false; }
        if (!SaveFieldValues.TryParseUInt(keyFld.Value, out var keyU64)
            || keyU64 == 0
            || keyU64 > uint.MaxValue
            || !SaveFieldValues.TryParseUInt(stateFld.Value, out var stateU64))
        { skipReason = Unexpected("catalog _key/_state could not be parsed"); return false; }
        // Catalog-only: negative-encoded engine-internal keys (0xFFFFxxxx) are
        // out of scope.
        if (keyU64 >= 0xFFFF0000UL)
        { skipReason = Unexpected("catalog _key is negative-encoded (sub-step row, not a top-level catalog)"); return false; }
        if (stateU64 == 5UL)
        { skipReason = UiText.Get("ChallengeAlreadyComplete", "already complete"); return false; }
        var name = localization.MissionInfoStringKey((uint)keyU64);
        // The recipe computes the X_2 follow-up sub-mission key from
        // `name + "_2"`, so we need a name.
        if (name is null)
        { skipReason = Unexpected($"missioninfo bridge has no internal name for key {keyU64}"); return false; }

        // 1. Adjacent twin
        var twinElementIdx = catalogElementIdx + 1;
        if (twinElementIdx >= siblings.Count)
        { skipReason = Unexpected("no adjacent row (catalog is the last element)"); return false; }
        var twin = siblings[twinElementIdx];
        if (!string.Equals(twin.ClassName, SaveSchemaNames.MissionStateData, StringComparison.Ordinal))
        { skipReason = Unexpected($"adjacent row class is '{twin.ClassName}', expected MissionStateData"); return false; }
        DecodedFieldRow? twinKeyFld = null, twinStateFld = null, twinCtFld = null, twinTagsFld = null;
        foreach (var f in twin.Fields)
        {
            if (twinKeyFld is null && f.Name == SaveSchemaNames.Key) twinKeyFld = f;
            else if (twinStateFld is null && f.Name == SaveSchemaNames.State) twinStateFld = f;
            else if (twinCtFld is null && f.Name == SaveSchemaNames.CompletedTime) twinCtFld = f;
            else if (twinTagsFld is null && f.Name == SaveSchemaNames.UsedTagList) twinTagsFld = f;
        }
        if (twinKeyFld is null || twinStateFld is null || twinCtFld is null || twinTagsFld is null)
        { skipReason = Unexpected("adjacent twin missing one of (_key, _state, _completedTime, _usedTagList)"); return false; }
        if (!SaveFieldValues.TryParseUInt(twinKeyFld.Value, out var twinKeyU64)
            || twinKeyU64 < 0xFFFF0000UL
            || twinKeyU64 > uint.MaxValue)
        { skipReason = Unexpected("adjacent twin _key is not negative-encoded (not an SA-shape twin)"); return false; }
        // Visibility gate: twin must be at state=5 + _completedTime present + 2+ tags.
        // That's the engine's "user has picked up the artifact" marker —
        // without it the recipe is unsafe (likely to leave the card hidden).
        if (!SaveFieldValues.TryParseUInt(twinStateFld.Value, out var twinStateU64) || twinStateU64 != 5UL)
        { skipReason = NotPickedUp(); notPickedUp = true; return false; }
        if (!twinCtFld.Present)
        { skipReason = NotPickedUp(); notPickedUp = true; return false; }
        var twinKey = (uint)twinKeyU64;
        uint[] twinTags;
        var twinPath = new[] { new PathStep((uint)listFieldIdx, (uint)twinElementIdx) };
        try
        {
            twinTags = loader.DynamicArrayGetU32Elements(
                topBlockIdx, twinPath, twinTagsFld.FieldIndex);
        }
        catch (CrimsonSaveException ex)
        { skipReason = Unexpected($"twin _usedTagList read failed: {ErrorText.Of(ex)}"); return false; }
        if (twinTags.Length < 2)
        { skipReason = Unexpected($"twin _usedTagList only has {twinTags.Length} entries (need 2: base + visible)"); return false; }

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
            skipReason = UiText.Format("ChallengeMultiStep", "a multi-step challenge ({0}), which this recipe does not cover", followUpName);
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
        { skipReason = NotPickedUp(); notPickedUp = true; return false; }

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
        { skipReason = Unexpected("FAR tracker missing one of (_state, _completedTime, _usedTagList, _branchedTime)"); return false; }
        // Skip if FAR is already at state=5 (engine has already marked completion;
        // user just needs to claim the reward in-game to push it to catalog).
        if (SaveFieldValues.TryParseUInt(farStateFld.Value, out var farStateU64) && farStateU64 == 5UL)
        { skipReason = UiText.Get("ChallengeClaimInGame", "already completed: claim the reward in-game"); return false; }
        // FAR's _branchedTime must already be present (engine sets it on
        // artifact pickup); the cloned X_2 entry needs this field to
        // exist so we can patch its value to the new ct.
        if (!farBranchedFld.Present)
        { skipReason = Unexpected("FAR tracker _branchedTime absent (artifact pickup not recorded)"); return false; }

        var farPath = new[] { new PathStep((uint)listFieldIdx, (uint)farIdx) };
        uint[] farTags;
        try
        {
            farTags = loader.DynamicArrayGetU32Elements(
                topBlockIdx, farPath, farTagsFld.FieldIndex);
        }
        catch (CrimsonSaveException ex)
        { skipReason = Unexpected($"FAR _usedTagList read failed: {ErrorText.Of(ex)}"); return false; }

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

    /// <summary>
    /// Look up the FAR tracker's <c>_key</c> field index — needed to
    /// patch the freshly-cloned X_2 entry's key into the right shape.
    /// Returns <c>(-1, ex)</c> on FFI failure, <c>(-1, null)</c> on
    /// schema-shape failure, <c>(idx, null)</c> on success.
    /// </summary>
    public (int FarKeyFieldIdx, CrimsonSaveException? Error) TryReadFarKeyFieldIdx(
        CurrentChallengeContext ctx)
    {
        try
        {
            var top = loader.LoadBlockDetails(savePath, ctx.MissionTopBlockIdx);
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
        // Looked up before the batch: every write in it makes the next read
        // of the quest block decode the block again. A list's elements share
        // one class, so one lookup serves them all.
        var keyFields = new Dictionary<(int Block, int List), int>();
        foreach (var c in contexts)
        {
            var list = (c.MissionTopBlockIdx, c.MissionListFieldIdx);
            if (keyFields.ContainsKey(list))
            {
                continue;
            }
            var lookup = TryReadFarKeyFieldIdx(c);
            if (lookup.FarKeyFieldIdx < 0)
            {
                return (0, lookup.Error ?? new CrimsonSaveException(0,
                    $"Challenge {c.CatalogKey}: FAR tracker lacks _key field."), c.CatalogKey, false);
            }
            keyFields[list] = lookup.FarKeyFieldIdx;
        }
        var ct = startCt;
        var done = 0;
        try
        {
            loader.RunDeferred(() =>
            {
                foreach (var c in contexts)
                {
                    reporter?.Report((done, contexts.Count, c.CatalogKey));
                    var appendIdx = counts[c.MissionTopBlockIdx];
                    if (ApplyPatternBv1Writes(c, ct, appendIdx, keyFields[(c.MissionTopBlockIdx, c.MissionListFieldIdx)]) is { } err)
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
    /// Apply the Pattern B v1 mutation set for one challenge.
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

    /// <summary>Complete one challenge, or, on a failure, nothing of it.</summary>
    public CrimsonSaveException? Complete(CurrentChallengeContext ctx, ulong completedTime, int farKeyFieldIdx)
    {
        try
        {
            loader.RunDeferred(() =>
            {
                if (ApplyPatternBv1Writes(ctx, completedTime, ctx.MissionStateListCount, farKeyFieldIdx) is { } err)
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
    }

    /// <summary>
    /// Complete every challenge in one batch, stamped from
    /// <paramref name="firstTime"/> up. One that fails throws, which rolls the
    /// batch back, since the steps before the failure would otherwise commit
    /// a half-written challenge; the challenges before it are then completed
    /// again in a second batch, so each lands whole or not at all.
    /// </summary>
    public (int Applied, CrimsonSaveException? Error, uint ErrorKey) CompleteAll(
        IReadOnlyList<CurrentChallengeContext> contexts, ulong firstTime,
        IProgress<(int Done, int Total, uint CurrentKey)>? reporter)
    {
        // Each QuestSaveData block has its own list, so its own append index.
        var counts = new Dictionary<int, int>();
        foreach (var c in contexts)
        {
            counts.TryAdd(c.MissionTopBlockIdx, c.MissionStateListCount);
        }
        var first = SweepPatternB(contexts, counts, firstTime, reporter);
        if (first.Error is not { } error)
        {
            return (first.Done, null, 0u);
        }
        if (!first.ChallengeFailed || first.Done == 0)
        {
            return (0, error, first.ErrorKey);
        }
        var again = SweepPatternB(contexts.Take(first.Done).ToList(), counts, firstTime, reporter: null);
        return again.Error is null ? (first.Done, error, first.ErrorKey) : (0, again.Error, again.ErrorKey);
    }
}
