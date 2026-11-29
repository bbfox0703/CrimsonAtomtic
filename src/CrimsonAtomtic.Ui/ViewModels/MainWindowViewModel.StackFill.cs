using CommunityToolkit.Mvvm.Input;
using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;

namespace CrimsonAtomtic.Ui.ViewModels;

/// <summary>
/// Filling stacks to their maximum: one row, one container, or every
/// inventory.
/// </summary>
public sealed partial class MainWindowViewModel
{
    /// <summary>
    /// Fill <c>_stackCount</c> to <c>max_stack_count</c> for either a
    /// single ItemSaveData row or every item inside a container row.
    /// Confirmation is mandatory: even single-item fills mutate the
    /// save and the user explicitly asked for a Yes/No gate. Items
    /// already at max are skipped (no-op write).
    /// </summary>
    [RelayCommand]
    private async Task BulkFillItemListMaxStackAsync(ElementRowViewModel? row)
    {
        using var writeGate = await WriteGate.EnterAsync().ConfigureAwait(true);
        BulkOpStatus = null;
        if (row is null
            || !row.IsBulkFillCandidate
            || _loadedPath is null
            || SelectedBlock is not { } topBlock
            || _navStack.Count == 0
            || _navStack.Peek() is not ElementsFrame parent)
        {
            return;
        }

        // Find this row's element index inside the parent ElementsFrame.
        // We need it to build the path step that descends into THIS
        // row (vs whichever other one is also in the picker).
        var elementIdx = -1;
        for (var i = 0; i < parent.Elements.Count; i++)
        {
            if (ReferenceEquals(parent.Elements[i], row.Block))
            {
                elementIdx = i;
                break;
            }
        }
        if (elementIdx < 0)
        {
            return;
        }

        var rowPath = ExtendPath(parent.PathToList,
                                  new PathStep(parent.ListFieldIndex, (uint)elementIdx));

        // Single-item vs container case. The single case is just the
        // container case applied to a one-element synthetic "list"
        // containing the row itself, so we route through the same
        // candidate collector.
        List<StackFillCandidate> candidates;
        if (row.IsSingleFillCandidate)
        {
            // Single-item "Fill stack" is a deliberate one-row gesture —
            // fill to the true max, uncapped (capLarge: false).
            candidates = new List<StackFillCandidate>(1);
            if (TryBuildSingleCandidate(row.Block, rowPath, capLarge: false, out var c))
            {
                candidates.Add(c);
            }
        }
        else
        {
            // Per-container "Fill stacks" is a bulk path — cap huge-cap
            // items at BulkFillCap (capLarge: true).
            candidates = CollectStackFillCandidates(row.Block, rowPath, capLarge: true);
        }

        if (candidates.Count == 0)
        {
            BulkOpStatus = UiText.Get("FillNothing", "Nothing to fill — already at target, or no max_stack data.");
            return;
        }

        // Confirm only for the batch (container) case. Single-item
        // fills go straight through — the user explicitly asked to
        // skip the modal for one-row clicks since it's the same gesture
        // as clicking Set-to-max in the edit panel.
        if (row.IsContainerFillCandidate)
        {
            var scannedAt = loader.GetMutationVersion();
            if (ConfirmRequested is not { } ask)
            {
                return;
            }
            var msg = UiText.Format("FillConfirmBody",
                "Set _stackCount for {0} item(s) in this container?\n\n"
                + "Items with max_stack_count > 100 fill to max (capped at 9,999,999 — "
                + "huge-cap items like currency stop there; stacks already larger are left alone).\n"
                + "Items with max_stack_count ≤ 100 round up to the next full stack "
                + "(e.g. count 120, max 50 → 150). Items already at a stack-boundary are skipped.\n\n"
                + "Tip: the single-item \"Fill stack\" button fills to the true max, uncapped.\n\n"
                + "Reversible by reloading the save without writing.",
                candidates.Count);
            var ok = await ask(UiText.Get("FillConfirmTitle", "Fill stacks?"), msg);
            if (!ok)
            {
                BulkOpStatus = UiText.Get("FillCancelled", "Fill cancelled.");
                return;
            }
            if (loader.GetMutationVersion() != scannedAt)
            {
                BulkOpStatus = UiText.Get("FillStale",
                    "The save changed while the confirmation was open, so nothing was filled. Run Fill again.");
                RefreshSelectedBlockSilently();
                return;
            }
        }

        BulkOpStatus = UiText.Format("FillProgress", "Filling {0} stack(s)…", candidates.Count);
        var blockIdx = topBlock.Index;

        // One batch FFI call: the Rust side validates every op first
        // (all-or-nothing), patches them all in input order, then
        // re-decodes once at the end, instead of N single-op
        // SetScalarField calls (one full re-decode per mutation, ~5 s for
        // the 168-op container path); the batch
        // amortises to O(N + block_count). Still on Task.Run to
        // keep the UI thread free during the FFI call.
        var ops = new List<ScalarBatchOp>(candidates.Count);
        foreach (var c in candidates)
        {
            ops.Add(new ScalarBatchOp(blockIdx, c.Path, c.FieldIndex, c.Bytes));
        }

        var (applied, firstError) = await Task.Run<(int, CrimsonSaveException?)>(() =>
        {
            try
            {
                loader.SetScalarFieldsBatch(ops);
                return (ops.Count, null);
            }
            catch (CrimsonSaveException ex)
            {
                // Atomicity contract: on failure no op was applied,
                // so the count reported back is 0 — surfacing the
                // batch's all-or-nothing semantics in the status
                // text the user sees.
                return (0, ex);
            }
        });

        // Refresh nav stack so the picker's KeyText / ResolvedName
        // and the field-detail view (if open) reflect the new state.
        try
        {
            var freshTop = loader.LoadBlockDetails(_loadedPath, blockIdx);
            RefreshNavStack(freshTop);
            RebuildFromTop();
        }
        catch (CrimsonSaveException)
        {
            // Stale view is better than a crash — the next nav will
            // re-fetch cleanly.
        }

        if (applied > 0)
        {
            IsDirty = true;
            Journal.Log(UiText.Get("JournalCatBulkFill", "Bulk fill"),
                row.IsSingleFillCandidate
                    ? UiText.Format("JournalFillOne", "Filled stack of {0}", row.ResolvedName)
                    : UiText.Format("JournalFillMany", "Filled {0} stack(s) in {1}", applied, row.ResolvedName));
            OnPropertyChanged(nameof(WindowTitle));
        }
        BulkOpStatus = firstError is null
            ? UiText.Format("FillDone", "Filled {0} stack(s).", applied)
            : UiText.Format("FillFailed", "Failed after {0}/{1}: {2}", applied, candidates.Count, ErrorText.Of(firstError));
    }

    /// <summary>
    /// One scalar mutation to apply: the descent path from the top
    /// block to the leaf block, the leaf field's index inside that
    /// block, and the encoded bytes to write.
    /// </summary>
    private readonly record struct StackFillCandidate(
        PathStep[] Path,
        int FieldIndex,
        byte[] Bytes);

    /// <summary>
    /// Walk every <c>ObjectList</c> field on <paramref name="container"/>
    /// (the row's InventoryElementSaveData-shaped block); for each
    /// sub-element with both an ItemKey peer and a <c>_stackCount</c>
    /// scalar, look up the iteminfo max_stack_count and produce a
    /// candidate edit. Items already at-or-above max are skipped (no
    /// point round-tripping a no-op through SetScalarField).
    /// </summary>
    private List<StackFillCandidate> CollectStackFillCandidates(
        BlockDetails container,
        IReadOnlyList<PathStep> parentPath,
        bool capLarge)
    {
        var list = new List<StackFillCandidate>();
        foreach (var listField in container.Fields)
        {
            if (listField.Elements is not { Count: > 0 } items)
            {
                continue;
            }
            for (var itemIdx = 0; itemIdx < items.Count; itemIdx++)
            {
                var itemPath = ExtendPath(parentPath,
                                          new PathStep((uint)listField.FieldIndex, (uint)itemIdx));
                if (TryBuildSingleCandidate(items[itemIdx], itemPath, capLarge, out var candidate))
                {
                    list.Add(candidate);
                }
            }
        }
        return list;
    }

    /// <summary>
    /// Build a single fill-to-max candidate from one ItemSaveData-
    /// shaped block reachable at <paramref name="itemPath"/>. Returns
    /// <c>false</c> when the block doesn't carry both <c>ItemKey</c>
    /// and <c>_stackCount</c>, when iteminfo has no max-stack entry
    /// for the key, when the current value already meets-or-exceeds
    /// max (no-op skip), or when byte encoding fails.
    /// </summary>
    private bool TryBuildSingleCandidate(
        BlockDetails item,
        IReadOnlyList<PathStep> itemPath,
        bool capLarge,
        out StackFillCandidate candidate)
    {
        candidate = default;

        // Locate _itemKey + _stackCount on this element.
        DecodedFieldRow? itemKeyField = null;
        DecodedFieldRow? stackField = null;
        foreach (var inner in item.Fields)
        {
            if (itemKeyField is null
                && inner.TypeName == "ItemKey"
                && (inner.Kind == "fixed_prefix" || inner.Kind == "fixed_suffix"))
            {
                itemKeyField = inner;
            }
            else if (stackField is null
                     && inner.Name == SaveSchemaNames.StackCount
                     && (inner.Kind == "fixed_prefix" || inner.Kind == "fixed_suffix"))
            {
                stackField = inner;
            }
        }
        if (itemKeyField is null || stackField is null)
        {
            return false;
        }

        if (!ScalarFieldEditing.TryParse(itemKeyField.Value, out var ikRaw, out var ikTag)
            || ikTag != "u32"
            || !uint.TryParse(ikRaw, System.Globalization.NumberStyles.Integer,
                              System.Globalization.CultureInfo.InvariantCulture,
                              out var itemKey))
        {
            return false;
        }
        var maxStack = localization.GetItemMaxStackCount(itemKey);
        if (maxStack is not { } maxVal || maxVal == 0)
        {
            return false;
        }

        // Parse the current count. We need it for the target calculation
        // (and to skip no-op writes).
        if (!ScalarFieldEditing.TryParse(stackField.Value, out var scRaw, out var scTag)
            || !ulong.TryParse(scRaw, System.Globalization.NumberStyles.Integer,
                               System.Globalization.CultureInfo.InvariantCulture,
                               out var current))
        {
            return false;
        }
        var capAtMax = localization.LookupItemInfoSummary(itemKey) is { } summary
                       && (summary.Flags & ItemInfoFlags.ApplyMaxStackCap) != 0;
        if (!TryComputeTargetStack(current, maxVal, capLarge, capAtMax, out var target))
        {
            return false;
        }

        // Encode target as bytes. ScalarFieldEditing.TryEncode is the
        // single source of truth for type-tag → bytes; reuse it here
        // so a future tweak (e.g. endianness or precision) doesn't
        // need to be mirrored in two places.
        if (!ScalarFieldEditing.TryEncode(
                scTag ?? string.Empty,
                target.ToString(System.Globalization.CultureInfo.InvariantCulture),
                out var bytes,
                out _))
        {
            return false;
        }

        candidate = new StackFillCandidate(
            itemPath is PathStep[] arr ? arr : itemPath.ToArray(),
            stackField.FieldIndex,
            bytes);
        return true;
    }

    /// <summary>
    /// Upper bound the *bulk* fill paths (Fill ALL stacks, per-container
    /// Fill stacks) clamp huge-cap items to. Large-cap items (currency,
    /// contributions, etc.) have <c>max_stack_count</c> in the tens of
    /// millions; blasting them to the true max produces absurd piles, so
    /// when <c>capLarge</c> is set we cap at this value (and leave stacks
    /// that are already bigger untouched). The deliberate single-item
    /// "Fill stack" button and the edit-panel "Set to Max" stay uncapped
    /// (they pass <c>capLarge: false</c> / don't route through here).
    /// </summary>
    private const ulong BulkFillCap = 9_999_999UL;

    /// <summary>
    /// Decide what value to write for a fill-to-max operation given
    /// the current count and the iteminfo max_stack_count. Returns
    /// false (skip the write) when the target would equal the current
    /// value or when the inputs are invalid.
    /// <para>
    /// Two regimes, based on whether max_stack_count is "small" (≤100,
    /// the threshold where partial-stack accumulation matters) or
    /// "large" (currency, contributions, etc. — fill to max and move on):
    /// </para>
    /// <list type="bullet">
    ///   <item><b>max &gt; 100</b>: target = max. Skip when current ≥ max.</item>
    ///   <item><b>max ≤ 100</b>:
    ///     <list type="bullet">
    ///       <item>current &lt; max → target = max (top up a partial single stack).</item>
    ///       <item>current is an integer multiple of max → skip (already a clean N-stack pile).</item>
    ///       <item>current &gt; max with remainder &gt; 0 → round up to the next multiple.
    ///         Example: max=50, current=120 → 120 mod 50 = 20, target = 150.</item>
    ///     </list>
    ///   </item>
    /// </list>
    /// <para>
    /// When <paramref name="capLarge"/> is set (the bulk paths), the
    /// computed target is clamped to <see cref="BulkFillCap"/>: stacks
    /// already above the cap are left alone (return false) and any target
    /// that would exceed the cap is pulled down to it. The ≤100 round-up
    /// branch never reaches the cap, so the clamp only affects large-cap
    /// items.
    /// </para>
    /// </summary>
    internal static bool TryComputeTargetStack(ulong current, ulong max, bool capLarge, out ulong target)
        => TryComputeTargetStack(current, max, capLarge, capAtMax: false, out target);

    /// <summary>
    /// <see cref="TryComputeTargetStack(ulong, ulong, bool, out ulong)"/>, and
    /// with <paramref name="capAtMax"/> (iteminfo's <c>ApplyMaxStackCap</c>,
    /// which makes the game clamp the count to <c>max_stack_count</c>) never
    /// above <paramref name="max"/>: such a stack is filled to max, not
    /// rounded up to a multiple of it.
    /// </summary>
    internal static bool TryComputeTargetStack(ulong current, ulong max, bool capLarge, bool capAtMax, out ulong target)
    {
        target = 0;
        if (max == 0)
        {
            return false;
        }
        if (capAtMax && current >= max)
        {
            return false;
        }
        // Bulk paths leave anything already above the cap untouched — we
        // never want to *reduce* a stack the user (or a prior uncapped
        // fill) deliberately pushed higher.
        if (capLarge && current > BulkFillCap)
        {
            return false;
        }
        // Threshold sourced from the user's domain note: items with
        // max_stack_count ≤ 100 (most regular items: arrows, herbs,
        // ores) benefit from partial-stack round-up. Items with bigger
        // caps (Camp Funds 6+ digits, contributions at 100k, etc.) just
        // want "fill to max".
        const ulong SmallStackThreshold = 100UL;

        if (max > SmallStackThreshold)
        {
            if (current >= max)
            {
                return false;
            }
            target = max;
        }
        else if (current < max)
        {
            // max ≤ 100, partial single stack → top up to max.
            target = max;
        }
        else
        {
            var remainder = current % max;
            if (remainder == 0)
            {
                return false;
            }
            // Round current up to the next multiple of max. The add is
            // safe against overflow at this scale (max ≤ 100, current is
            // a u64 game count — sum stays well below u64::MAX).
            target = current + (max - remainder);
        }

        if (capLarge && target > BulkFillCap)
        {
            target = BulkFillCap;
        }
        // After clamping, a no-op (or backwards) write is a skip.
        if (target <= current)
        {
            return false;
        }
        return true;
    }

    /// <summary>
    /// Tools menu: walk every <c>InventorySaveData</c> block in the save
    /// and fill <c>_stackCount</c> to max for every <c>ItemSaveData</c>
    /// reachable through <c>_inventorylist[N]._itemList[M]</c>. One
    /// confirm gates the whole sweep — unlike the per-row "Fill stack(s)"
    /// button, the user doesn't have to drill into each container first.
    /// </summary>
    /// <remarks>
    /// Implemented as a single
    /// <see cref="ISaveLoader.SetScalarFieldsBatch"/> spanning every
    /// matched item. Per-item target rules are the same as the per-row
    /// path (see <see cref="TryComputeTargetStack"/>): items with
    /// <c>max_stack_count &gt; 100</c> fill to max; items with
    /// <c>max_stack_count ≤ 100</c> round up to the next full stack.
    /// Items already at-target are skipped (no-op), so re-running is
    /// idempotent.
    /// </remarks>
    [RelayCommand(CanExecute = nameof(HasSave))]
    private async Task FillAllStacksAcrossInventoriesAsync()
    {
        using var writeGate = await WriteGate.EnterAsync().ConfigureAwait(true);
        BulkOpStatus = null;
        if (_loadedPath is null || Summary is not { Blocks: { } blocks })
        {
            return;
        }
        if (ConfirmRequested is not { } ask)
        {
            return;
        }

        // Phase 1: walk every InventorySaveData block, collect every
        // (item, target stackCount) pair. Heavy reads → Task.Run keeps
        // the UI responsive even on 1112-block saves.
        BulkOpStatus = UiText.Get("ScanningInventories", "Scanning inventories…");
        var savePath = _loadedPath;
        var scannedAt = loader.GetMutationVersion();
        var unreadable = 0;
        var (allOps, containerCount) = await Task.Run(() =>
        {
            var ops = new List<ScalarBatchOp>();
            var seenContainers = 0;
            foreach (var b in blocks)
            {
                if (!string.Equals(b.ClassName, SaveSchemaNames.InventorySaveData, StringComparison.Ordinal))
                {
                    continue;
                }
                BlockDetails top;
                try
                {
                    top = loader.LoadBlockDetails(savePath, b.Index);
                }
                catch (CrimsonSaveException)
                {
                    unreadable++;
                    continue;
                }
                for (var f = 0; f < top.Fields.Count; f++)
                {
                    var listField = top.Fields[f];
                    if (!string.Equals(listField.Name, SaveSchemaNames.InventoryList, StringComparison.Ordinal)
                        || listField.Elements is not { Count: > 0 } bags)
                    {
                        continue;
                    }
                    for (var bagIdx = 0; bagIdx < bags.Count; bagIdx++)
                    {
                        seenContainers++;
                        var bag = bags[bagIdx];
                        for (var g = 0; g < bag.Fields.Count; g++)
                        {
                            var itemListField = bag.Fields[g];
                            if (!string.Equals(itemListField.Name, SaveSchemaNames.ItemList, StringComparison.Ordinal)
                                || itemListField.Elements is not { Count: > 0 } items)
                            {
                                continue;
                            }
                            for (var itemIdx = 0; itemIdx < items.Count; itemIdx++)
                            {
                                var itemPath = new[]
                                {
                                    new PathStep((uint)f, (uint)bagIdx),
                                    new PathStep((uint)g, (uint)itemIdx),
                                };
                                // Fill ALL is a bulk path — cap huge-cap
                                // items at BulkFillCap (capLarge: true).
                                if (TryBuildSingleCandidate(items[itemIdx], itemPath, capLarge: true, out var c))
                                {
                                    ops.Add(new ScalarBatchOp(b.Index, c.Path, c.FieldIndex, c.Bytes));
                                }
                            }
                        }
                    }
                }
            }
            return (ops, seenContainers);
        });

        if (allOps.Count == 0)
        {
            BulkOpStatus = UiText.Format("FillAllNothing",
                "Nothing to fill — every stack across {0} container(s) is already at target.", containerCount);
            return;
        }

        var msg = UiText.Format("FillAllConfirmBody",
            "Fill _stackCount to max for {0} item(s) across {1} container(s) (every InventorySaveData block)?\n\n"
            + "Items with max_stack_count > 100 fill to max (capped at 9,999,999 — "
            + "huge-cap items like currency stop there; stacks already larger are left alone).\n"
            + "Items with max_stack_count ≤ 100 round up to the next full stack "
            + "(e.g. count 120, max 50 → 150). Items already at a stack-boundary are skipped.\n\n"
            + "Tip: the single-item \"Fill stack\" button fills to the true max, uncapped.\n\n"
            + "Reversible by reloading the save without writing.",
            allOps.Count, containerCount);
        var ok = await ask(UiText.Get("FillAllConfirmTitle", "Fill ALL stacks across every inventory?"), msg);
        if (!ok)
        {
            BulkOpStatus = UiText.Get("FillCancelled", "Fill cancelled.");
            return;
        }
        if (loader.GetMutationVersion() != scannedAt)
        {
            BulkOpStatus = UiText.Get("FillStale",
                "The save changed while the confirmation was open, so nothing was filled. Run Fill again.");
            return;
        }

        BulkOpStatus = UiText.Format("FillAllProgress",
            "Filling {0} stack(s) across {1} container(s)…", allOps.Count, containerCount);
        var (applied, firstError) = await Task.Run<(int, CrimsonSaveException?)>(() =>
        {
            try
            {
                loader.SetScalarFieldsBatch(allOps);
                return (allOps.Count, null);
            }
            catch (CrimsonSaveException ex)
            {
                return (0, ex);
            }
        });

        // If the user happens to have a block on top of the nav stack,
        // refresh it so any displayed _stackCount values update in place.
        RefreshSelectedBlockSilently();

        if (applied > 0)
        {
            IsDirty = true;
            Journal.Log(UiText.Get("JournalCatBulkFill", "Bulk fill"),
                UiText.Format("JournalFillAll",
                    "Filled {0} stack(s) across {1} container(s) (all inventories)", applied, containerCount));
            OnPropertyChanged(nameof(WindowTitle));
        }
        BulkOpStatus = firstError is null
            ? UiText.Format("FillAllDone", "Filled {0} stack(s) across {1} container(s).", applied, containerCount)
              + (unreadable > 0
                  ? UiText.Format("ScanSkippedBlocks", " ({0} block(s) could not be read and were left out.)", unreadable)
                  : string.Empty)
            : UiText.Format("FillFailed", "Failed after {0}/{1}: {2}", applied, allOps.Count, ErrorText.Of(firstError));
    }
}
