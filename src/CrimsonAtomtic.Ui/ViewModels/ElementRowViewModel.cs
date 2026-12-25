using System.Globalization;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;

namespace CrimsonAtomtic.Ui.ViewModels;

/// <summary>
/// Wrapper for one element shown in the drill-into-list view (when
/// the user lands on an <c>ObjectList</c> field's element picker —
/// e.g. <c>itemList[14]</c>). Adds three computed columns on top of the
/// underlying <see cref="BlockDetails"/>:
/// <list type="bullet">
///   <item><see cref="KeyText"/> — the raw value of the key field that
///   names this element (see <see cref="FindRowKey"/>). Empty when the
///   element doesn't carry one.</item>
///   <item><see cref="ResolvedName"/> — the localized name resolved
///   through <see cref="LocalizationProvider.ResolveByFieldTypeName"/>.</item>
///   <item><see cref="NestedMatchHaystack"/> — a flattened lower-case
///   string of every resolved name found in nested <c>ObjectList</c>
///   children, so the element picker filter can find e.g. "Gold"
///   inside any bag without the user having to drill into each one.</item>
/// </list>
///
/// Without these, the list view shows 14 identical <c>ItemSaveData</c>
/// rows that are visually indistinguishable. With them, the user can
/// tell at a glance which slot holds which item — and from the
/// <c>InventorySaveData._inventorylist</c> level, "Gold" filters down
/// to just the bag(s) holding gold.
/// </summary>
public sealed class ElementRowViewModel
{
    public BlockDetails Block { get; }
    public string KeyText { get; }

    /// <summary>
    /// <see cref="KeyText"/> when it says what the row is, else empty. A
    /// table key shown there can be a value the user edits, so a changed one
    /// does not mean another row.
    /// </summary>
    public string IdentityText => _isPrimaryKey ? KeyText : string.Empty;

    private readonly bool _isPrimaryKey;

    /// <summary>
    /// Numeric form of the row's ItemKey, used to drive the icon
    /// column. <c>0</c> when this row isn't an item (or its key is
    /// a non-ItemKey like FactionKey / CharacterKey / InventoryKey —
    /// those don't have icons in the reference pack). The icon
    /// converter treats 0 as "no icon".
    /// </summary>
    public uint IconItemKey { get; }

    // Lazy-resolved fields. The DataGrid hosting this VM virtualises
    // *rendering*, but instances are still constructed eagerly for the
    // entire list when the user drills into a large ObjectList — and
    // QuestSaveData._stageStateData has 46,541 elements on 1.06's
    // slot0. Resolving every row's display name through the native
    // bridge at construction time was the dominant load-cost there
    // (~46k FFI calls back-to-back). Deferring to first-access shifts
    // that work to per-row rendering, which is naturally amortised
    // over user scroll + the virtualised render window. Same logic
    // for NestedMatchHaystack, which only the elements-filter input
    // actually exercises — when the filter box is empty (the common
    // case at first open), we pay zero.
    private readonly LocalizationProvider? _localization;
    private readonly DecodedFieldRow? _keyField;
    private readonly uint _key;
    private string? _resolvedName;          // null sentinel = not yet computed
    private string? _nestedMatchHaystack;   // null sentinel = not yet computed

    public ElementRowViewModel(BlockDetails block, LocalizationProvider? localization)
    {
        Block = block;
        _localization = localization;
        // Locate the directly-bearing key field. Two depths covered:
        //   1. Directly on this element's Fields (e.g. ItemSaveData._itemKey).
        //   2. One level down through any inline locator child
        //      (e.g. EquipSlotElementSaveData._item → ItemSaveData._itemKey).
        // Without (2) the EquipmentSaveData → list[18] view shows blank
        // Key/Name columns even though every slot wraps a real item one
        // level deeper. Anything that doesn't yield a known key at
        // either depth falls through to empty cells.
        var primaryKey = FindPrimaryKey(block);
        var keyField = primaryKey ?? FindTableKey(block);
        _isPrimaryKey = primaryKey is not null;

        if (keyField is not null
            && ScalarFieldEditing.TryParse(keyField.Value, out var raw, out var tag)
            && (tag == "u32" || tag == "u16")
            && uint.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var key))
        {
            KeyText = raw;
            _keyField = keyField;
            _key = key;
            // Only ItemKey-typed rows feed the icon column — the
            // reference pack is keyed by ItemKey, so a CharacterKey or
            // FactionKey value here would just produce a miss. Leave
            // IconItemKey = 0 for non-ItemKey rows so the converter
            // returns null and the cell stays empty.
            IconItemKey = keyField.TypeName == "ItemKey" ? key : 0u;
        }
        else
        {
            KeyText = string.Empty;
            // _keyField stays null → ResolvedName returns string.Empty
            // on first access (and caches that empty).
            IconItemKey = 0u;
        }

        // Fill-stack affordance comes in two flavours:
        //
        //   1. Single-item: this row IS an ItemSaveData-shaped element
        //      (carries ItemKey + _stackCount on its own fields).
        //      Button fills just this row's _stackCount.
        //   2. Container: this row has a nested ObjectList of
        //      single-item-shaped sub-elements (e.g.
        //      InventoryElementSaveData → _itemList[N]). Button fills
        //      every sub-element.
        //
        // We deliberately exclude the container case when the row
        // itself resolves to a *named entity* (CharacterKey / FactionKey
        // / etc.) — that's how MercenarySaveData earned a "Fill stacks"
        // button it had no business carrying. A mercenary is a person
        // who happens to own items; bulk-filling their gear isn't
        // semantically a "container fill". The InventoryKey case
        // (Backpack / Camp & Contributions / …) is the legitimate
        // container shape; we gate on that explicitly.
        IsSingleFillCandidate = HasOwnStackableScalars(block);
        IsContainerFillCandidate =
            !IsSingleFillCandidate
            && HasStackableInventoryList(block)
            // A table key names a place that holds items (a shop), not a
            // person who owns them, so it does not take the button away.
            && IsContainerRowByKeyType(primaryKey);
    }

    /// <summary>
    /// Localized name resolved through
    /// <see cref="LocalizationProvider.ResolveByFieldTypeName"/>. Empty
    /// when this row has no resolvable key, or when localization isn't
    /// loaded. Lazily evaluated and cached — see the class-level note
    /// on the deferral rationale.
    /// </summary>
    public string ResolvedName
    {
        get
        {
            if (_resolvedName is null)
            {
                _resolvedName = (_keyField is null || _localization is null)
                    ? string.Empty
                    : _localization.ResolveByFieldTypeName(_keyField.TypeName, _key);
            }
            return _resolvedName;
        }
    }

    /// <summary>
    /// Concatenated, lower-cased haystack of every resolved name found
    /// inside this element's nested ObjectList children. Empty when the
    /// element has no name-bearing children, or when none of them
    /// resolves. Used by the elements filter so "Gold" matches a bag
    /// element that *contains* Gold without the user having to open
    /// the bag first. Lazily evaluated.
    /// </summary>
    public string NestedMatchHaystack
    {
        get
        {
            if (_nestedMatchHaystack is null)
            {
                _nestedMatchHaystack = _localization is null
                    ? string.Empty
                    : BuildNestedHaystack(Block, _localization);
            }
            return _nestedMatchHaystack;
        }
    }

    /// <summary>
    /// True when this element block has at least one ObjectList field
    /// whose elements carry both an ItemKey scalar AND a
    /// <c>_stackCount</c> field — the universal "this looks like an
    /// inventory container holding stackable items" signal. We don't
    /// hardcode <c>ClassName == "InventoryElementSaveData"</c>
    /// because other future schemas might reuse the same shape;
    /// shape-checking keeps the gate honest.
    /// </summary>
    private static bool HasStackableInventoryList(BlockDetails block)
    {
        foreach (var field in block.Fields)
        {
            if (field.Elements is not { Count: > 0 } items)
            {
                continue;
            }
            foreach (var item in items)
            {
                if (HasOwnStackableScalars(item))
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>
    /// True when <paramref name="block"/> itself directly carries both
    /// an <c>ItemKey</c> scalar AND a <c>_stackCount</c> scalar — i.e.
    /// the element IS a stackable item (an ItemSaveData). Used both
    /// to detect single-item fill candidates and as the inner gate of
    /// <see cref="HasStackableInventoryList"/>.
    /// </summary>
    private static bool HasOwnStackableScalars(BlockDetails block)
    {
        var hasItemKey = false;
        var hasStackCount = false;
        foreach (var field in block.Fields)
        {
            if (field.TypeName == "ItemKey"
                && (field.Kind == "fixed_prefix" || field.Kind == "fixed_suffix"))
            {
                hasItemKey = true;
            }
            else if (field.Name == SaveSchemaNames.StackCount
                     && (field.Kind == "fixed_prefix" || field.Kind == "fixed_suffix"))
            {
                hasStackCount = true;
            }
            if (hasItemKey && hasStackCount)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Decide whether the row's own key field (if any) means
    /// "container" vs "named entity". Containers (InventoryKey) are
    /// allowed to get the bulk-fill button; named entities
    /// (CharacterKey / FactionKey / ItemKey / GimmickInfoKey / …) are
    /// not — they're individuals that happen to own items, not
    /// containers conceptually.
    /// </summary>
    private static bool IsContainerRowByKeyType(DecodedFieldRow? keyField)
    {
        if (keyField is null)
        {
            // No key field at all — generic struct, treat as container.
            return true;
        }
        return keyField.TypeName == "InventoryKey";
    }

    /// <summary>
    /// True iff this row is itself an ItemSaveData-shaped element —
    /// carries both <c>ItemKey</c> and <c>_stackCount</c> on its own
    /// fields. The per-row "Fill stack" button uses this to enable
    /// single-item fill (set this one row's _stackCount to its
    /// iteminfo max). Filtered out of the container case so we don't
    /// show two buttons for the same row.
    /// </summary>
    public bool IsSingleFillCandidate { get; }

    /// <summary>
    /// True iff this row is a *container* of stackable items: has at
    /// least one nested ObjectList whose elements look like
    /// ItemSaveData, AND the row's own key (if any) is a container
    /// key (<c>InventoryKey</c>) rather than a named entity
    /// (<c>CharacterKey</c> / <c>FactionKey</c> / …). The legacy
    /// "Fill stacks" alias on container rows still routes through
    /// this flag.
    /// </summary>
    public bool IsContainerFillCandidate { get; }

    /// <summary>Either single or container — drives the "Fill stack(s)" button visibility.</summary>
    public bool IsBulkFillCandidate => IsSingleFillCandidate || IsContainerFillCandidate;

    /// <summary>Label for the fill button — switches between "Fill stack" (1) and "Fill stacks" (N).</summary>
    public string FillButtonLabel => IsSingleFillCandidate
        ? UiText.Get("FillStackButton", "Fill stack")
        : UiText.Get("FillStacksButton", "Fill stacks");

    /// <summary>
    /// The field that names a row, or null. A key of <see cref="IsPrimaryKey"/>
    /// wins at either depth: a row that holds an item and also refers to a
    /// shop or a region is looked for by its item.
    /// </summary>
    private static DecodedFieldRow? FindRowKey(BlockDetails block) =>
        FindPrimaryKey(block) ?? FindTableKey(block);

    private static DecodedFieldRow? FindPrimaryKey(BlockDetails block) =>
        FindKeyField(block, IsPrimaryKey) ?? FindKeyFieldInChildren(block, IsPrimaryKey);

    // 0 refers to nothing in most tables, so it names a row only when no
    // other key does.
    private static DecodedFieldRow? FindTableKey(BlockDetails block) =>
        FindKeyField(block, IsNonZeroTableKey) ?? FindKeyFieldInChildren(block, IsNonZeroTableKey)
        ?? FindKeyField(block, IsTableKey) ?? FindKeyFieldInChildren(block, IsTableKey);

    private static bool IsTableKey(DecodedFieldRow field) => LocalizationProvider.CanResolveTypeName(field.TypeName);

    private static bool IsNonZeroTableKey(DecodedFieldRow field) =>
        IsTableKey(field) && !field.Value.StartsWith("0 ", StringComparison.Ordinal);

    private static DecodedFieldRow? FindKeyField(BlockDetails block, Func<DecodedFieldRow, bool> isKey)
    {
        foreach (var field in block.Fields)
        {
            if (isKey(field)
                && (field.Kind == "fixed_prefix" || field.Kind == "fixed_suffix"))
            {
                return field;
            }
        }
        return null;
    }

    private static DecodedFieldRow? FindKeyFieldInChildren(BlockDetails block, Func<DecodedFieldRow, bool> isKey)
    {
        foreach (var field in block.Fields)
        {
            if (field.Child is { } child)
            {
                var nested = FindKeyField(child, isKey);
                if (nested is not null)
                {
                    return nested;
                }
            }
        }
        return null;
    }

    /// <summary>
    /// Key types that say what a row is, as opposed to what it refers to.
    /// Every other type <see cref="LocalizationProvider.CanResolveTypeName"/>
    /// accepts names a row that has none of these.
    /// </summary>
    private static bool IsPrimaryKey(DecodedFieldRow field) =>
        field.TypeName is "ItemKey"
                 or "FactionKey"
                 or "CharacterKey"
                 or "GimmickInfoKey"
                 or "LevelGimmickSceneObjectInfoKey"
                 or "InventoryKey"
                 or "MissionKey"
                 or "QuestKey"
                 or "StageKey"
                 or "KnowledgeKey"
                 or "QuestGaugeKey"
                 or "SkillKey"
                 or "SubLevelKey";

    /// <summary>
    /// Walk every nested <c>ObjectList</c> field of this element one
    /// level deep, resolve each sub-element's name, and join the
    /// matches into a single lower-cased substring haystack.
    /// One level is enough for the common case (InventoryElementSaveData
    /// → _itemList[]); deeper nesting (lists-of-lists) doesn't appear
    /// in any save shape we've inspected against 1.06.
    /// </summary>
    private static string BuildNestedHaystack(BlockDetails block, LocalizationProvider localization)
    {
        // Hot-path early exit: most blocks don't have child lists.
        var found = false;
        foreach (var f in block.Fields)
        {
            if (f.Elements is { Count: > 0 })
            {
                found = true;
                break;
            }
        }
        if (!found)
        {
            return string.Empty;
        }

        var sb = new System.Text.StringBuilder();
        foreach (var field in block.Fields)
        {
            if (field.Elements is not { Count: > 0 } elements)
            {
                continue;
            }
            foreach (var child in elements)
            {
                var childKeyField = FindRowKey(child);
                if (childKeyField is null
                    || !ScalarFieldEditing.TryParse(childKeyField.Value, out var raw, out var tag)
                    || (tag != "u32" && tag != "u16")
                    || !uint.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var childKey))
                {
                    continue;
                }
                var name = localization.ResolveByFieldTypeName(childKeyField.TypeName, childKey);
                if (string.IsNullOrEmpty(name))
                {
                    continue;
                }
                if (sb.Length > 0)
                {
                    sb.Append('\n'); // splits siblings — "\n" is never part of a resolved name
                }
                sb.Append(name.ToLowerInvariant());
            }
        }
        return sb.ToString();
    }

    // Proxy properties mirroring the existing DataGrid bindings that
    // worked directly off BlockDetails. Keeping the surface flat means
    // the XAML stays a property-read per column with no nested paths.
    public int ClassIndex => Block.ClassIndex;
    public string ClassName => Block.ClassName;
    public long DataOffset => Block.DataOffset;
    public long DataSize => Block.DataSize;
}
