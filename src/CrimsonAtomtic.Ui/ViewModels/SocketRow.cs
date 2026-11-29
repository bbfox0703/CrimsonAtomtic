using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using CrimsonAtomtic.Ui.Services;

namespace CrimsonAtomtic.Ui.ViewModels;

/// <summary>What <see cref="SocketEditorViewModel.ApplyGemPick"/> did to a slot.</summary>
public enum GemPickResult
{
    /// <summary>The slot was written (a gem, or the socket count that opens it).</summary>
    Changed,

    /// <summary>The slot already held the gem and was open; nothing written.</summary>
    NoChange,

    /// <summary>Refused or failed; the row's error says why.</summary>
    Failed,
}

/// <summary>
/// One socket slot row in the Sockets editor v2 dialog. Carries both
/// empty and filled states; per-row commands route by state:
/// <see cref="FillGemCommand"/> opens the picker for empty slots,
/// <see cref="ChangeGemCommand"/> opens it for filled slots, and
/// <see cref="ClearGemCommand"/> demotes a filled slot back to empty.
/// </summary>
public sealed partial class SocketRow : ObservableObject
{
    private readonly SocketEditorViewModel _parent;

    public SocketRow(
        SocketEditorViewModel vm,
        int blockIndex,
        int inventoryListFieldIdx,
        int bagIndex,
        int itemListFieldIdx,
        int itemIndex,
        int socketListFieldIdx,
        int socketIndex,
        int gemKeyFieldIdx,
        int enduranceFieldIdx,
        int validSocketCountFieldIdx,
        int maxSocketCount,
        byte currentValidSocketCount,
        bool validSocketCountPresent,
        bool isEquippable,
        string bagLabel,
        uint itemKey,
        string itemName,
        string itemNameEnglish,
        string? itemNameSecondary,
        bool isFilled,
        uint currentGemKey,
        string currentGemName)
    {
        _parent = vm;
        BlockIndex = blockIndex;
        InventoryListFieldIdx = inventoryListFieldIdx;
        BagIndex = bagIndex;
        ItemListFieldIdx = itemListFieldIdx;
        ItemIndex = itemIndex;
        SocketListFieldIdx = socketListFieldIdx;
        SocketIndex = socketIndex;
        GemKeyFieldIdx = gemKeyFieldIdx;
        EnduranceFieldIdx = enduranceFieldIdx;
        ValidSocketCountFieldIdx = validSocketCountFieldIdx;
        MaxSocketCount = maxSocketCount;
        _currentValidSocketCount = currentValidSocketCount;
        _validSocketCountPresent = validSocketCountPresent;
        IsEquippable = isEquippable;
        BagLabel = bagLabel;
        ItemKey = itemKey;
        ItemName = itemName;
        ItemNameEnglish = itemNameEnglish;
        ItemNameSecondary = itemNameSecondary;
        ItemKeyText = itemKey.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _isFilled = isFilled;
        _currentGemKey = currentGemKey;
        _currentGemName = currentGemName;
    }

    /// <summary>
    /// English item name (PALOC default-language lookup; falls back to
    /// the iteminfo string_key, then to the raw decimal key). Always
    /// non-empty. Substring-matched by the filter.
    /// </summary>
    public string ItemNameEnglish { get; }

    /// <summary>
    /// Item name in the user's secondary language (e.g. <c>"黃金 / Gold"</c>'s
    /// <c>"黃金"</c> half), <c>null</c> when no secondary language is
    /// configured or the PALOC misses. Substring-matched by the filter
    /// in addition to <see cref="ItemNameEnglish"/>, so users can type
    /// either name and find a hit.
    /// </summary>
    public string? ItemNameSecondary { get; }

    /// <summary>
    /// Pre-formatted <see cref="ItemKey"/> as a decimal string —
    /// stored so the filter can do a substring match against
    /// "12345" without re-stringifying per filter pass.
    /// </summary>
    public string ItemKeyText { get; }

    /// <summary>
    /// True iff <paramref name="needle"/> matches one of the row's
    /// <b>parent item identity</b> fields: bag label, English item
    /// name, secondary item name, item key. Drives the first pass
    /// of the filter — every row of an item whose identity matches
    /// is included (so empty Fill-able slots stay visible when the
    /// user is searching for a specific item, not a specific gem).
    /// Case-insensitive ordinal.
    /// </summary>
    public bool MatchesItemFilter(string needle)
    {
        if (BagLabel.Contains(needle, StringComparison.OrdinalIgnoreCase)) return true;
        if (ItemNameEnglish.Contains(needle, StringComparison.OrdinalIgnoreCase)) return true;
        if (ItemNameSecondary is not null
            && ItemNameSecondary.Contains(needle, StringComparison.OrdinalIgnoreCase)) return true;
        if (ItemKeyText.Contains(needle, StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>
    /// True iff <paramref name="needle"/> matches the row's
    /// <b>per-slot</b> fields: current gem name, current gem key.
    /// Drives the second pass — slots whose gem matches the filter
    /// (but whose parent item doesn't) are still surfaced. Empty
    /// slots can never match here (no gem to compare against), so
    /// to see them the user has to match the parent item via
    /// <see cref="MatchesItemFilter"/>. Case-insensitive ordinal.
    /// </summary>
    public bool MatchesSocketFilter(string needle)
    {
        if (!string.IsNullOrEmpty(CurrentGemName)
            && CurrentGemName.Contains(needle, StringComparison.OrdinalIgnoreCase)) return true;
        if (CurrentGemKey != 0
            && CurrentGemKey.ToString(System.Globalization.CultureInfo.InvariantCulture)
                .Contains(needle, StringComparison.Ordinal)) return true;
        return false;
    }

    public int BlockIndex { get; }

    /// <summary>
    /// First descent step's <b>field index</b> on the top-level block.
    /// Reinterpreted by source:
    /// <list type="bullet">
    ///   <item>Inventory: index of the <c>_inventorylist</c> field
    ///     on <c>InventorySaveData</c>.</item>
    ///   <item>Equipped: index of the <c>_list</c> field on
    ///     <c>EquipmentSaveData</c>.</item>
    /// </list>
    /// The path-addressed ABI treats both as ObjectList descents.
    /// </summary>
    public int InventoryListFieldIdx { get; }

    /// <summary>
    /// First descent step's <b>element index</b>.
    /// Inventory: bag index inside <c>_inventorylist</c>.
    /// Equipped: slot index inside
    /// <c>EquipmentSaveData._list</c> (0..17 in 1.07).
    /// </summary>
    public int BagIndex { get; }

    /// <summary>
    /// Second descent step's <b>field index</b>.
    /// Inventory: index of the <c>_itemList</c> field on the bag.
    /// Equipped: index of the <c>_item</c> object-locator field on
    /// <c>EquipSlotElementSaveData</c>.
    /// </summary>
    public int ItemListFieldIdx { get; }

    /// <summary>
    /// Second descent step's <b>element index</b>.
    /// Inventory: item index inside the bag's <c>_itemList</c>.
    /// Equipped: always <c>0</c> — the path-ABI ignores
    /// <c>element_idx</c> for locator descents but the slot still
    /// has to be filled in.
    /// </summary>
    public int ItemIndex { get; }
    public int SocketListFieldIdx { get; }
    public int SocketIndex { get; }
    public int GemKeyFieldIdx { get; }
    public int EnduranceFieldIdx { get; }
    public int ValidSocketCountFieldIdx { get; }
    public int MaxSocketCount { get; }

    /// <summary>
    /// Whether the parent item can actually be worn — gamedata's
    /// <c>equip_type_info != 0</c>, i.e. it belongs to some equipment
    /// slot family. Drives
    /// <see cref="SocketEditorViewModel.EquippableOnly"/>.
    /// </summary>
    /// <remarks>
    /// <c>equip_type_info</c> is the right discriminator here and
    /// <c>use_socket</c> / <c>socket_valid_count</c> are the wrong ones:
    /// gamedata forbids sockets on rings, yet force-modding them works
    /// in-game, so a socket-capability test would drop items the user
    /// legitimately wants to edit. Measured on the maintainer's slot101,
    /// this splits the 1,543 socket-bearing rows into 754 wearable and
    /// 789 not — the latter being gold bars, cups, arrows, water,
    /// carrots, cooking oil and horse feed. Verified not to drop any
    /// wearable class: the only <c>equip_type_info == 0</c> items whose
    /// names look like gear are recipe books, notice papers and
    /// collectibles (<c>CraftingRecipe_*</c>, <c>NoticePaper_*</c>,
    /// <c>Collection_Prop_*</c>).
    /// <para>
    /// Defaults to <c>true</c> when iteminfo can't answer, so a missing
    /// gamedata bridge shows everything rather than an empty list.
    /// </para>
    /// </remarks>
    public bool IsEquippable { get; }

    public string BagLabel { get; }
    public uint ItemKey { get; }
    public string ItemName { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateLabel))]
    [NotifyPropertyChangedFor(nameof(DisplayGemName))]
    [NotifyPropertyChangedFor(nameof(DisplayGemKeyText))]
    [NotifyCanExecuteChangedFor(nameof(ChangeGemCommand))]
    [NotifyCanExecuteChangedFor(nameof(FillGemCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearGemCommand))]
    private bool _isFilled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayGemKeyText))]
    private uint _currentGemKey;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayGemName))]
    private string _currentGemName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateLabel))]
    private byte _currentValidSocketCount;

    /// <summary>
    /// The full descent path down to the parent <c>ItemSaveData</c> —
    /// the only tuple that identifies an item uniquely.
    /// </summary>
    /// <remarks>
    /// <c>(BlockIndex, BagIndex, ItemIndex)</c> alone is <b>not</b>
    /// unique: a single top-level block can host several item lists,
    /// and the equipped list (<c>_list</c>) and the quick-use reserve
    /// list both address their first item as bag 0 / item 0. On the
    /// maintainer's slot101 that collapses 21 distinct items onto 10
    /// keys. Collapsing them is not cosmetic — it lets an Apply-Set
    /// write gems into an item the user never selected, and it lets a
    /// socket-count update on one item mark a *different* item as
    /// already-opened, which is exactly the state the engine rejects.
    /// Including both descent field indices makes the key collision-free.
    /// </remarks>
    public (int Block, int ListField, int Bag, int ItemField, int Item) ItemIdentity =>
        (BlockIndex, InventoryListFieldIdx, BagIndex, ItemListFieldIdx, ItemIndex);

    /// <summary>
    /// Whether the parent item's <c>_validSocketCount</c> field is
    /// <b>present</b> in the save. Absent is the game's encoding for
    /// "no socket ever opened" — it never writes an explicit 0 — so
    /// this is what decides between an in-place scalar write and an
    /// absent → present promotion when opening a slot. See
    /// <see cref="SocketEditorViewModel.TryEnsureSocketOpened"/>.
    /// </summary>
    [ObservableProperty]
    private bool _validSocketCountPresent;


    [ObservableProperty]
    private uint? _appliedGemKey;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayGemName))]
    private string? _appliedGemName;

    [ObservableProperty]
    private string? _lastError;

    /// <summary>
    /// Display string for the current-vs-applied gem state. Empty
    /// slots show <c>"(empty)"</c>. After a successful Apply, shows
    /// the applied gem name so the user can re-verify without
    /// scrolling between columns.
    /// </summary>
    public string DisplayGemName =>
        IsFilled
            ? (AppliedGemName ?? CurrentGemName)
            : "(empty)";

    /// <summary>Display string for the gem-key column — blank when empty.</summary>
    public string DisplayGemKeyText =>
        IsFilled
            ? CurrentGemKey.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : "—";

    /// <summary>
    /// Concise status label: "Open", "Open (CE-bumped)", "Closed
    /// (gamedata)" — informational, drives the State column.
    /// </summary>
    public string StateLabel
    {
        get
        {
            var open = SocketIndex < CurrentValidSocketCount;
            if (IsFilled)
            {
                return open
                    ? UiText.Get("SocketFilled", "Filled")
                    : UiText.Get("SocketFilledClosed", "Filled (slot was closed; opens on the next edit)");
            }
            return open
                ? UiText.Get("SocketOpen", "Open")
                : UiText.Get("SocketClosed", "Closed (opens on Fill)");
        }
    }

    /// <summary>
    /// Internal: flip state to filled after a successful Apply so the
    /// row UI updates without reload + commands re-evaluate
    /// CanExecute.
    /// </summary>
    internal void SetFilled(uint gemKey, string gemName)
    {
        CurrentGemKey = gemKey;
        CurrentGemName = gemName;
        IsFilled = true;
    }

    /// <summary>The row's editable state, for putting it back after a rolled-back batch.</summary>
    internal (bool Filled, uint GemKey, string GemName, uint? AppliedKey, string? AppliedName,
        byte ValidCount, bool ValidPresent, string? Error) Capture() =>
        (IsFilled, CurrentGemKey, CurrentGemName, AppliedGemKey, AppliedGemName,
         CurrentValidSocketCount, ValidSocketCountPresent, LastError);

    internal void Restore((bool Filled, uint GemKey, string GemName, uint? AppliedKey, string? AppliedName,
        byte ValidCount, bool ValidPresent, string? Error) state)
    {
        CurrentGemKey = state.GemKey;
        CurrentGemName = state.GemName;
        IsFilled = state.Filled;
        AppliedGemKey = state.AppliedKey;
        AppliedGemName = state.AppliedName;
        CurrentValidSocketCount = state.ValidCount;
        ValidSocketCountPresent = state.ValidPresent;
        LastError = state.Error;
    }

    /// <summary>Internal: flip state to empty after a successful Clear.</summary>
    internal void SetEmpty()
    {
        CurrentGemKey = 0;
        CurrentGemName = string.Empty;
        AppliedGemKey = null;
        AppliedGemName = null;
        IsFilled = false;
    }

    [RelayCommand(CanExecute = nameof(IsFilled))]
    private void ChangeGem() => _parent.RequestChangeGem(this);

    /// <summary>Open the gem picker to fill an empty slot.</summary>
    [RelayCommand(CanExecute = nameof(CanFill))]
    private void FillGem() => _parent.RequestChangeGem(this);

    private bool CanFill => !IsFilled;

    [RelayCommand(CanExecute = nameof(IsFilled))]
    private void ClearGem() => _parent.ApplyClear(this);
}
