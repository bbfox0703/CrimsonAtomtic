using CrimsonAtomtic.Ui.Services;

namespace CrimsonAtomtic.Ui.ViewModels;

/// <summary>
/// Apply-Set target dropdown row — one entry per distinct item in
/// the editor. Used by <see cref="SocketEditorViewModel.SelectedTarget"/>
/// to route a gem-set apply to every socket of that one item.
/// </summary>
public sealed record GemSetTargetItem(
    int BlockIndex,
    int InventoryListFieldIdx,
    int BagIndex,
    int ItemListFieldIdx,
    int ItemIndex,
    string DisplayName,
    int MaxSocketCount)
{
    /// <summary>
    /// Same collision-free item key as
    /// <see cref="SocketRow.ItemIdentity"/> — routing an Apply-Set on
    /// the bare <c>(block, bag, item)</c> triple would splash the set
    /// onto a second, unrelated item sharing that triple.
    /// </summary>
    public (int Block, int ListField, int Bag, int ItemField, int Item) ItemIdentity =>
        (BlockIndex, InventoryListFieldIdx, BagIndex, ItemListFieldIdx, ItemIndex);
}

/// <summary>
/// Apply-Set "gem set" dropdown row. <see cref="DisplayName"/> is
/// pre-built at construction (resolved gem names joined with
/// commas) so the dropdown stays cheap to render. Holds the source
/// <see cref="GemSet"/> for the Apply path.
/// </summary>
public sealed record GemSetOption(
    string Label,
    IReadOnlyList<uint> GemKeys,
    string DisplayName)
{
    public static GemSetOption From(GemSet set, Services.LocalizationProvider localization)
    {
        // Resolve each gem key to a human-readable name. Falls back
        // to iteminfo string_key, then raw decimal — same shape the
        // Sockets editor's per-row gem label uses, so the dropdown
        // matches the column visually.
        var names = new string[set.GemKeys.Count];
        for (var i = 0; i < set.GemKeys.Count; i++)
        {
            var key = set.GemKeys[i];
            if (key == 0)
            {
                names[i] = "—"; // leaves this socket as it is
                continue;
            }
            var resolved = localization.ResolveItemNameFormatted(key);
            if (string.IsNullOrEmpty(resolved))
            {
                resolved = localization.ItemInfoStringKey(key)
                           ?? key.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            names[i] = resolved;
        }
        return new GemSetOption(
            set.Label, set.GemKeys,
            DisplayName: $"{set.Label} — {string.Join(" / ", names)}");
    }
}
