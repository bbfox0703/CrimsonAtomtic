using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.Ui.Views;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Reading the version stamp off a disk. The start-up path runs it on whatever
/// folder the user picked, so an odd one gives no version, never an exception.
/// </summary>
public sealed class PaverInstallReadTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("crimson-paver-").FullName;

    /// <summary>2.07.03 with one DLC, the layout 2.04 introduced.</summary>
    private static readonly byte[] KnownStamp =
    [
        0x02, 0x00, 0x07, 0x00, 0x03, 0x00,
        0x01, 0x00, 0x00, 0x00,
        0x06, 0x00, 0x00, 0x00, (byte)'d', (byte)'l', (byte)'c', (byte)'_', (byte)'0', (byte)'1',
        0x10, 0x00, 0x00, 0x00,
        0x48, 0xa5, 0xb8, 0xb0,
    ];

    private static readonly byte[] TruncatedStamp = [0x02, 0x00, 0x07, 0x00, 0x03];

    // Neither the short stamp nor one with a DLC list: three bytes too many.
    private static readonly byte[] UnknownStamp =
        [0x02, 0x00, 0x07, 0x00, 0x03, 0x00, 0x48, 0xa5, 0xb8, 0xb0, 0x01, 0x02, 0x03];

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void KnownStamp_ReadsLikeItsBytes()
    {
        if (!DllPresent) return;
        WriteStamp(KnownStamp);

        var version = NativePaverReader.TryReadFromInstall(_root);

        Assert.Equal(new GameDataVersion(2, 7, 3, 0xb0b8a548), version);
        Assert.Equal(NativePaverReader.TryReadFromBytes(KnownStamp), version);
    }

    [Fact]
    public void StampCutShort_GivesNoVersion()
    {
        if (!DllPresent) return;
        WriteStamp(TruncatedStamp);
        Assert.Null(NativePaverReader.TryReadFromInstall(_root));
    }

    [Fact]
    public void StampOfAnUnknownLayout_GivesNoVersion()
    {
        if (!DllPresent) return;
        WriteStamp(UnknownStamp);
        Assert.Null(NativePaverReader.TryReadFromInstall(_root));
        Assert.Null(NativePaverReader.TryReadFromBytes(UnknownStamp));
    }

    [Fact]
    public void FolderWithoutAStamp_GivesNoVersion()
    {
        if (!DllPresent) return;
        Assert.Null(NativePaverReader.TryReadFromInstall(_root));
        Assert.Null(NativePaverReader.TryReadFromInstall(Path.Combine(_root, "no-such-folder")));
    }

    /// <summary>
    /// Without a version the app cannot tell whether it fits the game. It warns
    /// when the stamp is what it does not understand, not when no game is there.
    /// </summary>
    [Fact]
    public void OnlyAStampThatCannotBeRead_AsksForTheWarning()
    {
        if (!DllPresent) return;
        Assert.False(Warns());

        WriteStamp(TruncatedStamp);
        Assert.True(Warns());

        WriteStamp(UnknownStamp);
        Assert.True(Warns());

        WriteStamp(KnownStamp);
        Assert.False(Warns());
    }

    [Fact]
    public void AStampOfAnotherGameVersion_AsksForTheWarning()
    {
        if (!DllPresent) return;
        var other = (byte[])KnownStamp.Clone();
        other[0]++;
        WriteStamp(other);

        Assert.True(Warns());
    }

    [Fact]
    public void AStampHeldByAnotherProgram_AsksForTheWarning()
    {
        // Only Windows enforces the share mode that makes the read fail.
        if (!DllPresent || !OperatingSystem.IsWindows()) return;
        WriteStamp(KnownStamp);
        using var held = new FileStream(Path.Combine(_root, "meta", "0.paver"),
            FileMode.Open, FileAccess.Read, FileShare.None);

        Assert.True(Warns());
    }

    private bool Warns()
    {
        var version = NativePaverReader.TryReadFromInstall(_root, out var unreadable);
        return GameVersionMismatchDialog.IsWarningNeeded(version, unreadable);
    }

    [Fact]
    public void NativeRead_TellsAnUnreadableStampFromAMissingOne()
    {
        if (!DllPresent) return;
        Assert.Equal(CrimsonErrorCode.NotFound, NativeRead());

        WriteStamp(TruncatedStamp);
        Assert.Equal(CrimsonErrorCode.BodyParse, NativeRead());

        WriteStamp(UnknownStamp);
        Assert.Equal(CrimsonErrorCode.BodyParse, NativeRead());

        WriteStamp(KnownStamp);
        Assert.Equal(CrimsonErrorCode.Ok, NativeRead());
    }

    private static bool DllPresent => File.Exists("crimson_rs.dll");

    private int NativeRead() => NativeMethods.PaverReadFromFile(_root, out _, out _, out _, out _);

    private void WriteStamp(byte[] stamp)
    {
        var meta = Directory.CreateDirectory(Path.Combine(_root, "meta"));
        File.WriteAllBytes(Path.Combine(meta.FullName, "0.paver"), stamp);
    }
}
