using System.Buffers.Binary;
using System.Globalization;

namespace CrimsonAtomtic.SaveModel;

/// <summary>
/// Pure helpers that bridge the pre-formatted scalar <see cref="DecodedFieldRow.Value"/>
/// strings emitted by the Rust C ABI ("32492971 &lt;u32&gt;", "true &lt;bool&gt;",
/// "1.5 &lt;f32&gt;", …) and the little-endian byte buffers the
/// <c>crimson_save_set_scalar_field</c> entry point expects.
/// </summary>
/// <remarks>
/// <para>
/// Rust's <c>format_field_value</c> (in <c>c_abi/mod.rs</c>) joins the raw
/// printed value and its type tag with a space, e.g. <c>"32492971 &lt;u32&gt;"</c>.
/// We split on the final space and validate the trailing <c>&lt;…&gt;</c>
/// shape. Anything else (e.g. <c>"(absent)"</c>, <c>"-&gt; Foo (offset N)"</c>)
/// returns <c>false</c> from <see cref="TryParse"/>, signalling the field is
/// not editable through the scalar surface.
/// </para>
/// <para>
/// Bytes scalars (<c>"100 bytes &lt;bytes&gt;"</c>) parse cleanly but
/// <see cref="IsTextEditable"/> reports <c>false</c> — opaque byte sequences
/// need a hex / binary editor, not a single textbox. They can still be
/// patched through the lower-level <c>SetScalarField(blockIndex, fieldIndex, bytes)</c>
/// API.
/// </para>
/// </remarks>
public static class ScalarFieldEditing
{
    /// <summary>The set of type tags accepted by <see cref="TryEncode"/>.</summary>
    /// <remarks>
    /// Composite tags (<c>f32x3</c> / <c>f32x4</c> / <c>u32x4</c>) accept
    /// the same bracketed format the read side emits: e.g.
    /// <c>"[1.5, 2.0, 3.0]"</c> for f32x3, <c>"[0x12, 0xdeadbeef, 1, 0]"</c>
    /// for u32x4. Single-textbox edits stay viable — the user round-trips
    /// the displayed value with comma-separated components.
    /// </remarks>
    public static readonly IReadOnlySet<string> SupportedTypeTags =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "bool", "u8", "u16", "u32", "u64",
            "i8", "i16", "i32", "i64",
            "f32", "f64",
            // Typed composite scalars (2026-05-17, vendor 23a9e0d):
            // 12-byte float3, 16-byte float4 / quaternion, 16-byte uint4
            // (SceneObjectUuid). All edited via the same bracketed
            // comma-separated text format the read side emits.
            "f32x3", "f32x4", "u32x4",
        };

    /// <summary>
    /// True when the field is a fixed-prefix or fixed-suffix scalar whose
    /// type tag has a textual representation we can round-trip
    /// (<see cref="TryEncode"/> returns true).
    /// </summary>
    public static bool IsTextEditable(DecodedFieldRow row)
    {
        if (!IsScalarKind(row.Kind))
        {
            return false;
        }
        return TryParse(row.Value, out _, out var tag)
            && SupportedTypeTags.Contains(tag);
    }

    /// <summary>
    /// True when the field's kind is one of the two byte-patchable scalar
    /// kinds. Bytes-scalars hit this path too; only <see cref="IsTextEditable"/>
    /// filters them further.
    /// </summary>
    public static bool IsScalarKind(string kind) =>
        kind == "fixed_prefix" || kind == "fixed_suffix";

    /// <summary>
    /// Split <paramref name="formatted"/> ("123 &lt;u32&gt;") into the raw
    /// stringified value ("123") and the lowercase type tag ("u32"). Returns
    /// false when the input doesn't carry the expected trailing tag.
    /// </summary>
    public static bool TryParse(string formatted, out string rawText, out string typeTag)
    {
        rawText = string.Empty;
        typeTag = string.Empty;
        if (string.IsNullOrEmpty(formatted))
        {
            return false;
        }
        var lastSpace = formatted.LastIndexOf(' ');
        if (lastSpace < 0 || lastSpace + 1 >= formatted.Length)
        {
            return false;
        }
        var tail = formatted.AsSpan(lastSpace + 1);
        if (tail.Length < 3 || tail[0] != '<' || tail[^1] != '>')
        {
            return false;
        }
        typeTag = tail[1..^1].ToString();
        rawText = formatted[..lastSpace];
        return true;
    }

    /// <summary>
    /// Encode <paramref name="rawText"/> as a little-endian byte buffer for
    /// type <paramref name="typeTag"/>. On parse failure returns <c>false</c>
    /// and writes a user-friendly error into <paramref name="error"/>; on
    /// success populates <paramref name="bytes"/> and clears
    /// <paramref name="error"/>.
    /// </summary>
    /// <remarks>
    /// Numeric parsing is culture-invariant so the editor behaves identically
    /// regardless of the user's locale (e.g. "1,5" vs "1.5" for f32).
    /// </remarks>
    public static bool TryEncode(string typeTag, string rawText, out byte[] bytes, out string error)
    {
        bytes = [];
        error = string.Empty;
        var trimmed = rawText?.Trim() ?? string.Empty;
        var ci = CultureInfo.InvariantCulture;

        switch (typeTag)
        {
            case "bool":
                if (bool.TryParse(trimmed, out var b))
                {
                    bytes = [(byte)(b ? 1 : 0)];
                    return true;
                }
                error = $"Expected 'true' or 'false' for bool, got '{trimmed}'.";
                return false;

            case "u8":
                if (byte.TryParse(trimmed, NumberStyles.Integer, ci, out var u8))
                {
                    bytes = [u8];
                    return true;
                }
                error = $"Value '{trimmed}' is out of range for u8 (0..255).";
                return false;

            case "u16":
                if (ushort.TryParse(trimmed, NumberStyles.Integer, ci, out var u16))
                {
                    var buf = new byte[2];
                    BinaryPrimitives.WriteUInt16LittleEndian(buf, u16);
                    bytes = buf;
                    return true;
                }
                error = $"Value '{trimmed}' is out of range for u16 (0..65535).";
                return false;

            case "u32":
                if (uint.TryParse(trimmed, NumberStyles.Integer, ci, out var u32))
                {
                    var buf = new byte[4];
                    BinaryPrimitives.WriteUInt32LittleEndian(buf, u32);
                    bytes = buf;
                    return true;
                }
                error = $"Value '{trimmed}' is out of range for u32 (0..4294967295).";
                return false;

            case "u64":
                if (ulong.TryParse(trimmed, NumberStyles.Integer, ci, out var u64))
                {
                    var buf = new byte[8];
                    BinaryPrimitives.WriteUInt64LittleEndian(buf, u64);
                    bytes = buf;
                    return true;
                }
                error = $"Value '{trimmed}' is out of range for u64.";
                return false;

            case "i8":
                if (sbyte.TryParse(trimmed, NumberStyles.Integer, ci, out var i8))
                {
                    bytes = [unchecked((byte)i8)];
                    return true;
                }
                error = $"Value '{trimmed}' is out of range for i8 (-128..127).";
                return false;

            case "i16":
                if (short.TryParse(trimmed, NumberStyles.Integer, ci, out var i16))
                {
                    var buf = new byte[2];
                    BinaryPrimitives.WriteInt16LittleEndian(buf, i16);
                    bytes = buf;
                    return true;
                }
                error = $"Value '{trimmed}' is out of range for i16 (-32768..32767).";
                return false;

            case "i32":
                if (int.TryParse(trimmed, NumberStyles.Integer, ci, out var i32))
                {
                    var buf = new byte[4];
                    BinaryPrimitives.WriteInt32LittleEndian(buf, i32);
                    bytes = buf;
                    return true;
                }
                error = $"Value '{trimmed}' is out of range for i32.";
                return false;

            case "i64":
                if (long.TryParse(trimmed, NumberStyles.Integer, ci, out var i64))
                {
                    var buf = new byte[8];
                    BinaryPrimitives.WriteInt64LittleEndian(buf, i64);
                    bytes = buf;
                    return true;
                }
                error = $"Value '{trimmed}' is out of range for i64.";
                return false;

            case "f32":
                // Finite only: NaN, infinity and a value past the f32 range
                // (which parses as infinity) are never written into a save.
                if (float.TryParse(trimmed, NumberStyles.Float, ci, out var f32) && float.IsFinite(f32))
                {
                    var buf = new byte[4];
                    BinaryPrimitives.WriteSingleLittleEndian(buf, f32);
                    bytes = buf;
                    return true;
                }
                error = float.TryParse(trimmed, NumberStyles.Float, ci, out _)
                    ? $"Value '{trimmed}' is not a finite f32."
                    : $"Value '{trimmed}' is not a valid f32.";
                return false;

            case "f64":
                if (double.TryParse(trimmed, NumberStyles.Float, ci, out var f64) && double.IsFinite(f64))
                {
                    var buf = new byte[8];
                    BinaryPrimitives.WriteDoubleLittleEndian(buf, f64);
                    bytes = buf;
                    return true;
                }
                error = double.TryParse(trimmed, NumberStyles.Float, ci, out _)
                    ? $"Value '{trimmed}' is not a finite f64."
                    : $"Value '{trimmed}' is not a valid f64.";
                return false;

            case "f32x3": return TryEncodeFloatVec(trimmed, expectedCount: 3, out bytes, out error);
            case "f32x4": return TryEncodeFloatVec(trimmed, expectedCount: 4, out bytes, out error);
            case "u32x4": return TryEncodeUintVec(trimmed, expectedCount: 4, out bytes, out error);

            default:
                error = $"Type '{typeTag}' is not editable through the scalar surface.";
                return false;
        }
    }

    /// <summary>
    /// Parse a bracketed (or bare) comma-separated list of <paramref name="expectedCount"/>
    /// f32 values into a little-endian byte buffer (<paramref name="expectedCount"/> × 4 bytes).
    /// Accepts both <c>"[1.5, 2, -3.25]"</c> and <c>"1.5, 2, -3.25"</c> shapes;
    /// whitespace within / between components is tolerated. Returns false
    /// with a descriptive <paramref name="error"/> on malformed input.
    /// </summary>
    private static bool TryEncodeFloatVec(string raw, int expectedCount,
                                          out byte[] bytes, out string error)
    {
        bytes = [];
        if (!TrySplitComponents(raw, expectedCount, out var parts, out error))
        {
            return false;
        }
        var ci = CultureInfo.InvariantCulture;
        var buf = new byte[expectedCount * 4];
        for (var i = 0; i < expectedCount; i++)
        {
            if (!float.TryParse(parts[i], NumberStyles.Float, ci, out var f))
            {
                error = $"Component {i} ('{parts[i]}') is not a valid f32.";
                return false;
            }
            if (!float.IsFinite(f))
            {
                error = $"Component {i} ('{parts[i]}') is not a finite f32.";
                return false;
            }
            BinaryPrimitives.WriteSingleLittleEndian(buf.AsSpan(i * 4), f);
        }
        bytes = buf;
        return true;
    }

    /// <summary>
    /// Parse a bracketed (or bare) comma-separated list of <paramref name="expectedCount"/>
    /// u32 values into a little-endian byte buffer. Accepts decimal,
    /// <c>0x</c>-prefixed hex (case-insensitive), and the bracket-stripped
    /// shape the read side emits. <c>SceneObjectUuid</c> values are rendered
    /// as <c>"[0xdeadbeef, 0x12345678, ...]"</c> so hex acceptance matters.
    /// </summary>
    private static bool TryEncodeUintVec(string raw, int expectedCount,
                                         out byte[] bytes, out string error)
    {
        bytes = [];
        if (!TrySplitComponents(raw, expectedCount, out var parts, out error))
        {
            return false;
        }
        var ci = CultureInfo.InvariantCulture;
        var buf = new byte[expectedCount * 4];
        for (var i = 0; i < expectedCount; i++)
        {
            var part = parts[i];
            uint v;
            // OrdinalIgnoreCase already matches both "0x" and "0X".
            if (part.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                if (!uint.TryParse(part.AsSpan(2), NumberStyles.HexNumber, ci, out v))
                {
                    error = $"Component {i} ('{part}') is not a valid u32 hex literal.";
                    return false;
                }
            }
            else if (!uint.TryParse(part, NumberStyles.Integer, ci, out v))
            {
                error = $"Component {i} ('{part}') is not a valid u32 decimal.";
                return false;
            }
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(i * 4), v);
        }
        bytes = buf;
        return true;
    }

    /// <summary>
    /// Tear apart a <c>"[a, b, c]"</c>-style component list and return
    /// <paramref name="expectedCount"/> trimmed component strings. Bare
    /// <c>"a, b, c"</c> (without brackets) is also accepted. Errors out
    /// when component count drifts so the per-type encoder can give a
    /// precise error message instead of dereferencing a wrong array.
    /// </summary>
    private static bool TrySplitComponents(string raw, int expectedCount,
                                           out string[] parts, out string error)
    {
        parts = [];
        error = string.Empty;
        var trimmed = raw.Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '[' && trimmed[^1] == ']')
        {
            trimmed = trimmed[1..^1];
        }
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            error = $"Expected {expectedCount} component(s), got an empty list.";
            return false;
        }
        var split = trimmed.Split(',');
        if (split.Length != expectedCount)
        {
            error = $"Expected {expectedCount} component(s), got {split.Length} "
                    + $"(input: '{raw}').";
            return false;
        }
        for (var i = 0; i < split.Length; i++)
        {
            split[i] = split[i].Trim();
        }
        parts = split;
        return true;
    }
}
