using System.Runtime.InteropServices;

namespace CrimsonAtomtic.RustInterop;

/// <summary>Dye tables and the item-to-prefab join.</summary>
internal static partial class NativeMethods
{
    // ── DyeColorGroupInfo bridge (dyecolorgroupinfo.pabgb + .pabgh) ─────────
    //
    // Resolves DyeColorGroupInfoKey (u32) → named color group
    // ("Her_Color_Group_I", "Dem_Color_Group_I/II/III", …). 10 rows
    // in 1.07. Drives the Dye editor's color-group dropdown.

    [LibraryImport(LibraryName, EntryPoint = "crimson_dye_color_group_info_load_from_bytes")]
    public static unsafe partial int DyeColorGroupInfoLoadFromBytes(
        byte* pabgb, nuint pabgbLen, byte* pabgh, nuint pabghLen, out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_dye_color_group_info_free")]
    public static partial void DyeColorGroupInfoFree(IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_dye_color_group_info_entry_count")]
    public static partial int DyeColorGroupInfoEntryCount(
        CrimsonDyeColorGroupInfoHandle handle, out uint count);

    [LibraryImport(LibraryName, EntryPoint = "crimson_dye_color_group_info_lookup_name")]
    public static unsafe partial int DyeColorGroupInfoLookupName(
        CrimsonDyeColorGroupInfoHandle handle, uint colorGroupKey,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_dye_color_group_info_get_entry")]
    public static unsafe partial int DyeColorGroupInfoGetEntry(
        CrimsonDyeColorGroupInfoHandle handle, uint idx, out uint outKey,
        byte* buf, nuint bufLen, out nuint required);

    // Palette accessors — the dye picker is a 109-position grid per
    // theme (9 grayscale + 10×10 chromatic), NOT freeform RGB. The
    // CRIMSON-DESERT-SAVE-EDITOR's free-form RGB sliders were wrong; the
    // engine constrains visible colors to the palette positions. Per
    // vendor/crimson-rs/docs/dye-editor-scope.md §"Recommended C#
    // editor UX".

    [LibraryImport(LibraryName, EntryPoint = "crimson_dye_color_group_info_palette_size")]
    public static partial int DyeColorGroupInfoPaletteSize(
        CrimsonDyeColorGroupInfoHandle handle, uint colorGroupKey, out uint outCount);

    [LibraryImport(LibraryName, EntryPoint = "crimson_dye_color_group_info_palette_at")]
    public static partial int DyeColorGroupInfoPaletteAt(
        CrimsonDyeColorGroupInfoHandle handle, uint colorGroupKey, uint positionIdx,
        out byte outR, out byte outG, out byte outB, out byte outA);

    // 2.06: the KnowledgeKey of a palette position's inline CheckKnowledge
    //. NOT_FOUND = unknown group / no condition,
    // OUT_OF_RANGE = past the palette, UNSUPPORTED_VERSION = pre-2.06 record.
    [LibraryImport(LibraryName, EntryPoint = "crimson_dye_color_group_info_palette_knowledge_at")]
    public static partial int DyeColorGroupInfoPaletteKnowledgeAt(
        CrimsonDyeColorGroupInfoHandle handle, uint colorGroupKey, uint position,
        out uint outKnowledgeKey);

    // The theme's localized name ("Hernandian Dye") in the PALOC's language.
    [LibraryImport(LibraryName, EntryPoint = "crimson_dye_color_group_info_lookup_display_name")]
    public static unsafe partial int DyeColorGroupInfoLookupDisplayName(
        CrimsonDyeColorGroupInfoHandle handle, CrimsonPalocHandle paloc, uint colorGroupKey,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_dye_color_group_info_position_for_rgb")]
    public static partial int DyeColorGroupInfoPositionForRgb(
        CrimsonDyeColorGroupInfoHandle handle, uint colorGroupKey,
        byte r, byte g, byte b, out uint outPosition);

    // ── PartPrefabDyeTexturePalleteInfo bridge ──────────────────────────────
    //
    // Resolves PartPrefabDyeTexturePalleteKey (u16, widened to u32 in
    // the bridge) → material tier with 2–3 sub-records each carrying
    // material name ("cloth"/"leather"/"metal"/…) + icon DDS path +
    // texture DDS path + optional variant. 11 rows (keys 0..10) in
    // 1.07. Drives the Dye editor's material dropdown.

    [LibraryImport(LibraryName,
        EntryPoint = "crimson_part_prefab_dye_texture_pallete_load_from_bytes")]
    public static unsafe partial int PartPrefabDyeTexturePalleteLoadFromBytes(
        byte* pabgb, nuint pabgbLen, byte* pabgh, nuint pabghLen, out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_part_prefab_dye_texture_pallete_free")]
    public static partial void PartPrefabDyeTexturePalleteFree(IntPtr handle);

    [LibraryImport(LibraryName,
        EntryPoint = "crimson_part_prefab_dye_texture_pallete_entry_count")]
    public static partial int PartPrefabDyeTexturePalleteEntryCount(
        CrimsonPartPrefabDyeTexturePalleteHandle handle, out uint count);

    [LibraryImport(LibraryName,
        EntryPoint = "crimson_part_prefab_dye_texture_pallete_lookup_sub_count")]
    public static partial int PartPrefabDyeTexturePalleteLookupSubCount(
        CrimsonPartPrefabDyeTexturePalleteHandle handle, uint paletteKey, out uint count);

    [LibraryImport(LibraryName,
        EntryPoint = "crimson_part_prefab_dye_texture_pallete_lookup_sub_material_name")]
    public static unsafe partial int PartPrefabDyeTexturePalleteLookupSubMaterialName(
        CrimsonPartPrefabDyeTexturePalleteHandle handle, uint paletteKey, uint subIdx,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName,
        EntryPoint = "crimson_part_prefab_dye_texture_pallete_lookup_sub_icon_path")]
    public static unsafe partial int PartPrefabDyeTexturePalleteLookupSubIconPath(
        CrimsonPartPrefabDyeTexturePalleteHandle handle, uint paletteKey, uint subIdx,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName,
        EntryPoint = "crimson_part_prefab_dye_texture_pallete_lookup_sub_texture_path")]
    public static unsafe partial int PartPrefabDyeTexturePalleteLookupSubTexturePath(
        CrimsonPartPrefabDyeTexturePalleteHandle handle, uint paletteKey, uint subIdx,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName,
        EntryPoint = "crimson_part_prefab_dye_texture_pallete_lookup_sub_variant_name")]
    public static unsafe partial int PartPrefabDyeTexturePalleteLookupSubVariantName(
        CrimsonPartPrefabDyeTexturePalleteHandle handle, uint paletteKey, uint subIdx,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName,
        EntryPoint = "crimson_part_prefab_dye_texture_pallete_lookup_sub_variant_value")]
    public static partial int PartPrefabDyeTexturePalleteLookupSubVariantValue(
        CrimsonPartPrefabDyeTexturePalleteHandle handle, uint paletteKey, uint subIdx,
        out float value);

    [LibraryImport(LibraryName,
        EntryPoint = "crimson_part_prefab_dye_texture_pallete_get_entry_key")]
    public static partial int PartPrefabDyeTexturePalleteGetEntryKey(
        CrimsonPartPrefabDyeTexturePalleteHandle handle, uint idx, out uint outKey);

    // ── PartPrefabDyeSlotInfo bridge ────────────────────────────────────────
    //
    // PartPrefabKey (u32) → per-prefab slot count + per-slot default
    // material / mask / tail-name detail. Unused by the editor: reaching a
    // prefab from an item needs the _itemKey → _partPrefabKey
    // cross-reference (see NativePartPrefabDyeSlotInfoCatalog).

    [LibraryImport(LibraryName, EntryPoint = "crimson_part_prefab_dye_slot_info_load_from_bytes")]
    public static unsafe partial int PartPrefabDyeSlotInfoLoadFromBytes(
        byte* pabgb, nuint pabgbLen, byte* pabgh, nuint pabghLen, out IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_part_prefab_dye_slot_info_free")]
    public static partial void PartPrefabDyeSlotInfoFree(IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_part_prefab_dye_slot_info_entry_count")]
    public static partial int PartPrefabDyeSlotInfoEntryCount(
        CrimsonPartPrefabDyeSlotInfoHandle handle, out uint count);

    // Union of the prefab's slot (and extra-layer) masks as a bitset: bit n
    // = dye slot n, i.e. the _dyeSlotNo values the item offers (2.01+ rule).
    [LibraryImport(LibraryName,
        EntryPoint = "crimson_part_prefab_dye_slot_info_lookup_dye_slot_bits")]
    public static partial int PartPrefabDyeSlotInfoLookupDyeSlotBits(
        CrimsonPartPrefabDyeSlotInfoHandle handle, uint prefabKey, out uint bits);

    // Default material name of a dye slot number ("cloth"/"leather"/"metal";
    // "" if unnamed; OUT_OF_RANGE when no channel uses that number).
    [LibraryImport(LibraryName,
        EntryPoint = "crimson_part_prefab_dye_slot_info_lookup_dye_slot_material")]
    public static unsafe partial int PartPrefabDyeSlotInfoLookupDyeSlotMaterial(
        CrimsonPartPrefabDyeSlotInfoHandle handle, uint prefabKey, uint dyeSlotNo,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName,
        EntryPoint = "crimson_part_prefab_dye_slot_info_lookup_slot_count")]
    public static partial int PartPrefabDyeSlotInfoLookupSlotCount(
        CrimsonPartPrefabDyeSlotInfoHandle handle, uint prefabKey, out uint count);

    [LibraryImport(LibraryName,
        EntryPoint = "crimson_part_prefab_dye_slot_info_lookup_prefab_name")]
    public static unsafe partial int PartPrefabDyeSlotInfoLookupPrefabName(
        CrimsonPartPrefabDyeSlotInfoHandle handle, uint prefabKey,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName,
        EntryPoint = "crimson_part_prefab_dye_slot_info_lookup_slot_default_material")]
    public static unsafe partial int PartPrefabDyeSlotInfoLookupSlotDefaultMaterial(
        CrimsonPartPrefabDyeSlotInfoHandle handle, uint prefabKey, uint slotIdx, uint matIdx,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName,
        EntryPoint = "crimson_part_prefab_dye_slot_info_lookup_slot_tail_name")]
    public static unsafe partial int PartPrefabDyeSlotInfoLookupSlotTailName(
        CrimsonPartPrefabDyeSlotInfoHandle handle, uint prefabKey, uint slotIdx,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName,
        EntryPoint = "crimson_part_prefab_dye_slot_info_lookup_slot_mat_indices")]
    public static unsafe partial int PartPrefabDyeSlotInfoLookupSlotMatIndices(
        CrimsonPartPrefabDyeSlotInfoHandle handle, uint prefabKey, uint slotIdx,
        byte* outIndices);


    // 1.13 "expanded dyeable equipment" — a slot's optional second
    // (extra) material/dye layer (DyeExtraLayer). extra_layer_count is 0
    // on 1.07-1.12 rows and unaffected 1.13 slots, 1 on the new gear;
    // layer_idx past the count returns OUT_OF_RANGE (-10).

    [LibraryImport(LibraryName,
        EntryPoint = "crimson_part_prefab_dye_slot_info_lookup_slot_extra_layer_count")]
    public static partial int PartPrefabDyeSlotInfoLookupSlotExtraLayerCount(
        CrimsonPartPrefabDyeSlotInfoHandle handle, uint prefabKey, uint slotIdx,
        out uint count);

    [LibraryImport(LibraryName,
        EntryPoint = "crimson_part_prefab_dye_slot_info_lookup_slot_extra_layer_material")]
    public static unsafe partial int PartPrefabDyeSlotInfoLookupSlotExtraLayerMaterial(
        CrimsonPartPrefabDyeSlotInfoHandle handle, uint prefabKey, uint slotIdx,
        uint layerIdx, uint matIdx, byte* buf, nuint bufLen, out nuint required);


    [LibraryImport(LibraryName,
        EntryPoint = "crimson_part_prefab_dye_slot_info_lookup_slot_extra_layer_flag")]
    public static partial int PartPrefabDyeSlotInfoLookupSlotExtraLayerFlag(
        CrimsonPartPrefabDyeSlotInfoHandle handle, uint prefabKey, uint slotIdx,
        uint layerIdx, out byte outFlag);

    [LibraryImport(LibraryName, EntryPoint = "crimson_part_prefab_dye_slot_info_get_entry_key")]
    public static partial int PartPrefabDyeSlotInfoGetEntryKey(
        CrimsonPartPrefabDyeSlotInfoHandle handle, uint idx, out uint outKey);

    // ── item_part_prefab join (iteminfo + stringinfo + partprefabdyeslotinfo) ─
    //
    // Replaces CRIMSON-DESERT-SAVE-EDITOR's hand-maintained dye_slot_counts.json end-to-
    // end. ItemKey → PartPrefabKey traversal is precomputed at load time;
    // ResolveDyeSlotCount is the one-shot "how many dye slots?" wrapper that
    // chains the partprefabdyeslotinfo lookup. See
    // vendor/crimson-rs/src/c_abi/item_part_prefab.rs.

    [LibraryImport(LibraryName, EntryPoint = "crimson_item_part_prefab_load_from_bytes")]
    public static unsafe partial int ItemPartPrefabLoadFromBytes(
        byte* iteminfoPabgb, nuint iteminfoLen,
        byte* stringinfoPabgb, nuint stringinfoLen,
        byte* partprefabPabgb, nuint partprefabPabgbLen,
        byte* partprefabPabgh, nuint partprefabPabghLen,
        out IntPtr handle);

    // The join through each item's .prefab files (group 0009): every mesh the
    // outfit lists, so body-type armour resolves too.
    [LibraryImport(LibraryName, EntryPoint = "crimson_item_part_prefab_load_from_bytes_with_prefab_pamt",
                   StringMarshalling = StringMarshalling.Utf8)]
    public static unsafe partial int ItemPartPrefabLoadFromBytesWithPrefabPamt(
        byte* iteminfoPabgb, nuint iteminfoLen,
        byte* stringinfoPabgb, nuint stringinfoLen,
        byte* partprefabPabgb, nuint partprefabPabgbLen,
        byte* partprefabPabgh, nuint partprefabPabghLen,
        string prefabPamtPath,
        out IntPtr handle);

    // Merge a DLC's items into the prefab-mesh join (atomic: a failure leaves
    // the handle unchanged). dlcPrefabPamtPath = <game>/dlc/<name>/0009/0.pamt.
    [LibraryImport(LibraryName, EntryPoint = "crimson_item_part_prefab_merge_dlc_from_bytes",
                   StringMarshalling = StringMarshalling.Utf8)]
    public static unsafe partial int ItemPartPrefabMergeDlcFromBytes(
        CrimsonItemPartPrefabHandle handle,
        byte* iteminfoPabgb, nuint iteminfoLen,
        byte* stringinfoPabgb, nuint stringinfoLen,
        string? dlcPrefabPamtPath,
        out uint added);

    // Union of an item's dye slot numbers over its meshes (tribeGender null =
    // every body type). NOT_FOUND when the item has no dye rows.
    [LibraryImport(LibraryName, EntryPoint = "crimson_item_part_prefab_lookup_dye_slot_bits",
                   StringMarshalling = StringMarshalling.Utf8)]
    public static partial int ItemPartPrefabLookupDyeSlotBits(
        CrimsonItemPartPrefabHandle handle, uint itemKey, string? tribeGender, out uint bits);

    // Default material of an item's dye slot ("" unnamed; OUT_OF_RANGE unused).
    [LibraryImport(LibraryName, EntryPoint = "crimson_item_part_prefab_lookup_dye_slot_material",
                   StringMarshalling = StringMarshalling.Utf8)]
    public static unsafe partial int ItemPartPrefabLookupDyeSlotMaterial(
        CrimsonItemPartPrefabHandle handle, uint itemKey, string? tribeGender, byte dyeSlotNo,
        byte* buf, nuint bufLen, out nuint required);

    [LibraryImport(LibraryName, EntryPoint = "crimson_item_part_prefab_free")]
    public static partial void ItemPartPrefabFree(IntPtr handle);

    [LibraryImport(LibraryName, EntryPoint = "crimson_item_part_prefab_resolved_item_count")]
    public static partial int ItemPartPrefabResolvedItemCount(
        CrimsonItemPartPrefabHandle handle, out uint count);

    [LibraryImport(LibraryName, EntryPoint = "crimson_item_part_prefab_lookup_count")]
    public static partial int ItemPartPrefabLookupCount(
        CrimsonItemPartPrefabHandle handle, uint itemKey, out uint count);

    [LibraryImport(LibraryName, EntryPoint = "crimson_item_part_prefab_lookup_key_at")]
    public static partial int ItemPartPrefabLookupKeyAt(
        CrimsonItemPartPrefabHandle handle, uint itemKey, uint idx, out uint outKey);

    [LibraryImport(LibraryName, EntryPoint = "crimson_item_part_prefab_resolve_dye_slot_count")]
    public static partial int ItemPartPrefabResolveDyeSlotCount(
        CrimsonItemPartPrefabHandle ipp,
        CrimsonPartPrefabDyeSlotInfoHandle slotInfo,
        uint itemKey,
        out uint outSlotCount,
        out uint outResolveSource);
}
