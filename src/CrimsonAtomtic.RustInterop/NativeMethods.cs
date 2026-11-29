using System.Runtime.InteropServices;

namespace CrimsonAtomtic.RustInterop;

/// <summary>
/// LibraryImport declarations matching <c>vendor/crimson-rs/src/c_abi/mod.rs</c>.
/// Kept private so callers go through <see cref="NativeSaveLoader"/>.
/// </summary>
internal static partial class NativeMethods
{
    private const string LibraryName = "crimson_rs";

    // The status codes, named as in the Rust source; values live in CrimsonErrorCode.
    public const int OK                       = CrimsonErrorCode.Ok;
    public const int NULL_ARG                 = CrimsonErrorCode.NullArg;
    public const int INVALID_PATH             = CrimsonErrorCode.InvalidPath;
    public const int IO                       = CrimsonErrorCode.Io;
    public const int TOO_SMALL                = CrimsonErrorCode.TooSmall;
    public const int BAD_MAGIC                = CrimsonErrorCode.BadMagic;
    public const int UNSUPPORTED_VERSION      = CrimsonErrorCode.UnsupportedVersion;
    public const int PAYLOAD_OUT_OF_RANGE     = CrimsonErrorCode.PayloadOutOfRange;
    public const int DECOMPRESS               = CrimsonErrorCode.Decompress;
    public const int BODY_PARSE               = CrimsonErrorCode.BodyParse;
    public const int OUT_OF_RANGE             = CrimsonErrorCode.OutOfRange;
    public const int BUFFER_TOO_SMALL         = CrimsonErrorCode.BufferTooSmall;
    public const int NOT_SCALAR               = CrimsonErrorCode.NotScalar;
    public const int LENGTH_MISMATCH          = CrimsonErrorCode.LengthMismatch;
    public const int WRITE_FAILED             = CrimsonErrorCode.WriteFailed;
    public const int NOT_NAVIGABLE            = CrimsonErrorCode.NotNavigable;
    public const int NOT_FOUND                = CrimsonErrorCode.NotFound;
    public const int LIST_VARIANT_UNSUPPORTED = CrimsonErrorCode.ListVariantUnsupported;
    public const int NOT_SCALAR_FIELD_KIND    = CrimsonErrorCode.NotScalarFieldKind;
    public const int MUTATION_INVALID         = CrimsonErrorCode.MutationInvalid;
    public const int NOT_INLINE_BYTES         = CrimsonErrorCode.NotInlineBytes;
    public const int BATCH_IN_PROGRESS        = CrimsonErrorCode.BatchInProgress;
    public const int BATCH_NOT_OPEN           = CrimsonErrorCode.BatchNotOpen;
    public const int NOT_OBJECT_LIST          = CrimsonErrorCode.NotObjectList;
    public const int TRANSPLANT_TYPE_MISSING  = CrimsonErrorCode.TransplantTypeMissing;
    public const int TEMPLATE_MISMATCH        = CrimsonErrorCode.TemplateMismatch;
    public const int LIST_PARTIALLY_DECODED   = CrimsonErrorCode.ListPartiallyDecoded;
    public const int ELEMENT_CLASS_MISMATCH   = CrimsonErrorCode.ElementClassMismatch;
    public const int HMAC_UNVERIFIED          = CrimsonErrorCode.HmacUnverified;
    public const int PANIC                    = CrimsonErrorCode.Panic;

    [StructLayout(LayoutKind.Sequential)]
    public struct CrimsonBlockInfo
    {
        public uint ClassIndex;
        public uint DataOffset;
        public uint DataSize;
        public uint FieldsPresent;
        public uint FieldsDecoded;
    }

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_load_from_file",
                   StringMarshalling = StringMarshalling.Utf8)]
    public static partial int LoadFromFile(string path, out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_free")]
    public static partial void Free(IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_get_version")]
    public static partial int GetVersion(CrimsonSaveHandle handle, out ushort value);

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_get_flags")]
    public static partial int GetFlags(CrimsonSaveHandle handle, out ushort value);

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_get_hmac_ok")]
    public static partial int GetHmacOk(CrimsonSaveHandle handle, out int value);

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_get_payload_size")]
    public static partial int GetPayloadSize(CrimsonSaveHandle handle, out uint value);

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_get_uncompressed_size")]
    public static partial int GetUncompressedSize(CrimsonSaveHandle handle, out uint value);

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_get_schema_type_count")]
    public static partial int GetSchemaTypeCount(CrimsonSaveHandle handle, out uint value);

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_get_toc_entry_count")]
    public static partial int GetTocEntryCount(CrimsonSaveHandle handle, out uint value);

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_get_block_count")]
    public static partial int GetBlockCount(CrimsonSaveHandle handle, out uint value);

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_get_block_info")]
    public static partial int GetBlockInfo(CrimsonSaveHandle handle, uint index, out CrimsonBlockInfo info);

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_get_block_class_name")]
    public static unsafe partial int GetBlockClassName(
        CrimsonSaveHandle handle, uint index, byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_get_block_json")]
    public static unsafe partial int GetBlockJson(
        CrimsonSaveHandle handle, uint index, byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_set_scalar_field_path")]
    public static unsafe partial int SetScalarFieldPath(
        CrimsonSaveHandle handle,
        uint blockIdx,
        PathStep* path,
        nuint pathLen,
        uint fieldIdx,
        byte* bytes,
        nuint bytesLen);

    /// <summary>
    /// Mirror of <c>CrimsonScalarBatchOp</c> in
    /// <c>vendor/crimson-rs/src/c_abi/mod.rs</c>. Layout-compatible
    /// repr(C) — passed across the FFI by pointer + length pair to
    /// <see cref="SetScalarFieldsBatch"/>.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct CrimsonScalarBatchOp
    {
        public uint BlockIdx;
        public uint FieldIdx;
        public PathStep* Path;
        public nuint PathLen;
        public byte* Bytes;
        public nuint BytesLen;
    }

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_set_scalar_fields_batch")]
    public static unsafe partial int SetScalarFieldsBatch(
        CrimsonSaveHandle handle,
        CrimsonScalarBatchOp* ops,
        nuint opCount,
        ref nuint failedOpIndex);

    /// <summary>
    /// Mirror of <c>CrimsonScalarPresentBatchOp</c> in
    /// <c>vendor/crimson-rs/src/c_abi/mod.rs</c>. Repr(C) — passed by
    /// pointer + length pair to <see cref="SetScalarFieldsPresentBatch"/>.
    /// <c>MakePresent</c> is i32 (not bool) on the Rust side; we use
    /// 0/1 for absent/present.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct CrimsonScalarPresentBatchOp
    {
        public uint BlockIdx;
        public uint FieldIdx;
        public PathStep* Path;
        public nuint PathLen;
        public int MakePresent;
        public byte* Bytes;
        public nuint BytesLen;
    }

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_set_scalar_fields_present_batch")]
    public static unsafe partial int SetScalarFieldsPresentBatch(
        CrimsonSaveHandle handle,
        CrimsonScalarPresentBatchOp* ops,
        nuint opCount,
        ref nuint failedOpIndex);

    /// <summary>
    /// Mirror of <c>CrimsonListRemoveBatchOp</c> in
    /// <c>vendor/crimson-rs/src/c_abi/mod.rs</c>. Repr(C).
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct CrimsonListRemoveBatchOp
    {
        public uint BlockIdx;
        public uint FieldIdx;
        public PathStep* Path;
        public nuint PathLen;
        public uint ElementIdx;
    }

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_list_remove_elements_batch")]
    public static unsafe partial int ListRemoveElementsBatch(
        CrimsonSaveHandle handle,
        CrimsonListRemoveBatchOp* ops,
        nuint opCount,
        ref nuint failedOpIndex);

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_dynamic_array_set_u32_elements")]
    public static unsafe partial int DynamicArraySetU32Elements(
        CrimsonSaveHandle handle,
        uint blockIdx,
        PathStep* path,
        nuint pathLen,
        uint fieldIdx,
        uint* newElements,
        nuint newCount);

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_dynamic_array_get_u32_elements")]
    public static unsafe partial int DynamicArrayGetU32Elements(
        CrimsonSaveHandle handle,
        uint blockIdx,
        PathStep* path,
        nuint pathLen,
        uint fieldIdx,
        uint* outBuf,
        nuint bufLen,
        out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_set_inline_bytes_field")]
    public static unsafe partial int SetInlineBytesField(
        CrimsonSaveHandle handle,
        uint blockIdx,
        PathStep* path,
        nuint pathLen,
        uint fieldIdx,
        byte* newBytes,
        nuint newBytesLen);

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_get_inline_bytes_field")]
    public static unsafe partial int GetInlineBytesField(
        CrimsonSaveHandle handle,
        uint blockIdx,
        PathStep* path,
        nuint pathLen,
        uint fieldIdx,
        byte* buf,
        nuint bufLen,
        out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_write_to_file",
                   StringMarshalling = StringMarshalling.Utf8)]
    public static partial int WriteToFile(CrimsonSaveHandle handle, string path);

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_set_allow_hmac_rewrap")]
    public static partial int SetAllowHmacRewrap(CrimsonSaveHandle handle, byte allow);

    // ── Length-changing edits ──────────────────────────────────────────────

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_list_remove_element")]
    public static unsafe partial int ListRemoveElement(
        CrimsonSaveHandle handle,
        uint blockIdx,
        PathStep* path,
        nuint pathLen,
        uint fieldIdx,
        uint elementIdx);

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_list_clone_element")]
    public static unsafe partial int ListCloneElement(
        CrimsonSaveHandle handle,
        uint blockIdx,
        PathStep* path,
        nuint pathLen,
        uint fieldIdx,
        uint srcElementIdx,
        uint dstElementIdx);

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_transplant_list_element")]
    public static unsafe partial int TransplantListElement(
        CrimsonSaveHandle targetHandle,
        uint targetBlockIdx,
        PathStep* targetPath,
        nuint targetPathLen,
        uint targetFieldIdx,
        uint insertAt,
        CrimsonSaveHandle sourceHandle,
        uint sourceBlockIdx,
        PathStep* sourcePath,
        nuint sourcePathLen,
        uint sourceFieldIdx,
        uint sourceElementIdx);

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_export_element_template")]
    public static unsafe partial int ExportElementTemplate(
        CrimsonSaveHandle handle,
        uint blockIdx,
        PathStep* path,
        nuint pathLen,
        uint fieldIdx,
        uint elementIdx,
        byte* buf,
        nuint bufLen,
        out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_list_insert_element_template")]
    public static unsafe partial int ListInsertElementTemplate(
        CrimsonSaveHandle handle,
        uint blockIdx,
        PathStep* path,
        nuint pathLen,
        uint fieldIdx,
        uint insertAt,
        byte* templateBytes,
        nuint templateLen,
        out uint droppedFields);

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_set_scalar_field_present")]
    public static unsafe partial int SetScalarFieldPresent(
        CrimsonSaveHandle handle,
        uint blockIdx,
        PathStep* path,
        nuint pathLen,
        uint fieldIdx,
        int presentFlag,
        byte* initBytes,
        nuint initLen);

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_set_object_list_present")]
    public static unsafe partial int SetObjectListPresent(
        CrimsonSaveHandle handle,
        uint blockIdx,
        PathStep* path,
        nuint pathLen,
        uint fieldIdx,
        int presentFlag);

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_make_empty_element_bytes")]
    public static unsafe partial int MakeEmptyElementBytes(
        CrimsonSaveHandle handle,
        uint classIndex,
        byte* buf,
        nuint bufLen,
        out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_list_insert_element")]
    public static unsafe partial int ListInsertElement(
        CrimsonSaveHandle handle,
        uint blockIdx,
        PathStep* path,
        nuint pathLen,
        uint fieldIdx,
        uint insertAt,
        byte* bytes,
        nuint bytesLen);

    // ── Mutation-version counter ────────────────────────────────────────────
    //
    // A u64 that only moves forward: every mutation through the C ABI
    // advances it (each op inside a deferred batch too), a commit advances
    // it again, and so does an abort that had changed anything. Pure reads
    // (LoadBlockDetails, snapshot listings) leave it alone. Compare two
    // readings for an O(1) "has anything changed" check; never assume a
    // step size.

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_get_mutation_version")]
    public static partial int GetMutationVersion(CrimsonSaveHandle handle, out ulong outVersion);

    // ── Deferred-redecode batch (suspend per-call decode_blocks) ────────────
    //
    // Transactional wrapper that lets bulk-mutation flows collapse N
    // per-op encode + parse + decode_blocks cycles into ONE on the
    // matching end_*. The motivating consumer is the "Complete All
    // Held Sealed Abyss Artifact Challenges" sweep — 3 length-changing
    // calls × 141 challenges ≈ 423 re-decodes (~10s) collapses to 1
    // (~0.1s). See vendor/crimson-rs/docs/save-deferred-redecode.md.
    //
    // Contract:
    //  - begin_*: no nesting. Returns BATCH_IN_PROGRESS if a batch is
    //    already open on this handle.
    //  - end_*: commits the accumulated tree. Returns MUTATION_INVALID
    //    on encode/re-parse failure (handle is auto-rolled-back to
    //    pre-begin state).
    //  - abort_*: discards every in-batch mutation.
    //  - mutation_version never moves back: see
    //    ISaveLoader.GetMutationVersion.
    //  - write_to_file is rejected with BATCH_IN_PROGRESS while a
    //    batch is open — caller must end_* / abort_* first.
    //  - Reads (get_block_json / list_inventory_items / etc.) work
    //    normally during a batch (see the in-progress tree).

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_begin_deferred_redecode")]
    public static partial int BeginDeferredRedecode(CrimsonSaveHandle handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_end_deferred_redecode")]
    public static partial int EndDeferredRedecode(CrimsonSaveHandle handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_abort_deferred_redecode")]
    public static partial int AbortDeferredRedecode(CrimsonSaveHandle handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_is_deferred_redecode_open")]
    public static partial int IsDeferredRedecodeOpen(CrimsonSaveHandle handle, out int outOpen);

    // ── Inventory flat enumeration ──────────────────────────────────────────
    //
    // Single-FFI walk of every `_inventoryList[N]._itemList[M]` slot
    // across every InventorySaveData block. 48-byte repr(C) records,
    // blittable to C# InventoryItemRecord. The third out-param is the
    // mutation-version snapshot — callers pair it with the records so
    // a later GetMutationVersion call detects staleness.

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_list_inventory_items")]
    public static unsafe partial int ListInventoryItems(
        CrimsonSaveHandle handle,
        InventoryItemRecord* outRecords,
        nuint capacityRecords,
        out nuint outCountRecords,
        out ulong outVersion);

    // ── Cross-container item flat enumeration ───────────────────────────────
    //
    // Single-FFI walk of every player-relevant item slot across five
    // container kinds (ActiveEquip / ActiveUseReserve / Inventory /
    // MercenaryEquip / MercenaryInventory). 64-byte repr(C) records,
    // blittable to C# ItemRecord. The third out-param is the
    // mutation-version snapshot — callers pair it with the records so
    // a later GetMutationVersion call detects staleness.
    //
    // Replaces / supersedes ListInventoryItems for editors that need
    // equipped gear or mercenary-side items. The two ABIs coexist —
    // ListInventoryItems is retained for callers that only care about
    // the inventory bags (e.g. the dye/sockets editors' v1 walkers
    // before they were rewritten).

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_list_all_items")]
    public static unsafe partial int ListAllItems(
        CrimsonSaveHandle handle,
        ItemRecord* outRecords,
        nuint capacityRecords,
        out nuint outCountRecords,
        out ulong outVersion);

    // ── Positioned-entity enumeration (world-map plotting) ──────────────────
    //
    // Yields every save-side positioned entity (active char + present-
    // _spawnPosition mercenaries + present-_transform field gimmicks).
    // 56-byte repr(C) records, blittable to PositionedEntityRecord.
    // pos_x/y/z are already in the global frame — apply the documented
    // basemap affine for pixel coords (see vendor/crimson-rs/docs/
    // worldmap-plotting.md). Same two-call buffer-dance + version-stamp
    // shape as ListAllItems.

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_list_field_positions")]
    public static unsafe partial int ListFieldPositions(
        CrimsonSaveHandle handle,
        PositionedEntityRecord* outRecords,
        nuint capacityRecords,
        out nuint outCountRecords,
        out ulong outVersion);

    // ── CharacterKey reference flat enumeration ─────────────────────────────
    //
    // Walks every top-level block + descends into ObjectList / Locator
    // children, emitting one 16-byte repr(C) record per schema-tagged
    // CharacterKey occurrence (scalar or DynamicArray element). The
    // third out-param is the mutation-version snapshot — callers pair
    // it with the records so a later GetMutationVersion call detects
    // staleness.

    [LibraryImport(LibraryName, EntryPoint = "crimson_save_list_character_refs")]
    public static unsafe partial int ListCharacterRefs(
        CrimsonSaveHandle handle,
        CharacterRefRecord* outRecords,
        nuint capacityRecords,
        out nuint outCountRecords,
        out ulong outVersion);
}
