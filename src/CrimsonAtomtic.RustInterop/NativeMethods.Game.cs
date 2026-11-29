using System.Runtime.InteropServices;

namespace CrimsonAtomtic.RustInterop;

/// <summary>The install version, the parser target and checksums.</summary>
internal static partial class NativeMethods
{
    // ── Paver — game-install version stamp (meta/0.paver) ──────────────────
    //
    // 10-byte fixed-layout file Pearl Abyss writes at install / patch time.
    // Read this BEFORE iteminfo / save-body loading to detect schema-version
    // mismatches; the parsers target a specific minor and may crash against
    // a different patch's data. See vendor/crimson-rs/src/c_abi/paver.rs.
    //
    // The path argument is permissive: pass either the .paver file directly
    // or the game-install root directory (the Rust side auto-appends
    // meta/0.paver via is_dir()).

    [LibraryImport(LibraryName, EntryPoint = "crimson_paver_read_from_file",
                   StringMarshalling = StringMarshalling.Utf8)]
    public static partial int PaverReadFromFile(
        string path,
        out ushort outMajor,
        out ushort outMinor,
        out ushort outPatch,
        out uint outBuild);

    [LibraryImport(LibraryName, EntryPoint = "crimson_paver_read_from_bytes")]
    public static unsafe partial int PaverReadFromBytes(
        byte* data, nuint dataLen,
        out ushort outMajor,
        out ushort outMinor,
        out ushort outPatch,
        out uint outBuild);

    // ── Parser target / compatible gamedata major+minor ────────────────────
    //
    // Rust owns PARSER_TARGET_GAMEDATA_MAJOR / PARSER_TARGET_GAMEDATA_MINOR /
    // COMPATIBLE_GAMEDATA_MINORS (vendor/crimson-rs/src/binary/paver.rs).
    // GameDataVersion.ParserTargetMajor / ParserTargetMinor / CompatibleMinors
    // read them here instead of hand-bumping a C# constant every patch — Rust
    // is the single source of truth. See vendor/crimson-rs/src/c_abi/paver.rs.

    // Infallible, direct u16 returns — no error code, no out-pointer.

    // The minor resets across a major bump (1.18 → 2.00 is 18 → 0), so a
    // minor alone cannot tell 2.00 from a hypothetical 1.00; compare the
    // install's (major, minor).
    [LibraryImport(LibraryName, EntryPoint = "crimson_parser_target_gamedata_major")]
    public static partial ushort ParserTargetGamedataMajor();

    // 2.04.08 changed iteminfo without moving the minor, so the target minor
    // also needs a lowest patch. 0 means any patch.
    [LibraryImport(LibraryName, EntryPoint = "crimson_parser_min_gamedata_patch")]
    public static partial ushort ParserMinGamedataPatch();

    [LibraryImport(LibraryName, EntryPoint = "crimson_parser_target_gamedata_minor")]
    public static partial ushort ParserTargetGamedataMinor();

    // First-call sizing: outBuf=null, cap=0 → writes outCount and returns
    // BUFFER_TOO_SMALL (cap < count). Refill with cap >= count → OK, fills
    // outBuf[0..count]. NULL_ARG if outCount is null, or outBuf is null with
    // cap != 0. `usize` → nuint, `u16*` → ushort*.
    [LibraryImport(LibraryName, EntryPoint = "crimson_parser_compatible_gamedata_minors")]
    public static unsafe partial int ParserCompatibleGamedataMinors(
        ushort* outBuf, nuint cap, out nuint outCount);

    // ── Checksum helper (Jenkins hashlittle2_c) ─────────────────────────────
    //
    // Exposed for callers that need to compose the hash hop themselves
    // (e.g. if a future Key type's display chain isn't covered by the
    // lookup_display_name family above). The five lookup_display_name
    // entry points already use this internally, so the editor typically
    // doesn't need to call it directly.

    [LibraryImport(LibraryName, EntryPoint = "crimson_calculate_checksum")]
    public static unsafe partial int CalculateChecksum(byte* data, nuint dataLen, out uint outHash);
}
