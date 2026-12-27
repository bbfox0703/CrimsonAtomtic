using System.Buffers.Binary;
using System.Text;

namespace CrimsonAtomtic.RustInterop;

/// <summary>
/// One place the in-game world map draws: a stronghold, a town plan or a
/// region title. The style and the image are stringinfo hashes.
/// </summary>
public readonly record struct MapTextureRow(
    uint Key, string Name, uint StyleHash, uint ImageHash, float WorldX, float WorldZ);

/// <summary>
/// Reads the placed rows of the game's <c>uimaptextureinfo</c> table (2.06+
/// layout: the header lists each row's key, name, offset and size).
/// </summary>
public static class UiMapTextureTable
{
    public const string Stem = "uimaptextureinfo";

    // The rows with a fixed place all have this size. Rows for actors and
    // gimmicks, which the game places at run time, are longer.
    private const int PlacedRowSize = 174;
    private const int StyleOffset = 39;
    private const int ImageOffset = 51;
    private const int PositionOffset = 135;

    /// <summary>
    /// The placed rows, in table order.
    /// </summary>
    /// <exception cref="InvalidDataException">
    /// The header and the body do not agree, or no row has the known layout.
    /// </exception>
    public static IReadOnlyList<MapTextureRow> Parse(ReadOnlySpan<byte> body, ReadOnlySpan<byte> header)
    {
        var rows = new List<MapTextureRow>();
        var at = 0;
        int count = BinaryPrimitives.ReadUInt16LittleEndian(Take(header, ref at, 2));
        for (var i = 0; i < count; i++)
        {
            var key = BinaryPrimitives.ReadUInt32LittleEndian(Take(header, ref at, 4));
            var nameLength = BinaryPrimitives.ReadUInt32LittleEndian(Take(header, ref at, 4));
            var name = Encoding.UTF8.GetString(Take(header, ref at, nameLength));
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(Take(header, ref at, 4));
            var size = BinaryPrimitives.ReadUInt32LittleEndian(Take(header, ref at, 4));
            if ((ulong)offset + size > (ulong)body.Length || size < 4)
            {
                throw new InvalidDataException($"{Stem} row {key} lies outside the table body.");
            }
            var row = body.Slice((int)offset, (int)size);
            if (BinaryPrimitives.ReadUInt32LittleEndian(row) != key)
            {
                throw new InvalidDataException($"{Stem} row {key} does not open with its key.");
            }
            if (size != PlacedRowSize)
            {
                continue;
            }
            var x = BinaryPrimitives.ReadSingleLittleEndian(row[PositionOffset..]);
            var z = BinaryPrimitives.ReadSingleLittleEndian(row[(PositionOffset + 8)..]);
            if (!float.IsFinite(x) || !float.IsFinite(z))
            {
                throw new InvalidDataException($"{Stem} row {key} has no readable position.");
            }
            rows.Add(new MapTextureRow(
                key, name,
                BinaryPrimitives.ReadUInt32LittleEndian(row[StyleOffset..]),
                BinaryPrimitives.ReadUInt32LittleEndian(row[ImageOffset..]),
                x, z));
        }
        if (rows.Count == 0)
        {
            throw new InvalidDataException($"{Stem} has no row of the known layout.");
        }
        return rows;
    }

    private static ReadOnlySpan<byte> Take(ReadOnlySpan<byte> from, ref int at, uint length)
    {
        if (length > (uint)(from.Length - at))
        {
            throw new InvalidDataException($"{Stem} header ends early.");
        }
        var part = from.Slice(at, (int)length);
        at += (int)length;
        return part;
    }
}
