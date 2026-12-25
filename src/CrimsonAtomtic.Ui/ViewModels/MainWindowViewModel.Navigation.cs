using CommunityToolkit.Mvvm.Input;
using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;

namespace CrimsonAtomtic.Ui.ViewModels;

/// <summary>
/// The details pane: the drill-down stack, its breadcrumb and filters.
/// </summary>
public sealed partial class MainWindowViewModel
{
    /// <summary>
    /// Drill into a field's nested data. No-op when the field is a scalar
    /// (no child / empty elements list). Called from the View's button click.
    /// </summary>
    [RelayCommand]
    private void DrillIntoField(DecodedFieldRow? row)
    {
        if (row is null || _navStack.Count == 0 || _navStack.Peek() is not BlockFrame parent)
        {
            return;
        }
        // Record which row in _allFields the user drilled from, so a
        // later pop-back can restore that selection + scroll. _allFields
        // is in original field order, so IndexOf is the cheapest match.
        parent.LastDrilledIndex = FindAllFieldsIndex(row);
        if (row.Child is { } child)
        {
            // Locator descent: append (fieldIdx, 0). The C ABI ignores
            // ElementIndex on locator steps.
            var newPath = ExtendPath(parent.Path, new PathStep((uint)row.FieldIndex, 0));
            PushFrame(new BlockFrame($"{row.Name}: {child.ClassName}", child, newPath));
        }
        else if (row.Elements is { Count: > 0 } elements)
        {
            // List descent is two-stage: enter the element picker first;
            // the path step gets built when the user picks an element.
            PushFrame(new ElementsFrame(
                $"{row.Name}[{elements.Count}]",
                elements,
                parent.Path,
                (uint)row.FieldIndex));
        }
    }

    /// <summary>Drill into a specific element of an ObjectList frame.</summary>
    [RelayCommand]
    private void DrillIntoElement(BlockDetails? element)
    {
        if (element is null || _navStack.Count == 0 || _navStack.Peek() is not ElementsFrame parent)
        {
            return;
        }
        var idx = -1;
        for (var i = 0; i < parent.Elements.Count; i++)
        {
            if (ReferenceEquals(parent.Elements[i], element))
            {
                idx = i;
                break;
            }
        }
        if (idx < 0)
        {
            // Not of this list, so there is no index to address it by.
            return;
        }
        // Stash the source index on the parent ElementsFrame so a pop-back
        // can re-highlight (and scroll to) the element row the user picked.
        parent.LastDrilledIndex = idx;
        var label = $"[{idx}]: {element.ClassName}";
        // List descent: append (listFieldIdx, elementIdx).
        var newPath = ExtendPath(parent.PathToList, new PathStep(parent.ListFieldIndex, (uint)idx));
        PushFrame(new BlockFrame(label, element, newPath));
    }

    private int? FindAllFieldsIndex(DecodedFieldRow row)
    {
        for (var i = 0; i < _allFields.Count; i++)
        {
            if (ReferenceEquals(_allFields[i].Row, row))
            {
                return i;
            }
        }
        return null;
    }

    private static PathStep[] ExtendPath(IReadOnlyList<PathStep> parent, PathStep step)
    {
        var arr = new PathStep[parent.Count + 1];
        for (var i = 0; i < parent.Count; i++)
        {
            arr[i] = parent[i];
        }
        arr[^1] = step;
        return arr;
    }

    /// <summary>
    /// Pop the navigation stack back to <paramref name="depth"/> (0-based,
    /// root inclusive). Called from breadcrumb clicks; depth past the
    /// current top is a no-op.
    /// </summary>
    [RelayCommand]
    private void NavigateToDepth(int depth)
    {
        if (depth < 0 || depth >= _navStack.Count - 1)
        {
            return;
        }
        var target = depth + 1;
        while (_navStack.Count > target)
        {
            _navStack.Pop();
        }
        RebuildFromTop();
        RestoreDrillSelection();
    }

    [RelayCommand]
    private void NavigateBack()
    {
        if (_navStack.Count <= 1)
        {
            return;
        }
        _navStack.Pop();
        RebuildFromTop();
        RestoreDrillSelection();
    }

    /// <summary>
    /// After popping the stack, re-select the row the user drilled from
    /// (stashed on each frame as <see cref="NavFrame.LastDrilledIndex"/>)
    /// and ask the View to scroll it into the viewport. Bounds-checks
    /// the index — a deeper edit that shrank the list silently falls
    /// through to no selection rather than crashing.
    /// </summary>
    private void RestoreDrillSelection()
    {
        if (_navStack.Count == 0)
        {
            return;
        }
        var top = _navStack.Peek();
        if (top.LastDrilledIndex is not { } idx)
        {
            return;
        }
        switch (top)
        {
            case BlockFrame when idx >= 0 && idx < _allFields.Count:
                var fieldVm = _allFields[idx];
                SelectedField = fieldVm;
                FieldScrollRequested?.Invoke(fieldVm);
                break;
            case ElementsFrame when idx >= 0 && idx < _allElements.Count:
                var elementVm = _allElements[idx];
                SelectedElement = elementVm;
                ElementScrollRequested?.Invoke(elementVm);
                break;
        }
    }

    /// <summary>
    /// Walk a top-level <see cref="BlockDetails"/> down a descent path.
    /// Returns the deep block reached at the end, or <c>null</c> when the
    /// path is malformed (out-of-range index, scalar mid-path, etc.).
    /// </summary>
    private static BlockDetails? WalkPath(BlockDetails top, IReadOnlyList<PathStep> path)
    {
        var current = top;
        foreach (var step in path)
        {
            if ((int)step.FieldIndex >= current.Fields.Count)
            {
                return null;
            }
            var field = current.Fields[(int)step.FieldIndex];
            if (field.Child is { } child)
            {
                current = child;
            }
            else if (field.Elements is { } elements
                     && (int)step.ElementIndex < elements.Count)
            {
                current = elements[(int)step.ElementIndex];
            }
            else
            {
                return null;
            }
        }
        return current;
    }

    /// <summary>
    /// Rebuild every frame in <see cref="_navStack"/> by re-walking the
    /// stored paths against the freshly-decoded top-level block. Then
    /// stamp the top frame's data into the existing FieldRowViewModels
    /// (preserves DataGrid selection / scroll).
    /// </summary>
    /// <remarks>
    /// The stack is cut at the first frame that does not lead to what it
    /// showed. With <paramref name="elementsMayHaveMoved"/> that includes a
    /// page whose index now names another element: the user goes back to the
    /// list instead of editing the neighbour under the old page's label.
    /// </remarks>
    private void RefreshNavStack(BlockDetails freshTop, ulong builtFrom, bool elementsMayHaveMoved)
    {
        StampViewVersion(builtFrom);
        var rebuilt = new List<NavFrame>(_navStack.Count);
        NavFrame? below = null;
        foreach (var frame in _navStack.Reverse())
        {
            NavFrame? fresh = null;
            switch (frame)
            {
                case BlockFrame bf when WalkPath(freshTop, bf.Path) is { } block:
                    var moved = elementsMayHaveMoved
                        && below is ElementsFrame before && rebuilt[^1] is ElementsFrame now
                        && !IsSameElement(bf.Block, block, before.Elements.Count == now.Elements.Count);
                    fresh = moved ? null : bf with { Block = block };
                    break;
                case ElementsFrame ef when WalkPath(freshTop, ef.PathToList) is { } owner
                                           && (int)ef.ListFieldIndex < owner.Fields.Count:
                    // A list that is absent now has no elements to show, not the old ones.
                    fresh = ef with { Elements = owner.Fields[(int)ef.ListFieldIndex].Elements ?? [] };
                    break;
            }
            if (fresh is null)
            {
                break;
            }
            rebuilt.Add(fresh);
            below = frame;
        }
        _navStack.Clear();
        foreach (var f in rebuilt)
        {
            _navStack.Push(f);
        }

        // Stamp fresh field values onto the existing FieldRowViewModels so
        // the DataGrid doesn't lose scroll position / selection.
        if (_navStack.Count > 0 && _navStack.Peek() is BlockFrame top)
        {
            for (var i = 0; i < _allFields.Count && i < top.Block.Fields.Count; i++)
            {
                _allFields[i].ApplyCommittedValue(top.Block.Fields[i]);
            }
        }
        // Block-action visibility may have changed (e.g. _state on the
        // current MissionStateData was just promoted to 5).
        NotifyMarkChallengeStateChanged();
    }

    /// <summary>
    /// Whether the element now at an index is the one shown there before. In
    /// a list of the same length an element with the same key was at most
    /// edited; in another one it has to hold the same values.
    /// </summary>
    private static bool IsSameElement(BlockDetails before, BlockDetails now, bool sameLength)
    {
        if (!string.Equals(before.ClassName, now.ClassName, StringComparison.Ordinal))
        {
            return false;
        }
        return sameLength
            ? new ElementRowViewModel(before, localization: null).IdentityText
                == new ElementRowViewModel(now, localization: null).IdentityText
            : before.Fields.Select(f => (f.Name, f.Present, f.Value))
                .SequenceEqual(now.Fields.Select(f => (f.Name, f.Present, f.Value)));
    }

    /// <summary>
    /// Start the stack at a top-level block, read at version
    /// <paramref name="builtFrom"/>. Every deeper frame is a part of it.
    /// </summary>
    private void PushRootFrame(BlockDetails top, ulong builtFrom)
    {
        StampViewVersion(builtFrom);
        // Two reads of one block can both arrive; the first one's rows are
        // not as new as this stamp says.
        _navStack.Clear();
        PushFrame(new BlockFrame(top.ClassName, top, Array.Empty<PathStep>()));
    }

    private void PushFrame(NavFrame frame)
    {
        _navStack.Push(frame);
        RebuildFromTop();
    }

    private void RebuildFromTop()
    {
        // Breadcrumb: oldest → newest.
        Breadcrumb.Clear();
        var depth = 0;
        foreach (var f in _navStack.Reverse())
        {
            Breadcrumb.Add(new BreadcrumbItem(depth, f.Label));
            depth++;
        }

        _allFields.Clear();
        _allElements.Clear();
        VisibleFields.Clear();
        VisibleElements.Clear();
        SelectedField = null;
        SelectedElement = null;
        FieldsFilter = null;
        ElementsFilter = null;

        if (_navStack.Count > 0)
        {
            switch (_navStack.Peek())
            {
                case BlockFrame bf:
                    // Every scalar is editable at any depth — the path the
                    // VM tracks on the frame disambiguates which body
                    // region the FFI patches. Localization is passed
                    // through so u32 fields can pre-resolve item names.
                    var rootClass = _navStack.Last() is BlockFrame root ? root.Block.ClassName : string.Empty;
                    foreach (var field in bf.Block.Fields)
                    {
                        _allFields.Add(new FieldRowViewModel(field, bf.Path, localization,
                            FieldValueChoices.For(rootClass, bf.Block, field, localization)));
                    }
                    ApplyFieldsFilter();
                    break;
                case ElementsFrame ef:
                    foreach (var el in ef.Elements)
                    {
                        _allElements.Add(new ElementRowViewModel(el, localization));
                    }
                    ApplyElementsFilter();
                    break;
            }
        }

        NotifyNavigationChanged();
    }

    /// <summary>
    /// Recompute <see cref="VisibleBlocks"/> from <see cref="_allBlocks"/>
    /// using <see cref="BlocksFilter"/>. Matches case-insensitively
    /// against <c>ClassName</c> and the decimal <c>Index</c> string —
    /// the only two columns the user can reasonably search by (Offset
    /// and Size are byte coordinates, not human-recognisable).
    /// Preserves <see cref="SelectedBlock"/> when it survives the
    /// filter; clears it otherwise.
    /// </summary>
    private void ApplyBlocksFilter()
    {
        VisibleBlocks.Clear();
        var needle = BlocksFilter;
        if (string.IsNullOrWhiteSpace(needle))
        {
            foreach (var b in _allBlocks)
            {
                VisibleBlocks.Add(b);
            }
        }
        else
        {
            foreach (var b in _allBlocks)
            {
                if (b.ClassName.Contains(needle, StringComparison.OrdinalIgnoreCase)
                    || b.Index.ToString(System.Globalization.CultureInfo.InvariantCulture)
                        .Contains(needle, StringComparison.Ordinal))
                {
                    VisibleBlocks.Add(b);
                }
            }
        }
        // Drop the selection if the previously-selected block was
        // filtered out — leaving it set would point at a row the user
        // can't see, with the field-detail pane stuck on a stale view.
        if (SelectedBlock is { } sel && !VisibleBlocks.Contains(sel))
        {
            SelectedBlock = null;
        }
        OnPropertyChanged(nameof(BlocksFilterCountText));
    }

    /// <summary>Footer-style count: "10 of 1,112" / "1,112" when unfiltered.</summary>
    public string BlocksFilterCountText
    {
        get
        {
            if (_allBlocks.Count == 0) return string.Empty;
            return string.IsNullOrEmpty(BlocksFilter)
                ? $"{_allBlocks.Count:N0}"
                : UiText.Format("CountOf", "{0:N0} of {1:N0}", VisibleBlocks.Count, _allBlocks.Count);
        }
    }

    private void ApplyFieldsFilter()
    {
        if (!IsShowingFields)
        {
            return;
        }
        VisibleFields.Clear();
        var needle = FieldsFilter;
        if (string.IsNullOrWhiteSpace(needle))
        {
            foreach (var f in _allFields)
            {
                VisibleFields.Add(f);
            }
        }
        else
        {
            // Case-insensitive substring match across every column the
            // human is likely to search by: field name, type name, raw
            // display value, and the resolved item name (so typing
            // "gold" lights up the row even though the raw value is
            // a hash like "11 <u32>").
            foreach (var f in _allFields)
            {
                if (f.Name.Contains(needle, StringComparison.OrdinalIgnoreCase)
                    || f.TypeName.Contains(needle, StringComparison.OrdinalIgnoreCase)
                    || f.DisplayValue.Contains(needle, StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrEmpty(f.ResolvedName)
                        && f.ResolvedName.Contains(needle, StringComparison.OrdinalIgnoreCase)))
                {
                    VisibleFields.Add(f);
                }
            }
        }
        OnPropertyChanged(nameof(FieldsFilterCountText));
    }

    private void ApplyElementsFilter()
    {
        if (!IsShowingElements)
        {
            return;
        }
        VisibleElements.Clear();
        var needle = ElementsFilter;
        if (string.IsNullOrWhiteSpace(needle))
        {
            foreach (var e in _allElements)
            {
                VisibleElements.Add(e);
            }
        }
        else
        {
            // Match against class name (for non-item lists), the raw
            // key string, the directly-resolved name, AND the names of
            // nested ObjectList children (so "Gold" filters the
            // _inventorylist[18] picker down to the bag(s) holding gold
            // without the user drilling into each bag first). The
            // nested haystack is pre-lowered, so we lower the needle
            // once and search case-sensitively against it.
            var nestedNeedle = needle.ToLowerInvariant();
            foreach (var e in _allElements)
            {
                if (e.ClassName.Contains(needle, StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrEmpty(e.KeyText)
                        && e.KeyText.Contains(needle, StringComparison.OrdinalIgnoreCase))
                    || (!string.IsNullOrEmpty(e.ResolvedName)
                        && e.ResolvedName.Contains(needle, StringComparison.OrdinalIgnoreCase))
                    || (!string.IsNullOrEmpty(e.NestedMatchHaystack)
                        && e.NestedMatchHaystack.Contains(nestedNeedle, StringComparison.Ordinal)))
                {
                    VisibleElements.Add(e);
                }
            }
        }
        OnPropertyChanged(nameof(ElementsCountText));
    }

    private void ClearNavigation()
    {
        _navStack.Clear();
        Breadcrumb.Clear();
        _allFields.Clear();
        _allElements.Clear();
        VisibleFields.Clear();
        VisibleElements.Clear();
        SelectedField = null;
        SelectedElement = null;
        FieldsFilter = null;
        ElementsFilter = null;
        DetailsError = null;
        BulkOpStatus = null;
        NotifyNavigationChanged();
    }

    private void NotifyNavigationChanged()
    {
        OnPropertyChanged(nameof(IsShowingFields));
        OnPropertyChanged(nameof(IsShowingElements));
        OnPropertyChanged(nameof(CurrentBlock));
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(MaskBytesText));
        OnPropertyChanged(nameof(TrailingPadText));
        OnPropertyChanged(nameof(UndecodedRangesText));
        OnPropertyChanged(nameof(FieldsFilterCountText));
        OnPropertyChanged(nameof(ElementsCountText));
        // Block-action visibility — depends on current frame's class +
        // resolved field values, so re-check on every nav change.
        NotifyMarkChallengeStateChanged();
        // Add-Item picker target depends on the current frame + selection.
        RecomputeAddItemTarget();
    }

    /// <summary>
    /// Re-evaluate the "Mark Challenge Complete" button's visibility +
    /// enablement + tooltip after a nav change or a save mutation that
    /// might have flipped eligibility (e.g. <c>_state</c> promoted to 5
    /// on the current row).
    /// </summary>
    private void NotifyMarkChallengeStateChanged()
    {
        OnPropertyChanged(nameof(IsCurrentChallengeMarkable));
        OnPropertyChanged(nameof(IsCurrentNavOnMissionStateRow));
        OnPropertyChanged(nameof(CurrentChallengeMarkTooltip));
        MarkCurrentChallengeCompleteCommand.NotifyCanExecuteChanged();
    }

    // ── Navigation frame types ──────────────────────────────────────────────

    private abstract record NavFrame(string Label)
    {
        /// <summary>
        /// Row index this frame's user most recently drilled from. Set
        /// in <see cref="MainWindowViewModel.DrillIntoField"/> /
        /// <see cref="MainWindowViewModel.DrillIntoElement"/> right
        /// before pushing the child frame, restored on pop-back as
        /// the selected row (+ scrolled into view) so the user
        /// doesn't lose their place in a 200-row list. Settable on
        /// the abstract base so frame-agnostic code can read it
        /// without a downcast.
        /// </summary>
        public int? LastDrilledIndex { get; set; }
    }

    /// <summary>
    /// A view onto an <see cref="BlockDetails"/>. <see cref="Path"/> is the
    /// descent from the top-level TOC block to this block; root frames
    /// carry an empty path. Used by edits + by post-mutation refresh.
    /// </summary>
    private sealed record BlockFrame(
        string Label,
        BlockDetails Block,
        IReadOnlyList<PathStep> Path) : NavFrame(Label);

    /// <summary>
    /// A picker view onto the elements of an <c>ObjectList</c> field. Not
    /// itself addressable as a block; <see cref="PathToList"/> is the path
    /// to the *enclosing* block and <see cref="ListFieldIndex"/> is which
    /// field of that block is the list. Picking element N synthesises the
    /// next step <c>PathStep(ListFieldIndex, N)</c>.
    /// </summary>
    private sealed record ElementsFrame(
        string Label,
        IReadOnlyList<BlockDetails> Elements,
        IReadOnlyList<PathStep> PathToList,
        uint ListFieldIndex) : NavFrame(Label);
}
