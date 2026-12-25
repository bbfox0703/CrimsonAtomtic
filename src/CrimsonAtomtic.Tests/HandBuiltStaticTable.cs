using System.Text;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// A game-data table written by hand in the layout 2.06 introduced, so a
/// loader's contract can be checked without an install. The header is a
/// <c>u16</c> row count and, per row, the <c>u32</c> key, the length-prefixed
/// name, and the row's offset and size in the body. A body row opens with its
/// key and its index.
/// </summary>
internal static class HandBuiltStaticTable
{
    public static (byte[] Body, byte[] Header) Build(params (uint Key, string Name)[] rows)
    {
        // Zeros past the row head, enough for every field the loaders read there.
        var rest = new byte[64];
        return Write(rows, (body, key, index) =>
        {
            body.Write(key);
            body.Write(index);
            body.Write(rest);
        });
    }

    /// <summary>
    /// Header and body agree, but each row ends after its key, before the
    /// index: what a table looks like when the row layout has moved on.
    /// </summary>
    public static (byte[] Body, byte[] Header) BuildUnreadable(params (uint Key, string Name)[] rows) =>
        Write(rows, (body, key, _) => body.Write(key));

    private static (byte[] Body, byte[] Header) Write(
        (uint Key, string Name)[] rows, Action<BinaryWriter, uint, uint> writeRow)
    {
        using var bodyStream = new MemoryStream();
        using var headerStream = new MemoryStream();
        using var body = new BinaryWriter(bodyStream);
        using var header = new BinaryWriter(headerStream);
        header.Write((ushort)rows.Length);
        for (var i = 0; i < rows.Length; i++)
        {
            var (key, name) = rows[i];
            var offset = (uint)bodyStream.Position;
            writeRow(body, key, (uint)i);
            var nameBytes = Encoding.UTF8.GetBytes(name);
            header.Write(key);
            header.Write((uint)nameBytes.Length);
            header.Write(nameBytes);
            header.Write(offset);
            header.Write((uint)bodyStream.Position - offset);
        }
        return (bodyStream.ToArray(), headerStream.ToArray());
    }
}
