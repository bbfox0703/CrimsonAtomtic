namespace CrimsonAtomtic.RustInterop;

/// <summary>
/// Length-changing edits.
/// </summary>
public sealed partial class NativeSaveLoader
{
    // ── Length-changing edits ──────────────────────────────────────────────

    public void ListRemoveElement(
        int blockIndex,
        ReadOnlySpan<PathStep> path,
        int fieldIndex,
        int elementIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(blockIndex);
        ArgumentOutOfRangeException.ThrowIfNegative(fieldIndex);
        ArgumentOutOfRangeException.ThrowIfNegative(elementIndex);

        var cached = RequireLoaded(nameof(ListRemoveElement));
        unsafe
        {
            fixed (PathStep* pPath = path)
            {
                var rc = NativeMethods.ListRemoveElement(
                    cached,
                    (uint)blockIndex,
                    pPath,
                    (nuint)path.Length,
                    (uint)fieldIndex,
                    (uint)elementIndex);
                if (rc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(rc,
                        $"crimson_save_list_remove_element(block={blockIndex}, path_len={path.Length}, " +
                        $"field={fieldIndex}, element={elementIndex}) failed: {ErrorName(rc)}");
                }
            }
        }
        MarkStructuralEdit();
    }

    public void ListCloneElement(
        int blockIndex,
        ReadOnlySpan<PathStep> path,
        int fieldIndex,
        int sourceIndex,
        int destinationIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(blockIndex);
        ArgumentOutOfRangeException.ThrowIfNegative(fieldIndex);
        ArgumentOutOfRangeException.ThrowIfNegative(sourceIndex);
        ArgumentOutOfRangeException.ThrowIfNegative(destinationIndex);

        var cached = RequireLoaded(nameof(ListCloneElement));
        unsafe
        {
            fixed (PathStep* pPath = path)
            {
                var rc = NativeMethods.ListCloneElement(
                    cached,
                    (uint)blockIndex,
                    pPath,
                    (nuint)path.Length,
                    (uint)fieldIndex,
                    (uint)sourceIndex,
                    (uint)destinationIndex);
                if (rc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(rc,
                        $"crimson_save_list_clone_element(block={blockIndex}, path_len={path.Length}, " +
                        $"field={fieldIndex}, src={sourceIndex}, dst={destinationIndex}) failed: {ErrorName(rc)}");
                }
            }
        }
        MarkStructuralEdit();
    }

    /// <summary>
    /// Graft an <c>object_list</c> element from <paramref name="source"/>
    /// (a separately-loaded save) into this save's list, remapping the
    /// element's embedded schema type-indices by class name. Both saves
    /// must share the same field definitions (same game version). Wraps
    /// <c>crimson_save_transplant_list_element</c>.
    /// </summary>
    public void TransplantListElement(
        ISaveLoader source,
        int targetBlockIndex,
        ReadOnlySpan<PathStep> targetPath,
        int targetFieldIndex,
        int insertAt,
        int sourceBlockIndex,
        ReadOnlySpan<PathStep> sourcePath,
        int sourceFieldIndex,
        int sourceElementIndex)
    {
        ArgumentNullException.ThrowIfNull(source);
        // The native transplant FFI reaches into the source's decoded
        // handle, so the source must be a NativeSaveLoader (the only
        // ISaveLoader that owns one).
        if (source is not NativeSaveLoader sourceNative)
        {
            throw new ArgumentException(
                $"TransplantListElement requires a {nameof(NativeSaveLoader)} source; "
                + $"got {source.GetType().Name}.",
                nameof(source));
        }
        // crimson-rs accepts the same handle as source and target (it copies
        // the source element before mutating), so an element can move between
        // lists of one save.
        ArgumentOutOfRangeException.ThrowIfNegative(targetBlockIndex);
        ArgumentOutOfRangeException.ThrowIfNegative(targetFieldIndex);
        ArgumentOutOfRangeException.ThrowIfNegative(insertAt);
        ArgumentOutOfRangeException.ThrowIfNegative(sourceBlockIndex);
        ArgumentOutOfRangeException.ThrowIfNegative(sourceFieldIndex);
        ArgumentOutOfRangeException.ThrowIfNegative(sourceElementIndex);

        var target = RequireLoaded(nameof(TransplantListElement));
        var src = sourceNative.RequireLoaded(nameof(TransplantListElement));
        unsafe
        {
            fixed (PathStep* pTarget = targetPath)
            fixed (PathStep* pSource = sourcePath)
            {
                var rc = NativeMethods.TransplantListElement(
                    target,
                    (uint)targetBlockIndex,
                    pTarget,
                    (nuint)targetPath.Length,
                    (uint)targetFieldIndex,
                    (uint)insertAt,
                    src,
                    (uint)sourceBlockIndex,
                    pSource,
                    (nuint)sourcePath.Length,
                    (uint)sourceFieldIndex,
                    (uint)sourceElementIndex);
                if (rc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(rc,
                        $"crimson_save_transplant_list_element(targetBlock={targetBlockIndex}, " +
                        $"insertAt={insertAt}, sourceBlock={sourceBlockIndex}, " +
                        $"sourceElem={sourceElementIndex}) failed: {ErrorName(rc)}");
                }
            }
        }
        MarkStructuralEdit();
    }

    public void SetScalarFieldPresent(
        int blockIndex,
        ReadOnlySpan<PathStep> path,
        int fieldIndex,
        bool makePresent,
        ReadOnlySpan<byte> initialBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(blockIndex);
        ArgumentOutOfRangeException.ThrowIfNegative(fieldIndex);

        var cached = RequireLoaded(nameof(SetScalarFieldPresent));
        unsafe
        {
            fixed (PathStep* pPath = path)
            fixed (byte* pInit = initialBytes)
            {
                var rc = NativeMethods.SetScalarFieldPresent(
                    cached,
                    (uint)blockIndex,
                    pPath,
                    (nuint)path.Length,
                    (uint)fieldIndex,
                    makePresent ? 1 : 0,
                    pInit,
                    (nuint)initialBytes.Length);
                if (rc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(rc,
                        $"crimson_save_set_scalar_field_present(block={blockIndex}, path_len={path.Length}, " +
                        $"field={fieldIndex}, present={makePresent}, bytes={initialBytes.Length}) failed: " +
                        $"{ErrorName(rc)}");
                }
            }
        }
        MarkStructuralEdit();
    }

    /// <summary>
    /// Toggle the presence of an <c>ObjectList</c> field. Closes the
    /// "add dye to undyed item" path: <c>makePresent=true</c> flips the
    /// mask bit + auto-materializes a <c>count=1</c> list with one
    /// default-empty element (element class copied from any sibling
    /// block of the same parent class with the field present).
    /// Caller drives the element's scalars via
    /// <see cref="SetScalarFieldPresent"/> /
    /// <see cref="SetScalarField(int, ReadOnlySpan{PathStep}, int, ReadOnlySpan{byte})"/>
    /// afterwards.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Error codes:
    /// <list type="bullet">
    ///   <item><c>NOT_OBJECT_LIST (-23)</c>: target field's schema
    ///     <c>meta_kind</c> isn't 6 or 7 (scalar / inline-bytes /
    ///     dynamic-array fields use different presence-toggle ABIs).</item>
    ///   <item><c>NOT_FOUND (-16)</c>: <c>makePresent=true</c> with
    ///     no sibling block in the save providing a template element.
    ///     UX: prompt the user to perform the equivalent action
    ///     in-game first (e.g. "dye one item") so the schema sample
    ///     becomes available.</item>
    /// </list>
    /// </para>
    /// <para>
    /// <c>makePresent=false</c> is byte-identical to never-present:
    /// the field's mask bit clears, existing elements are discarded.
    /// Round-trip-safe — present→absent→present yields the same
    /// default empty element each time.
    /// </para>
    /// <para>
    /// Full contract: <c>vendor/crimson-rs/docs/dye-editor-scope.md</c> §v2.
    /// </para>
    /// </remarks>
    public void SetObjectListPresent(
        int blockIndex,
        ReadOnlySpan<PathStep> path,
        int fieldIndex,
        bool makePresent)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(blockIndex);
        ArgumentOutOfRangeException.ThrowIfNegative(fieldIndex);

        var cached = RequireLoaded(nameof(SetObjectListPresent));
        unsafe
        {
            fixed (PathStep* pPath = path)
            {
                var rc = NativeMethods.SetObjectListPresent(
                    cached,
                    (uint)blockIndex,
                    pPath,
                    (nuint)path.Length,
                    (uint)fieldIndex,
                    makePresent ? 1 : 0);
                if (rc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(rc,
                        $"crimson_save_set_object_list_present(block={blockIndex}, path_len={path.Length}, " +
                        $"field={fieldIndex}, present={makePresent}) failed: {ErrorName(rc)}");
                }
            }
        }
        MarkStructuralEdit();
    }

    public byte[] MakeEmptyElementBytes(int classIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(classIndex);

        var cached = RequireLoaded(nameof(MakeEmptyElementBytes));
        nuint required = 0;
        unsafe
        {
            var sizeRc = NativeMethods.MakeEmptyElementBytes(
                cached, (uint)classIndex, null, 0, out required);
            if (sizeRc != NativeMethods.BUFFER_TOO_SMALL && sizeRc != NativeMethods.OK)
            {
                throw new CrimsonSaveException(sizeRc,
                    $"crimson_save_make_empty_element_bytes(class={classIndex}) size query failed: " +
                    $"{ErrorName(sizeRc)}");
            }
        }
        if (required == 0)
        {
            return Array.Empty<byte>();
        }

        var buf = new byte[(int)required];
        unsafe
        {
            fixed (byte* p = buf)
            {
                var rc = NativeMethods.MakeEmptyElementBytes(
                    cached, (uint)classIndex, p, (nuint)buf.Length, out _);
                if (rc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(rc,
                        $"crimson_save_make_empty_element_bytes(class={classIndex}) fill failed: " +
                        $"{ErrorName(rc)}");
                }
            }
        }
        return buf;
    }

    public byte[] ExportElementTemplate(
        int blockIndex,
        ReadOnlySpan<PathStep> path,
        int fieldIndex,
        int elementIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(blockIndex);
        ArgumentOutOfRangeException.ThrowIfNegative(fieldIndex);
        ArgumentOutOfRangeException.ThrowIfNegative(elementIndex);

        var cached = RequireLoaded(nameof(ExportElementTemplate));
        nuint required = 0;
        unsafe
        {
            fixed (PathStep* pPath = path)
            {
                var sizeRc = NativeMethods.ExportElementTemplate(
                    cached, (uint)blockIndex, pPath, (nuint)path.Length,
                    (uint)fieldIndex, (uint)elementIndex, null, 0, out required);
                if (sizeRc != NativeMethods.BUFFER_TOO_SMALL && sizeRc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(sizeRc,
                        $"crimson_save_export_element_template(block={blockIndex}, path_len={path.Length}, " +
                        $"field={fieldIndex}, element={elementIndex}) size query failed: {ErrorName(sizeRc)}");
                }
            }
        }

        var buf = new byte[(int)required];
        unsafe
        {
            fixed (PathStep* pPath = path)
            fixed (byte* p = buf)
            {
                var rc = NativeMethods.ExportElementTemplate(
                    cached, (uint)blockIndex, pPath, (nuint)path.Length,
                    (uint)fieldIndex, (uint)elementIndex, p, (nuint)buf.Length, out _);
                if (rc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(rc,
                        $"crimson_save_export_element_template(block={blockIndex}, path_len={path.Length}, " +
                        $"field={fieldIndex}, element={elementIndex}) fill failed: {ErrorName(rc)}");
                }
            }
        }
        return buf;
    }

    public int ListInsertElementTemplate(
        int blockIndex,
        ReadOnlySpan<PathStep> path,
        int fieldIndex,
        int insertAt,
        ReadOnlySpan<byte> templateBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(blockIndex);
        ArgumentOutOfRangeException.ThrowIfNegative(fieldIndex);
        ArgumentOutOfRangeException.ThrowIfNegative(insertAt);

        var cached = RequireLoaded(nameof(ListInsertElementTemplate));
        uint dropped;
        unsafe
        {
            fixed (PathStep* pPath = path)
            fixed (byte* pTemplate = templateBytes)
            {
                var rc = NativeMethods.ListInsertElementTemplate(
                    cached,
                    (uint)blockIndex,
                    pPath,
                    (nuint)path.Length,
                    (uint)fieldIndex,
                    (uint)insertAt,
                    pTemplate,
                    (nuint)templateBytes.Length,
                    out dropped);
                if (rc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(rc,
                        $"crimson_save_list_insert_element_template(block={blockIndex}, path_len={path.Length}, " +
                        $"field={fieldIndex}, insert_at={insertAt}, template={templateBytes.Length}) failed: " +
                        $"{ErrorName(rc)}");
                }
            }
        }
        MarkStructuralEdit();
        return (int)dropped;
    }

    public void ListInsertElement(
        int blockIndex,
        ReadOnlySpan<PathStep> path,
        int fieldIndex,
        int insertAt,
        ReadOnlySpan<byte> bytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(blockIndex);
        ArgumentOutOfRangeException.ThrowIfNegative(fieldIndex);
        ArgumentOutOfRangeException.ThrowIfNegative(insertAt);

        var cached = RequireLoaded(nameof(ListInsertElement));
        unsafe
        {
            fixed (PathStep* pPath = path)
            fixed (byte* pBytes = bytes)
            {
                var rc = NativeMethods.ListInsertElement(
                    cached,
                    (uint)blockIndex,
                    pPath,
                    (nuint)path.Length,
                    (uint)fieldIndex,
                    (uint)insertAt,
                    pBytes,
                    (nuint)bytes.Length);
                if (rc != NativeMethods.OK)
                {
                    throw new CrimsonSaveException(rc,
                        $"crimson_save_list_insert_element(block={blockIndex}, path_len={path.Length}, " +
                        $"field={fieldIndex}, insert_at={insertAt}, bytes={bytes.Length}) failed: " +
                        $"{ErrorName(rc)}");
                }
            }
        }
        MarkStructuralEdit();
    }
}
