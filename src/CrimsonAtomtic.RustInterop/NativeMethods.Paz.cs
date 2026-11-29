using System.Runtime.InteropServices;

namespace CrimsonAtomtic.RustInterop;

/// <summary>Archive extraction.</summary>
internal static partial class NativeMethods
{
    // ── PAZ extraction ──────────────────────────────────────────────────────

    // One parsed PAMT. The handle keeps the bytes of its last size query, so
    // the two-call pattern decompresses a file once, and it is thread-safe.
    [LibraryImport(LibraryName, EntryPoint = "crimson_paz_open",
                   StringMarshalling = StringMarshalling.Utf8)]
    public static partial int PazOpen(string pamtPath, out IntPtr outHandle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_paz_close")]
    public static partial void PazClose(IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_paz_handle_extract_file",
                   StringMarshalling = StringMarshalling.Utf8)]
    public static unsafe partial int PazHandleExtractFile(
        CrimsonPazHandle handle,
        string directory,
        string fileName,
        byte* outBuf, nuint outBufLen,
        out nuint outRequired);

    // List every NPC portrait DDS file in a PAZ group's PAMT. Output is
    // a NUL-separated UTF-8 list of `<dir>/<filename>` paths. Filters
    // out non-NPC "portrait-like" images (animal / riding / pet / wagon
    // / knowledge thumbnails) — see the Rust prefix table in paz.rs.
    [LibraryImport(LibraryName, EntryPoint = "crimson_paz_list_npc_portraits",
                   StringMarshalling = StringMarshalling.Utf8)]
    public static unsafe partial int PazListNpcPortraits(
        string pamtPath,
        byte* outBuf, nuint outBufLen,
        out nuint outRequired,
        out uint outCount);

    // List every file in a PAMT directory as a flat 272-byte repr(C)
    // record stream. Same two-call buffer-dance shape as ListAllItems /
    // ListFieldPositions.
    [LibraryImport(LibraryName, EntryPoint = "crimson_paz_handle_list_dir",
                   StringMarshalling = StringMarshalling.Utf8)]
    public static unsafe partial int PazHandleListDir(
        CrimsonPazHandle handle,
        string directory,
        PazFileEntry* outEntries,
        nuint capacityEntries,
        out nuint outCountEntries);
}
