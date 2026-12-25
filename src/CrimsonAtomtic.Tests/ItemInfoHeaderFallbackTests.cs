using CrimsonAtomtic.RustInterop;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// The body-only fallback of <see cref="NativeItemInfoCatalog"/>. It exists for
/// installs that keep the item names in the body; on one that keeps them in the
/// header, falling back would load every item without a name and hide that the
/// header was refused.
/// </summary>
public sealed class ItemInfoHeaderFallbackTests
{
    [Fact]
    public void BodyAlone_LoadsTheRowsWithoutNames()
    {
        if (Tables() is not { } t) return;
        using var bodyOnly = NativeItemInfoCatalog.LoadFromBytes(t.Body);
        using var named = NativeItemInfoCatalog.LoadFromBytes(t.Body, t.Header);

        Assert.Equal(named.EntryCount, bodyOnly.EntryCount);
        Assert.NotEqual(string.Empty, named.GetEntry(0)!.Value.StringKey);
        for (var i = 0; i < 64; i++)
        {
            Assert.Equal((named.GetEntry(i)!.Value.ItemKey, string.Empty), bodyOnly.GetEntry(i));
        }
    }

    [Fact]
    public void HeaderCutShort_IsRefused()
    {
        if (Tables() is not { } t) return;
        AssertRefused(t.Body, t.Header[..^1]);
    }

    [Fact]
    public void EmptyHeader_IsRefused()
    {
        if (Tables() is not { } t) return;
        AssertRefused(t.Body, []);
    }

    [Fact]
    public void HeaderOfAnotherTable_IsRefused()
    {
        if (Tables() is not { } t) return;
        AssertRefused(t.Body, t.OtherHeader);
    }

    private static void AssertRefused(byte[] body, byte[] header)
    {
        var ex = Assert.Throws<CrimsonSaveException>(() =>
        {
            using var _ = NativeItemInfoCatalog.LoadFromBytes(body, header);
        });
        Assert.Equal(CrimsonErrorCode.BodyParse, ex.ErrorCode);
    }

    private static (byte[] Body, byte[] Header, byte[] OtherHeader)? Tables()
    {
        if (!File.Exists("crimson_rs.dll")
            || LiveInstall.FindGroupPamt(GameDataLayout.GameDataGroup) is not { } pamt)
        {
            return null;
        }
        // Installs before 2.06 keep the names in the body, where the fallback is right.
        var root = Path.GetDirectoryName(Path.GetDirectoryName(pamt));
        if (NativePaverReader.TryReadFromInstall(root) is not { } version
            || (version.Major, version.Minor).CompareTo(((ushort)2, (ushort)6)) < 0)
        {
            return null;
        }
        var paz = new NativePazExtractor();
        return (LiveInstall.Body(paz, pamt, "iteminfo"),
            LiveInstall.Header(paz, pamt, "iteminfo"),
            LiveInstall.Header(paz, pamt, "skill"));
    }
}
