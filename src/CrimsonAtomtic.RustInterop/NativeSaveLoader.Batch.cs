namespace CrimsonAtomtic.RustInterop;

/// <summary>
/// Many scalar writes or removals in one call.
/// </summary>
public sealed partial class NativeSaveLoader
{
    public void SetScalarFieldsBatch(IReadOnlyList<ScalarBatchOp> ops)
    {
        ArgumentNullException.ThrowIfNull(ops);
        var count = ops.Count;
        if (count == 0)
        {
            // The Rust ABI also treats op_count == 0 as a no-op.
            return;
        }

        var cached = RequireLoaded(nameof(SetScalarFieldsBatch));

        // Per-op input checks (block/field non-negative). These mirror
        // the ArgumentOutOfRangeException pattern the single-op setter
        // uses for its top-level args, so a bad input is caught with
        // the same exception shape regardless of which entry point the
        // caller picked.
        for (var i = 0; i < count; i++)
        {
            var op = ops[i];
            if (op.BlockIndex < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(ops),
                    $"ops[{i}].BlockIndex must be non-negative, was {op.BlockIndex}.");
            }
            if (op.FieldIndex < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(ops),
                    $"ops[{i}].FieldIndex must be non-negative, was {op.FieldIndex}.");
            }
        }

        // Pack all paths into one PathStep[] arena and all bytes into
        // one byte[] arena, recording each op's offset. This gives us
        // 3 GC pins regardless of `count` instead of 2 × count via
        // per-op GCHandle.Alloc — much cheaper at the ~168-op scale
        // the production "Fill stacks" path runs.
        var pathOffsets = new int[count];
        var bytesOffsets = new int[count];
        var totalPathSteps = 0;
        var totalBytes = 0;
        for (var i = 0; i < count; i++)
        {
            var op = ops[i];
            pathOffsets[i] = totalPathSteps;
            bytesOffsets[i] = totalBytes;
            totalPathSteps += op.Path?.Length ?? 0;
            totalBytes += op.Bytes?.Length ?? 0;
        }

        var pathArena = totalPathSteps == 0 ? Array.Empty<PathStep>() : new PathStep[totalPathSteps];
        var bytesArena = totalBytes == 0 ? Array.Empty<byte>() : new byte[totalBytes];
        for (var i = 0; i < count; i++)
        {
            var op = ops[i];
            if (op.Path is { Length: > 0 } path)
            {
                Array.Copy(path, 0, pathArena, pathOffsets[i], path.Length);
            }
            if (op.Bytes is { Length: > 0 } bytes)
            {
                Array.Copy(bytes, 0, bytesArena, bytesOffsets[i], bytes.Length);
            }
        }

        var cOps = new NativeMethods.CrimsonScalarBatchOp[count];
        unsafe
        {
            fixed (PathStep* pPath = pathArena)
            fixed (byte* pBytes = bytesArena)
            {
                for (var i = 0; i < count; i++)
                {
                    var op = ops[i];
                    var pathLen = op.Path?.Length ?? 0;
                    var bytesLen = op.Bytes?.Length ?? 0;
                    cOps[i] = new NativeMethods.CrimsonScalarBatchOp
                    {
                        BlockIdx = (uint)op.BlockIndex,
                        FieldIdx = (uint)op.FieldIndex,
                        // Empty-slice ops carry a null pointer with
                        // matching zero length; Rust gates the deref
                        // on the length, but we keep things tidy.
                        Path     = pathLen == 0 ? null : pPath + pathOffsets[i],
                        PathLen  = (nuint)pathLen,
                        Bytes    = bytesLen == 0 ? null : pBytes + bytesOffsets[i],
                        BytesLen = (nuint)bytesLen,
                    };
                }

                fixed (NativeMethods.CrimsonScalarBatchOp* pOps = cOps)
                {
                    nuint failedIdx = nuint.MaxValue;
                    var rc = NativeMethods.SetScalarFieldsBatch(
                        cached, pOps, (nuint)count, ref failedIdx);
                    if (rc != NativeMethods.OK)
                    {
                        // usize::MAX (~unsigned -1) is the success
                        // sentinel — never written on error, but
                        // guard against a defensive Rust write anyway.
                        // The index is written only for a failing op; an early return or a
                        // panic leaves the sentinel, and anything past the ops is not an op.
                        int? failedOpIdx = rc is NativeMethods.PANIC or NativeMethods.NULL_ARG
                                           || failedIdx >= (nuint)count
                            ? null
                            : (int)failedIdx;
                        throw new CrimsonSaveException(
                            rc,
                            failedOpIdx is { } fi
                                ? $"crimson_save_set_scalar_fields_batch failed at op {fi}/{count}: {ErrorName(rc)}"
                                : $"crimson_save_set_scalar_fields_batch failed: {ErrorName(rc)}",
                            failedOpIdx);
                    }
                }
            }
        }
    }

    public void SetScalarFieldsPresentBatch(IReadOnlyList<ScalarPresentBatchOp> ops)
    {
        ArgumentNullException.ThrowIfNull(ops);
        var count = ops.Count;
        if (count == 0)
        {
            return;
        }

        var cached = RequireLoaded(nameof(SetScalarFieldsPresentBatch));

        for (var i = 0; i < count; i++)
        {
            var op = ops[i];
            if (op.BlockIndex < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(ops),
                    $"ops[{i}].BlockIndex must be non-negative, was {op.BlockIndex}.");
            }
            if (op.FieldIndex < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(ops),
                    $"ops[{i}].FieldIndex must be non-negative, was {op.FieldIndex}.");
            }
        }

        // Same arena-packing trick the scalar batch uses — 3 GC pins
        // total regardless of `count`. PathStep[] for every op's
        // descent, byte[] for every op's payload.
        var pathOffsets = new int[count];
        var bytesOffsets = new int[count];
        var totalPathSteps = 0;
        var totalBytes = 0;
        for (var i = 0; i < count; i++)
        {
            var op = ops[i];
            pathOffsets[i] = totalPathSteps;
            bytesOffsets[i] = totalBytes;
            totalPathSteps += op.Path?.Length ?? 0;
            totalBytes += op.Bytes?.Length ?? 0;
        }
        var pathArena = totalPathSteps == 0 ? Array.Empty<PathStep>() : new PathStep[totalPathSteps];
        var bytesArena = totalBytes == 0 ? Array.Empty<byte>() : new byte[totalBytes];
        for (var i = 0; i < count; i++)
        {
            var op = ops[i];
            if (op.Path is { Length: > 0 } path)
            {
                Array.Copy(path, 0, pathArena, pathOffsets[i], path.Length);
            }
            if (op.Bytes is { Length: > 0 } bytes)
            {
                Array.Copy(bytes, 0, bytesArena, bytesOffsets[i], bytes.Length);
            }
        }

        var cOps = new NativeMethods.CrimsonScalarPresentBatchOp[count];
        unsafe
        {
            fixed (PathStep* pPath = pathArena)
            fixed (byte* pBytes = bytesArena)
            {
                for (var i = 0; i < count; i++)
                {
                    var op = ops[i];
                    var pathLen = op.Path?.Length ?? 0;
                    var bytesLen = op.Bytes?.Length ?? 0;
                    cOps[i] = new NativeMethods.CrimsonScalarPresentBatchOp
                    {
                        BlockIdx     = (uint)op.BlockIndex,
                        FieldIdx     = (uint)op.FieldIndex,
                        Path         = pathLen == 0 ? null : pPath + pathOffsets[i],
                        PathLen      = (nuint)pathLen,
                        MakePresent  = op.MakePresent ? 1 : 0,
                        Bytes        = bytesLen == 0 ? null : pBytes + bytesOffsets[i],
                        BytesLen     = (nuint)bytesLen,
                    };
                }
                fixed (NativeMethods.CrimsonScalarPresentBatchOp* pOps = cOps)
                {
                    nuint failedIdx = nuint.MaxValue;
                    var rc = NativeMethods.SetScalarFieldsPresentBatch(
                        cached, pOps, (nuint)count, ref failedIdx);
                    if (rc != NativeMethods.OK)
                    {
                        // The index is written only for a failing op; an early return or a
                        // panic leaves the sentinel, and anything past the ops is not an op.
                        int? failedOpIdx = rc is NativeMethods.PANIC or NativeMethods.NULL_ARG
                                           || failedIdx >= (nuint)count
                            ? null
                            : (int)failedIdx;
                        MarkIfPartlyApplied(rc, failedOpIdx);
                        throw new CrimsonSaveException(
                            rc,
                            failedOpIdx is { } fi
                                ? $"crimson_save_set_scalar_fields_present_batch failed at op {fi}/{count}: {ErrorName(rc)}"
                                : $"crimson_save_set_scalar_fields_present_batch failed: {ErrorName(rc)}",
                            failedOpIdx);
                    }
                }
            }
        }
        MarkStructuralEdit();
    }

    public void ListRemoveElementsBatch(IReadOnlyList<ListRemoveBatchOp> ops)
    {
        ArgumentNullException.ThrowIfNull(ops);
        var count = ops.Count;
        if (count == 0)
        {
            return;
        }

        var cached = RequireLoaded(nameof(ListRemoveElementsBatch));

        for (var i = 0; i < count; i++)
        {
            var op = ops[i];
            if (op.BlockIndex < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(ops),
                    $"ops[{i}].BlockIndex must be non-negative, was {op.BlockIndex}.");
            }
            if (op.FieldIndex < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(ops),
                    $"ops[{i}].FieldIndex must be non-negative, was {op.FieldIndex}.");
            }
            if (op.ElementIndex < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(ops),
                    $"ops[{i}].ElementIndex must be non-negative, was {op.ElementIndex}.");
            }
        }

        var pathOffsets = new int[count];
        var totalPathSteps = 0;
        for (var i = 0; i < count; i++)
        {
            var op = ops[i];
            pathOffsets[i] = totalPathSteps;
            totalPathSteps += op.Path?.Length ?? 0;
        }
        var pathArena = totalPathSteps == 0 ? Array.Empty<PathStep>() : new PathStep[totalPathSteps];
        for (var i = 0; i < count; i++)
        {
            var op = ops[i];
            if (op.Path is { Length: > 0 } path)
            {
                Array.Copy(path, 0, pathArena, pathOffsets[i], path.Length);
            }
        }

        var cOps = new NativeMethods.CrimsonListRemoveBatchOp[count];
        unsafe
        {
            fixed (PathStep* pPath = pathArena)
            {
                for (var i = 0; i < count; i++)
                {
                    var op = ops[i];
                    var pathLen = op.Path?.Length ?? 0;
                    cOps[i] = new NativeMethods.CrimsonListRemoveBatchOp
                    {
                        BlockIdx   = (uint)op.BlockIndex,
                        FieldIdx   = (uint)op.FieldIndex,
                        Path       = pathLen == 0 ? null : pPath + pathOffsets[i],
                        PathLen    = (nuint)pathLen,
                        ElementIdx = (uint)op.ElementIndex,
                    };
                }
                fixed (NativeMethods.CrimsonListRemoveBatchOp* pOps = cOps)
                {
                    nuint failedIdx = nuint.MaxValue;
                    var rc = NativeMethods.ListRemoveElementsBatch(
                        cached, pOps, (nuint)count, ref failedIdx);
                    if (rc != NativeMethods.OK)
                    {
                        // The index is written only for a failing op; an early return or a
                        // panic leaves the sentinel, and anything past the ops is not an op.
                        int? failedOpIdx = rc is NativeMethods.PANIC or NativeMethods.NULL_ARG
                                           || failedIdx >= (nuint)count
                            ? null
                            : (int)failedIdx;
                        MarkIfPartlyApplied(rc, failedOpIdx);
                        throw new CrimsonSaveException(
                            rc,
                            failedOpIdx is { } fi
                                ? $"crimson_save_list_remove_elements_batch failed at op {fi}/{count}: {ErrorName(rc)}"
                                : $"crimson_save_list_remove_elements_batch failed: {ErrorName(rc)}",
                            failedOpIdx);
                    }
                }
            }
        }
        MarkStructuralEdit();
    }
}
