using CrimsonAtomtic.RustInterop;

namespace CrimsonAtomtic.Ui.Services;

/// <summary>
/// What to tell the user about an exception. A native error is said in the
/// UI's language with its code's name; its own text, which names functions
/// and paths, goes to the log. Any other message is already for the user.
/// </summary>
internal static class ErrorText
{
    public static string Of(Exception ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        if (ex is not CrimsonSaveException native)
        {
            return ex.Message;
        }
        AppLog.Write("errors", native.Message);
        // Code 0: raised by the editor itself, with its own text.
        return native.ErrorCode == CrimsonErrorCode.Ok
            ? native.Message
            : $"{Sentence(native.ErrorCode)} ({CrimsonErrorCode.Name(native.ErrorCode)})";
    }

    private static string Sentence(int code) => code switch
    {
        CrimsonErrorCode.Io or
            CrimsonErrorCode.InvalidPath =>
            UiText.Get("ErrIo", "The file could not be read or written."),
        CrimsonErrorCode.WriteFailed =>
            UiText.Get("ErrWrite", "The save could not be written; the old file is unchanged."),
        CrimsonErrorCode.BadMagic or
            CrimsonErrorCode.TooSmall or
            CrimsonErrorCode.PayloadOutOfRange =>
            UiText.Get("ErrNotASave", "The file is not a Crimson Desert save, or it is damaged."),
        CrimsonErrorCode.UnsupportedVersion =>
            UiText.Get("ErrVersion", "The file comes from a version the editor does not support."),
        CrimsonErrorCode.Decompress or
            CrimsonErrorCode.BodyParse =>
            UiText.Get("ErrDecode", "The data could not be decoded; it may be damaged or from a newer game version."),
        CrimsonErrorCode.OutOfRange or
            CrimsonErrorCode.NotNavigable or
            CrimsonErrorCode.NotFound =>
            UiText.Get("ErrMoved", "The save does not have that entry where the editor looked; reopen the window and try again."),
        CrimsonErrorCode.NotScalar or
            CrimsonErrorCode.NotScalarFieldKind or
            CrimsonErrorCode.LengthMismatch or
            CrimsonErrorCode.NotInlineBytes or
            CrimsonErrorCode.NotObjectList =>
            UiText.Get("ErrField", "The field does not have the type this edit needs."),
        CrimsonErrorCode.ListVariantUnsupported or
            CrimsonErrorCode.ListPartiallyDecoded or
            CrimsonErrorCode.ElementClassMismatch or
            CrimsonErrorCode.TemplateMismatch or
            CrimsonErrorCode.TransplantTypeMissing =>
            UiText.Get("ErrList", "This list cannot be changed safely: the editor does not fully understand its entries."),
        CrimsonErrorCode.MutationInvalid =>
            UiText.Get("ErrMutation", "The edit would leave the save unreadable, so it was refused."),
        CrimsonErrorCode.BatchInProgress or
            CrimsonErrorCode.BatchNotOpen =>
            UiText.Get("ErrBatch", "Another edit is still running."),
        CrimsonErrorCode.HmacUnverified =>
            UiText.Get("ErrHmac", "The save failed its integrity check when it was opened."),
        _ => UiText.Get("ErrCore", "The save core reported an error."),
    };
}
