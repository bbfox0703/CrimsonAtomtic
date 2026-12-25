using CrimsonAtomtic.RustInterop;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// The loader's own refusal to re-sign a save whose signature did not verify.
/// The main window asks the user before it gets there; this guard is what
/// stops a caller that has no dialog to ask with.
/// </summary>
public sealed class HmacRewrapTests
{
    // The signature's place in the header: HMAC_OFFSET in crimson-rs.
    private const int HmacOffset = 0x2A;

    [Fact]
    public void Write_OfAnUnverifiedSave_IsRefusedAndLeavesTheTargetAlone()
    {
        using var save = Unverified();
        if (save is null) return;
        using var loader = Open(save);
        var destination = Path.Combine(save.Directory, "destination.save");
        byte[] old = [1, 2, 3, 4];
        File.WriteAllBytes(destination, old);

        AssertRefused(loader, destination);

        Assert.Equal(old, File.ReadAllBytes(destination));
    }

    [Fact]
    public void Write_OnceAllowed_SignsTheSave()
    {
        using var save = Unverified();
        if (save is null) return;
        using var loader = Open(save);

        loader.SetAllowHmacRewrap(true);
        loader.WriteToFile(save.Path);

        using var fresh = new NativeSaveLoader();
        Assert.True(fresh.Load(save.Path).HmacOk);
    }

    [Fact]
    public void Write_AfterThePermissionIsTakenBack_IsRefused()
    {
        using var save = Unverified();
        if (save is null) return;
        using var loader = Open(save);

        loader.SetAllowHmacRewrap(true);
        loader.SetAllowHmacRewrap(false);

        AssertRefused(loader, Path.Combine(save.Directory, "destination.save"));
    }

    [Fact]
    public void Load_DropsThePermissionGivenForTheSaveBefore()
    {
        using var save = Unverified();
        if (save is null) return;
        using var loader = Open(save);
        loader.SetAllowHmacRewrap(true);

        Assert.False(loader.Load(save.Path).HmacOk);

        AssertRefused(loader, Path.Combine(save.Directory, "destination.save"));
    }

    [Fact]
    public void SetAllowHmacRewrap_WithNoSaveLoaded_Throws()
    {
        using var loader = new NativeSaveLoader();
        Assert.Throws<InvalidOperationException>(() => loader.SetAllowHmacRewrap(true));
    }

    private static void AssertRefused(NativeSaveLoader loader, string destination)
    {
        var existed = File.Exists(destination);
        var ex = Assert.Throws<CrimsonSaveException>(() => loader.WriteToFile(destination));
        Assert.Equal(CrimsonErrorCode.HmacUnverified, ex.ErrorCode);
        Assert.Equal(existed, File.Exists(destination));
    }

    private static NativeSaveLoader Open(ScratchSave save)
    {
        var loader = new NativeSaveLoader();
        Assert.False(loader.Load(save.Path).HmacOk, "the changed signature still verifies");
        return loader;
    }

    /// <summary>A copy of the newest test save with one bit of its signature flipped.</summary>
    private static ScratchSave? Unverified()
    {
        if (TestSaves.Newest() is not { } source) return null;
        var save = new ScratchSave(source);
        var bytes = File.ReadAllBytes(save.Path);
        bytes[HmacOffset] ^= 0x01;
        File.WriteAllBytes(save.Path, bytes);
        return save;
    }
}
