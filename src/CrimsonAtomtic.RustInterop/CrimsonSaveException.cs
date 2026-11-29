namespace CrimsonAtomtic.RustInterop;

/// <summary>Thrown when the C ABI returns a negative error code.</summary>
public sealed class CrimsonSaveException : Exception
{
    public CrimsonSaveException(int errorCode, string message) : base(message)
    {
        ErrorCode = errorCode;
    }

    public CrimsonSaveException(int errorCode, string message, int? failedOpIndex) : base(message)
    {
        ErrorCode = errorCode;
        FailedOpIndex = failedOpIndex;
    }

    public CrimsonSaveException(int errorCode, string message, int? failedOpIndex, Exception? inner)
        : base(message, inner)
    {
        ErrorCode = errorCode;
        FailedOpIndex = failedOpIndex;
    }

    public int ErrorCode { get; }

    /// <summary>
    /// When set, identifies which op in a
    /// <see cref="ISaveLoader.SetScalarFieldsBatch(System.Collections.Generic.IReadOnlyList{ScalarBatchOp})"/>
    /// call failed validation (zero-based index into the input list).
    /// <c>null</c> on errors from single-op entry points or when the
    /// batch ABI couldn't pinpoint a specific op (e.g. NULL handle).
    /// </summary>
    public int? FailedOpIndex { get; }
}
