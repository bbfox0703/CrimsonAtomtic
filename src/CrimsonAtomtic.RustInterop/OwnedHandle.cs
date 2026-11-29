using System.Runtime.InteropServices;

namespace CrimsonAtomtic.RustInterop;

/// <summary>
/// A pointer crimson-rs handed over, released through that type's own free
/// function. One sealed subclass per native type, so a handle cannot be
/// passed to another type's functions.
/// </summary>
internal abstract class OwnedHandle() : SafeHandle(IntPtr.Zero, ownsHandle: true)
{
    public override bool IsInvalid => handle == IntPtr.Zero;

    /// <summary>Wrap a pointer from a loader that returned OK.</summary>
    public static T Own<T>(IntPtr ptr) where T : OwnedHandle, new()
    {
        var h = new T();
        h.SetHandle(ptr);
        return h;
    }

    protected sealed override bool ReleaseHandle()
    {
        Free(handle);
        return true;
    }

    private protected abstract void Free(IntPtr ptr);
}
