using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.Ui.Services;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// What the user reads when the native core refuses something: a sentence and
/// the code's name, never the native text, which names functions and paths.
/// </summary>
public sealed class ErrorTextTests
{
    private const string NativeText = @"crimson_save_load_from_file(C:\Users\someone\save.save) failed";

    /// <summary>Every code <see cref="CrimsonErrorCode"/> can name, except success.</summary>
    public static TheoryData<int> FailureCodes() =>
        new(Enumerable.Range(-200, 200).Where(c => !CrimsonErrorCode.Name(c).StartsWith("UNKNOWN", StringComparison.Ordinal)));

    [Theory]
    [MemberData(nameof(FailureCodes))]
    public void NativeError_ShowsItsCodeName_AndKeepsTheNativeTextBack(int code)
    {
        var text = ErrorText.Of(new CrimsonSaveException(code, NativeText));

        Assert.EndsWith($" ({CrimsonErrorCode.Name(code)})", text, StringComparison.Ordinal);
        Assert.NotEmpty(Sentence(code));
        Assert.DoesNotContain("crimson_save", text, StringComparison.Ordinal);
        Assert.DoesNotContain("someone", text, StringComparison.Ordinal);
    }

    /// <summary>All but the faults of the editor or the core itself, which the user can only report.</summary>
    public static TheoryData<int> CodesAboutTheSave() =>
        new(FailureCodes().Select(row => row.Data).Except(
            [CrimsonErrorCode.NullArg, CrimsonErrorCode.BufferTooSmall, CrimsonErrorCode.Panic]));

    [Theory]
    [MemberData(nameof(CodesAboutTheSave))]
    public void NativeError_AboutTheSave_HasItsOwnSentence(int code) =>
        // The unknown code shows what one that nobody mapped falls back to.
        Assert.NotEqual(Sentence(-1000), Sentence(code));

    [Fact]
    public void EditorsOwnSaveError_IsShownAsWritten() =>
        Assert.Equal("Close the other window first.",
            ErrorText.Of(new CrimsonSaveException(CrimsonErrorCode.Ok, "Close the other window first.")));

    [Fact]
    public void AnyOtherException_IsShownAsWritten() =>
        Assert.Equal("Pick a number.", ErrorText.Of(new InvalidOperationException("Pick a number.")));

    private static string Sentence(int code)
    {
        var text = ErrorText.Of(new CrimsonSaveException(code, NativeText));
        return text[..text.LastIndexOf(" (", StringComparison.Ordinal)];
    }
}
