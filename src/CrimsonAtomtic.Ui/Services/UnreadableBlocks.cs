namespace CrimsonAtomtic.Ui.Services;

/// <summary>
/// What a scan of the save says about blocks it could not read, so that an
/// incomplete result does not pass for a complete one.
/// </summary>
internal static class UnreadableBlocks
{
    /// <summary>The note to append to a scan's result; empty when every block was read.</summary>
    public static string Note(int count) => count == 0
        ? string.Empty
        : UiText.Format("ScanSkippedBlocks", " ({0} block(s) could not be read and were left out.)", count);

    /// <summary>The result of a scan that found nothing but did not read every block.</summary>
    public static string NothingFound(int count) =>
        UiText.Format("ScanNothingReadable", "Nothing found, but {0} block(s) could not be read.", count);
}
