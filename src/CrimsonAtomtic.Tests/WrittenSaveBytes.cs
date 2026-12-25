using CrimsonAtomtic.RustInterop;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Whole-file comparison of what a loader writes. A write reuses the header's
/// nonce, so two documents with equal bodies give equal files. Comparing bytes
/// matters because our own decoder accepts more than the game's reader does: a
/// value stored in the wrong place can still read back.
/// </summary>
internal static class WrittenSaveBytes
{
    public static byte[] Of(ISaveLoader loader, ScratchSave save)
    {
        var file = Path.Combine(save.Directory, "written.save");
        loader.WriteToFile(file);
        return File.ReadAllBytes(file);
    }

    public static void AssertSame(byte[] expected, byte[] actual) =>
        Assert.True(expected.AsSpan().SequenceEqual(actual),
            $"the written saves differ ({expected.Length} and {actual.Length} bytes)");

    public static void AssertDiffer(byte[] first, byte[] second) =>
        Assert.False(first.AsSpan().SequenceEqual(second), "the edit changed nothing in the written save");
}
