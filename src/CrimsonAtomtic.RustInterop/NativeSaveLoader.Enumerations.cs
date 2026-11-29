namespace CrimsonAtomtic.RustInterop;

/// <summary>
/// Flat listings over the whole save.
/// </summary>
public sealed partial class NativeSaveLoader
{
    public IReadOnlyList<InventoryItemRecord> ListInventoryItems(out ulong version)
    {
        var cached = RequireLoaded(nameof(ListInventoryItems));
        // Two-call shape: first probes count + version, second fills
        // the typed buffer. The Rust side returns OK (not
        // BUFFER_TOO_SMALL) when the save has zero items — handle that
        // case without a second call.
        unsafe
        {
            nuint count = 0;
            ulong v = 0;
            int rc = NativeMethods.ListInventoryItems(
                cached, null, 0, out count, out v);
            if (rc == NativeMethods.OK && count == 0)
            {
                version = v;
                return Array.Empty<InventoryItemRecord>();
            }
            if (rc != NativeMethods.BUFFER_TOO_SMALL)
            {
                throw new CrimsonSaveException(rc,
                    $"crimson_save_list_inventory_items size query failed: {ErrorName(rc)}");
            }
            var buf = new InventoryItemRecord[checked((int)count)];
            nuint filled;
            fixed (InventoryItemRecord* p = buf)
            {
                rc = NativeMethods.ListInventoryItems(
                    cached, p, count, out filled, out v);
            }
            if (rc == NativeMethods.BUFFER_TOO_SMALL)
            {
                // The list grew between the size query and the fill (an edit
                // on another thread); a partial list would be a wrong one.
                throw new CrimsonSaveException(rc, "The save changed while it was being listed; list it again.");
            }
            if (rc != NativeMethods.OK)
            {
                throw new CrimsonSaveException(rc,
                    $"crimson_save_list_inventory_items fill failed: {ErrorName(rc)}");
            }
            version = v;
            // The list shrank in between: the tail holds no records.
            return filled < (nuint)buf.Length ? buf[..(int)filled] : buf;
        }
    }

    public IReadOnlyList<ItemRecord> ListAllItems(out ulong version)
    {
        var cached = RequireLoaded(nameof(ListAllItems));
        // Same two-call buffer dance as ListInventoryItems.
        unsafe
        {
            nuint count = 0;
            ulong v = 0;
            int rc = NativeMethods.ListAllItems(
                cached, null, 0, out count, out v);
            if (rc == NativeMethods.OK && count == 0)
            {
                version = v;
                return Array.Empty<ItemRecord>();
            }
            if (rc != NativeMethods.BUFFER_TOO_SMALL)
            {
                throw new CrimsonSaveException(rc,
                    $"crimson_save_list_all_items size query failed: {ErrorName(rc)}");
            }
            var buf = new ItemRecord[checked((int)count)];
            nuint filled;
            fixed (ItemRecord* p = buf)
            {
                rc = NativeMethods.ListAllItems(
                    cached, p, count, out filled, out v);
            }
            if (rc == NativeMethods.BUFFER_TOO_SMALL)
            {
                // The list grew between the size query and the fill (an edit
                // on another thread); a partial list would be a wrong one.
                throw new CrimsonSaveException(rc, "The save changed while it was being listed; list it again.");
            }
            if (rc != NativeMethods.OK)
            {
                throw new CrimsonSaveException(rc,
                    $"crimson_save_list_all_items fill failed: {ErrorName(rc)}");
            }
            version = v;
            // The list shrank in between: the tail holds no records.
            return filled < (nuint)buf.Length ? buf[..(int)filled] : buf;
        }
    }

    public IReadOnlyList<PositionedEntityRecord> ListFieldPositions(out ulong version)
    {
        var cached = RequireLoaded(nameof(ListFieldPositions));
        // Same two-call buffer-dance shape as ListAllItems.
        unsafe
        {
            nuint count = 0;
            ulong v = 0;
            int rc = NativeMethods.ListFieldPositions(
                cached, null, 0, out count, out v);
            if (rc == NativeMethods.OK && count == 0)
            {
                version = v;
                return Array.Empty<PositionedEntityRecord>();
            }
            if (rc != NativeMethods.BUFFER_TOO_SMALL)
            {
                throw new CrimsonSaveException(rc,
                    $"crimson_save_list_field_positions size query failed: {ErrorName(rc)}");
            }
            var buf = new PositionedEntityRecord[checked((int)count)];
            nuint filled;
            fixed (PositionedEntityRecord* p = buf)
            {
                rc = NativeMethods.ListFieldPositions(
                    cached, p, count, out filled, out v);
            }
            if (rc == NativeMethods.BUFFER_TOO_SMALL)
            {
                // The list grew between the size query and the fill (an edit
                // on another thread); a partial list would be a wrong one.
                throw new CrimsonSaveException(rc, "The save changed while it was being listed; list it again.");
            }
            if (rc != NativeMethods.OK)
            {
                throw new CrimsonSaveException(rc,
                    $"crimson_save_list_field_positions fill failed: {ErrorName(rc)}");
            }
            version = v;
            // The list shrank in between: the tail holds no records.
            return filled < (nuint)buf.Length ? buf[..(int)filled] : buf;
        }
    }

    /// <summary>
    /// Flat-list every <c>CharacterKey</c>-typed scalar (and every
    /// element of <c>DynamicArray&lt;CharacterKey&gt;</c>) across every
    /// top-level block + every ObjectList / Locator descendant in the
    /// currently-loaded save. Mirror of <see cref="ListInventoryItems"/>:
    /// two-call buffer dance, version-stamped for staleness detection.
    /// </summary>
    public IReadOnlyList<CharacterRefRecord> ListCharacterRefs(out ulong version)
    {
        var cached = RequireLoaded(nameof(ListCharacterRefs));
        unsafe
        {
            nuint count = 0;
            ulong v = 0;
            int rc = NativeMethods.ListCharacterRefs(
                cached, null, 0, out count, out v);
            if (rc == NativeMethods.OK && count == 0)
            {
                version = v;
                return Array.Empty<CharacterRefRecord>();
            }
            if (rc != NativeMethods.BUFFER_TOO_SMALL)
            {
                throw new CrimsonSaveException(rc,
                    $"crimson_save_list_character_refs size query failed: {ErrorName(rc)}");
            }
            var buf = new CharacterRefRecord[checked((int)count)];
            nuint filled;
            fixed (CharacterRefRecord* p = buf)
            {
                rc = NativeMethods.ListCharacterRefs(
                    cached, p, count, out filled, out v);
            }
            if (rc == NativeMethods.BUFFER_TOO_SMALL)
            {
                // The list grew between the size query and the fill (an edit
                // on another thread); a partial list would be a wrong one.
                throw new CrimsonSaveException(rc, "The save changed while it was being listed; list it again.");
            }
            if (rc != NativeMethods.OK)
            {
                throw new CrimsonSaveException(rc,
                    $"crimson_save_list_character_refs fill failed: {ErrorName(rc)}");
            }
            version = v;
            // The list shrank in between: the tail holds no records.
            return filled < (nuint)buf.Length ? buf[..(int)filled] : buf;
        }
    }
}
