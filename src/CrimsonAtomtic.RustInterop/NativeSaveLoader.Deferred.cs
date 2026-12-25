namespace CrimsonAtomtic.RustInterop;

/// <summary>
/// Deferred batches and the mutation version.
/// </summary>
public sealed partial class NativeSaveLoader
{
    public ulong GetMutationVersion()
    {
        var cached = RequireLoaded(nameof(GetMutationVersion));
        var rc = NativeMethods.GetMutationVersion(cached, out var v);
        if (rc != NativeMethods.OK)
        {
            throw new CrimsonSaveException(rc,
                $"crimson_save_get_mutation_version failed: {ErrorName(rc)}");
        }
        return v;
    }

    public void BeginDeferredRedecode()
    {
        var cached = RequireLoaded(nameof(BeginDeferredRedecode));
        var rc = NativeMethods.BeginDeferredRedecode(cached);
        if (rc != NativeMethods.OK)
        {
            throw new CrimsonSaveException(rc,
                $"crimson_save_begin_deferred_redecode failed: {ErrorName(rc)}");
        }
        _structuralAtBegin = _structuralEditMade;
        _versionAtBegin = GetMutationVersion();
    }

    // HasStructuralEdit and the mutation version as they were when the open
    // batch began.
    private bool _structuralAtBegin;
    private ulong _versionAtBegin;

    // How far rolled-back batches moved the mutation version.
    private ulong _rolledBackMoves;

    public ulong GetEditVersion() => GetMutationVersion() - _rolledBackMoves;

    /// <summary>
    /// Count a failed multi-op structural call as a structural edit when ops
    /// of it may have stayed: inside a batch nothing undoes the ones before
    /// the failure, and a body that catches it commits them.
    /// </summary>
    private void MarkIfPartlyApplied(int rc, int? failedOpIndex)
    {
        // A panic does not say how far the call got.
        if (failedOpIndex is not > 0 && rc != NativeMethods.PANIC)
        {
            return;
        }
        bool open;
        try { open = IsDeferredRedecodeOpen(); }
        catch (CrimsonSaveException) { open = true; }
        if (open)
        {
            MarkStructuralEdit();
        }
    }

    // The batch's edits are gone from the tree.
    private void ForgetBatch()
    {
        _structuralEditMade = _structuralAtBegin;
        _rolledBackMoves += GetMutationVersion() - _versionAtBegin;
    }

    public void EndDeferredRedecode()
    {
        var cached = RequireLoaded(nameof(EndDeferredRedecode));
        var rc = NativeMethods.EndDeferredRedecode(cached);
        if (rc != NativeMethods.OK)
        {
            // A failed commit rolls the handle back to the pre-begin tree.
            ForgetBatch();
            throw new CrimsonSaveException(rc,
                $"crimson_save_end_deferred_redecode failed: {ErrorName(rc)}");
        }
    }

    public void AbortDeferredRedecode()
    {
        var cached = RequireLoaded(nameof(AbortDeferredRedecode));
        var rc = NativeMethods.AbortDeferredRedecode(cached);
        if (rc != NativeMethods.OK)
        {
            throw new CrimsonSaveException(rc,
                $"crimson_save_abort_deferred_redecode failed: {ErrorName(rc)}");
        }
        ForgetBatch();
    }

    public bool IsDeferredRedecodeOpen()
    {
        var cached = RequireLoaded(nameof(IsDeferredRedecodeOpen));
        var rc = NativeMethods.IsDeferredRedecodeOpen(cached, out var openFlag);
        if (rc != NativeMethods.OK)
        {
            throw new CrimsonSaveException(rc,
                $"crimson_save_is_deferred_redecode_open failed: {ErrorName(rc)}");
        }
        return openFlag != 0;
    }

    /// <summary>
    /// Run <paramref name="body"/> inside a deferred-redecode batch on
    /// the currently-loaded save. The batch suspends per-call
    /// <c>decode_blocks</c> for every mutation entry point, then runs
    /// <b>one</b> encode + parse + decode pass on commit — collapsing
    /// dozens of seconds of bulk-mutation re-decode into ~0.1 s on a
    /// 1.07-baseline save.
    ///
    /// <para>
    /// Exception in <paramref name="body"/> calls
    /// <see cref="AbortDeferredRedecode"/> and rethrows; the handle's
    /// in-memory state is restored to its pre-begin snapshot. Normal
    /// completion calls <see cref="EndDeferredRedecode"/>, which
    /// commits the accumulated tree. A <c>MUTATION_INVALID</c>
    /// at commit time is wrapped as <see cref="CrimsonSaveException"/>;
    /// the handle is auto-rolled-back by the Rust side.
    /// </para>
    ///
    /// <para>
    /// A failure <paramref name="body"/> cannot make good has to escape
    /// it: a failed call leaves the ops before it applied, and a body that
    /// catches the failure and returns commits that partly-applied tree.
    /// To keep the finished part of a sweep, give each unit of work its
    /// own batch.
    /// </para>
    /// </summary>
    public void RunDeferred(Action body)
    {
        ArgumentNullException.ThrowIfNull(body);
        BeginDeferredRedecode();
        try
        {
            body();
        }
        catch (Exception original)
        {
            try
            {
                AbortDeferredRedecode();
            }
            catch (Exception abortEx)
            {
                bool? stillOpen;
                try { stillOpen = IsDeferredRedecodeOpen(); }
                catch (Exception probe) when (probe is CrimsonSaveException or InvalidOperationException) { stillOpen = null; }
                var code = abortEx is CrimsonSaveException cse ? cse.ErrorCode : CrimsonErrorCode.Panic;
                throw new CrimsonSaveException(code,
                    $"Rolling back the deferred batch failed ({abortEx.Message}); batch still open: "
                    + (stillOpen?.ToString() ?? "unknown") + $". The batch failed first with: {original.Message}",
                    failedOpIndex: null, inner: original);
            }
            throw;
        }
        EndDeferredRedecode();
    }
}
