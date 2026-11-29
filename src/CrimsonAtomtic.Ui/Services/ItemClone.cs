using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;

namespace CrimsonAtomtic.Ui.Services;

/// <summary>
/// A new item made from an existing one: clone a template element of the same
/// list, then give the clone its own identity. A clone keeps the template's
/// presence mask and field shape, which the game checks on load, but also its
/// <c>_slotNo</c> and <c>_itemNo</c>, which must not repeat, and a stack that
/// may exceed the new item's maximum.
/// </summary>
internal sealed class ItemClone
{
    /// <summary>Where the clone goes; the game sorts a bag by <c>_slotNo</c>, so the position is free.</summary>
    private const int InsertAt = 0;

    private readonly int _block;
    private readonly PathStep[] _listPath;
    private readonly int _listField;
    private readonly int _source;
    private readonly PathStep[] _clonePath;
    private readonly List<ScalarBatchOp> _identity;
    private readonly DecodedFieldRow? _newMark;

    public ulong SlotNo { get; }

    public ulong ItemNo { get; }

    /// <summary>
    /// Plan the clone of <paramref name="items"/>[<paramref name="source"/>].
    /// <paramref name="blockDetails"/> is the whole block the list is in,
    /// across which <c>_itemNo</c> is unique. Throws
    /// <see cref="InvalidOperationException"/>, with a message for the user,
    /// when the template cannot be cloned.
    /// </summary>
    public ItemClone(
        BlockDetails blockDetails, int block, PathStep[] listPath, int listField,
        IReadOnlyList<BlockDetails> items, int source, uint itemKey, ulong count)
    {
        var template = items[source];
        DecodedFieldRow Field(string name) =>
            SaveFieldValues.Field(template, name) is { Present: true } f
                ? f
                : throw new InvalidOperationException(UiText.Format("ItemCloneMissingField",
                    "The item to copy has no {0}, so a new item cannot be made from it.", name));

        _block = block;
        _listPath = listPath;
        _listField = listField;
        _source = source;
        _clonePath = [.. listPath, new PathStep((uint)listField, InsertAt)];

        var maxSlot = items.Max(i => ValueOf(i, SaveSchemaNames.SlotNo));
        if (maxSlot >= ushort.MaxValue)
        {
            throw new InvalidOperationException(UiText.Get("ItemCloneNoSlot", "The container has no free slot number left."));
        }
        SlotNo = maxSlot + 1;
        ItemNo = MaxItemNo(blockDetails) + 1;

        ScalarBatchOp Set(DecodedFieldRow f, ulong value) =>
            new(block, _clonePath, f.FieldIndex, SaveFieldValues.EncodeLike(template, f.FieldIndex, value));
        _identity =
        [
            Set(Field(SaveSchemaNames.ItemKey), itemKey),
            Set(Field(SaveSchemaNames.StackCount), count),
            Set(Field(SaveSchemaNames.SlotNo), SlotNo),
            Set(Field(SaveSchemaNames.ItemNo), ItemNo),
        ];
        if (SaveFieldValues.Field(template, SaveSchemaNames.TransferredItemKey) is { Present: true } transferred)
        {
            _identity.Add(Set(transferred, TransferredItemKey(itemKey)));
        }
        _newMark = SaveFieldValues.Field(template, SaveSchemaNames.IsNewMark);
    }

    /// <summary>
    /// The engine's cross-check handle: the item's key in the high half and
    /// <c>0x0101</c> in the low one, for every item observed. Left at the
    /// template's value, the game rejects the save.
    /// </summary>
    internal static uint TransferredItemKey(uint itemKey) => ((itemKey & 0xFFFFu) << 16) | 0x0101u;

    /// <summary>
    /// Write the clone as one batch: a failed patch rolls the clone back, so
    /// no copy of the template is left behind.
    /// </summary>
    public void Write(ISaveLoader loader) => loader.RunDeferred(() =>
    {
        loader.ListCloneElement(_block, _listPath, _listField, _source, InsertAt);
        loader.SetScalarFieldsBatch(_identity);
    });

    /// <summary>
    /// Show the written item as new in the game's bag. Returns the note for
    /// the user when that fails; the item itself is in either way.
    /// </summary>
    public string MarkNew(ISaveLoader loader)
    {
        if (_newMark is null)
        {
            return string.Empty;
        }
        try
        {
            byte[] mark = [0x01];
            if (_newMark.Present)
            {
                loader.SetScalarField(_block, _clonePath, _newMark.FieldIndex, mark);
            }
            else
            {
                loader.SetScalarFieldPresent(_block, _clonePath, _newMark.FieldIndex, makePresent: true, mark);
            }
            return string.Empty;
        }
        catch (CrimsonSaveException ex)
        {
            return " " + UiText.Format("AddItemNewMarkFailed",
                "(The item is added, but its \"new\" mark could not be set: {0}.)", ErrorText.Of(ex));
        }
    }

    private static ulong ValueOf(BlockDetails item, string name) =>
        SaveFieldValues.Field(item, name) is { } f ? SaveFieldValues.TryU64(f) ?? 0 : 0;

    private static ulong MaxItemNo(BlockDetails block)
    {
        ulong max = 0;
        var pending = new Stack<BlockDetails>([block]);
        while (pending.TryPop(out var node))
        {
            foreach (var f in node.Fields)
            {
                if (f.Name == SaveSchemaNames.ItemNo && SaveFieldValues.TryU64(f) is { } n)
                {
                    max = Math.Max(max, n);
                }
                if (f.Child is { } child)
                {
                    pending.Push(child);
                }
                foreach (var e in f.Elements ?? [])
                {
                    pending.Push(e);
                }
            }
        }
        return max;
    }
}
