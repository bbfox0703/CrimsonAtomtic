using System.Globalization;
using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;

namespace CrimsonAtomtic.Ui.Services;

/// <summary>Read helpers over decoded save fields, shared by the save-editing services.</summary>
internal static class SaveFieldValues
{
    /// <summary>
    /// The unsigned value of a present <c>u8</c>..<c>u64</c> scalar field
    /// (<c>"123 &lt;u32&gt;"</c>), or null when absent or of another type.
    /// </summary>
    public static ulong? TryU64(DecodedFieldRow f) =>
        f.Present
        && ScalarFieldEditing.TryParse(f.Value, out var raw, out var tag)
        && tag is "u8" or "u16" or "u32" or "u64"
        && ulong.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)
            ? v
            : null;

    /// <summary>
    /// <paramref name="value"/> encoded in the width and type of
    /// <paramref name="element"/>'s field <paramref name="fieldIndex"/>
    /// (present or absent). Throws <see cref="InvalidOperationException"/>
    /// when the field is no scalar or the value does not fit it.
    /// </summary>
    public static byte[] EncodeLike(BlockDetails element, int fieldIndex, ulong value)
    {
        var field = element.Fields[fieldIndex];
        if (field.ScalarTag is not { } tag)
        {
            throw new InvalidOperationException($"{field.Name} is not a scalar field.");
        }
        if (!ScalarFieldEditing.TryEncode(tag, value.ToString(CultureInfo.InvariantCulture),
                out var bytes, out var error))
        {
            throw new InvalidOperationException($"{field.Name} <{tag}>: {error}");
        }
        return bytes;
    }

    /// <summary>
    /// Parse a formatted <c>u8</c>..<c>u64</c> scalar (<c>"123 &lt;u32&gt;"</c>).
    /// False for any other type tag or text.
    /// </summary>
    public static bool TryParseUInt(string formatted, out ulong value)
    {
        value = 0;
        return ScalarFieldEditing.TryParse(formatted, out var raw, out var tag)
               && tag is "u8" or "u16" or "u32" or "u64"
               && ulong.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>
    /// A present flag field as a bool: a <c>bool</c> scalar, or an unsigned
    /// one where non-zero is true. Null when absent or of another type.
    /// </summary>
    public static bool? TryFlag(DecodedFieldRow f)
    {
        if (!f.Present || !ScalarFieldEditing.TryParse(f.Value, out var raw, out var tag))
        {
            return null;
        }
        if (tag == "bool")
        {
            return bool.TryParse(raw, out var b) ? b : null;
        }
        return TryParseUInt(f.Value, out var n) ? n != 0 : null;
    }

    /// <summary>
    /// The item <paramref name="rec"/> names inside its block
    /// <paramref name="top"/>, or null when the block lacks that
    /// shape. Fields are found by index, so a record from before an edit that
    /// moved elements can point at another item: check for staleness first.
    /// </summary>
    public static BlockDetails? DescendToItem(BlockDetails top, ItemRecord rec)
    {
        if (rec.PathLen != 2)
        {
            return null;
        }
        var hosts = top.Fields.FirstOrDefault(f => f.FieldIndex == rec.PathStep0Field)?.Elements;
        if (hosts is null || rec.PathStep0Element >= hosts.Count)
        {
            return null;
        }
        var itemField = hosts[(int)rec.PathStep0Element].Fields
            .FirstOrDefault(f => f.FieldIndex == rec.PathStep1Field);
        // A list wins over a locator child: an equipped item hangs off a
        // locator, a bag item sits in a list.
        if (itemField?.Elements is { Count: > 0 } items)
        {
            return rec.PathStep1Element < items.Count ? items[(int)rec.PathStep1Element] : null;
        }
        return itemField?.Child;
    }

    /// <summary>The field named <paramref name="name"/>, or null.</summary>
    public static DecodedFieldRow? Field(BlockDetails block, string name) =>
        block.Fields.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.Ordinal));
}
