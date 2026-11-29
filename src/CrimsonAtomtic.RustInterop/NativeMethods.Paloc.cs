using System.Runtime.InteropServices;

namespace CrimsonAtomtic.RustInterop;

/// <summary>Localization tables.</summary>
internal static partial class NativeMethods
{
    // ── PALOC catalog ───────────────────────────────────────────────────────

    [LibraryImport(LibraryName, EntryPoint = "crimson_paloc_load_from_file",
                   StringMarshalling = StringMarshalling.Utf8)]
    public static partial int PalocLoadFromFile(string path, out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_paloc_load_from_bytes")]
    public static unsafe partial int PalocLoadFromBytes(byte* data, nuint dataLen, out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_paloc_free")]
    public static partial void PalocFree(IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_paloc_entry_count")]
    public static partial int PalocEntryCount(CrimsonPalocHandle handle, out uint count);

    [LibraryImport(LibraryName, EntryPoint = "crimson_paloc_lookup")]
    public static unsafe partial int PalocLookup(
        CrimsonPalocHandle handle,
        byte* key, nuint keyLen,
        byte* buf, nuint bufLen,
        out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_paloc_get_entry")]
    public static unsafe partial int PalocGetEntry(
        CrimsonPalocHandle handle,
        uint idx,
        byte* keyBuf, nuint keyBufLen, out nuint keyRequired,
        byte* valueBuf, nuint valueBufLen, out nuint valueRequired);
}
