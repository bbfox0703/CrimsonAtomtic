using Avalonia.Controls;
using Avalonia.Interactivity;
using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.Ui.Services;

namespace CrimsonAtomtic.Ui.Views;

/// <summary>
/// Warning dialog shown when the loaded install's <c>meta/0.paver</c>
/// <c>(major, minor)</c> doesn't match what this build's parser targets
/// (<see cref="GameDataVersion.ParserTargetMajor"/> +
/// <see cref="GameDataVersion.CompatibleMinors"/>), or is there but cannot
/// be read, so that nothing says whether it matches.
/// The parser targets a specific game-data schema; running it against
/// a different patch's data may parse-crash or silently mis-decode
/// (typical symptom: <c>iteminfo.pabgb</c> deserialization throws).
///
/// <para>
/// Returns <c>true</c> via <c>Close(true)</c> when the user clicks
/// "Continue anyway"; <c>false</c> via <c>Close(false)</c> on "Quit".
/// The hosting <see cref="App"/> shuts down the application on quit
/// — the same pattern <see cref="DisclaimerDialog"/> uses.
/// </para>
/// </summary>
public sealed partial class GameVersionMismatchDialog : Window
{
    public GameVersionMismatchDialog()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Whether the user is to be warned: the version is one the parser does
    /// not target, or the install has a version stamp that cannot be read.
    /// Without an install there is nothing to warn about.
    /// </summary>
    public static bool IsWarningNeeded(GameDataVersion? detected, bool stampUnreadable) =>
        detected is { } version ? !version.IsCompatibleWithParser : stampUnreadable;

    /// <summary>
    /// Show the warning over <paramref name="owner"/> if
    /// <see cref="IsWarningNeeded"/> says so.
    /// </summary>
    /// <returns>
    /// <c>true</c> when the dialog isn't shown (no mismatch) or the
    /// user clicks Continue; <c>false</c> when the user clicks Quit.
    /// Caller is expected to <c>desktop.Shutdown()</c> on a
    /// <c>false</c> return.
    /// </returns>
    public static async Task<bool> ShowIfMismatchedAsync(
        Window owner, GameDataVersion? detected, bool stampUnreadable)
    {
        if (!IsWarningNeeded(detected, stampUnreadable))
        {
            return true;
        }
        var dlg = new GameVersionMismatchDialog();
        // Populate the version readouts. Plain text-block assignments
        // keep the dialog free of DataContext plumbing — there's only
        // one consumer and the data is captured at construction time.
        if (detected is { } version)
        {
            dlg.DetectedVersionText.Text = version.DisplayString;
        }
        else
        {
            dlg.HeadlineText.Text = UiText.Get("GameVersionUnreadableHeadline",
                "The installed game's version could not be read, so CrimsonAtomtic can't tell whether it supports it.");
            dlg.DetectedVersionText.Text = UiText.Get("GameVersionUnknown", "unknown");
        }
        // Both halves come from the ABI, never a literal: the major moves
        // too. A lowest supported patch reads "2.04.08+", none reads "xx".
        dlg.TargetVersionText.Text =
            $"{GameDataVersion.ParserTargetMajor}." +
            $"{GameDataVersion.ParserTargetMinor:D2}." +
            (GameDataVersion.ParserMinPatch > 0 ? $"{GameDataVersion.ParserMinPatch:D2}+" : "xx");
        var result = await dlg.ShowDialog<bool?>(owner);
        // OS-chrome close (X / Alt-F4) returns null — treat as Quit
        // so we don't silently swallow consent the user didn't give.
        return result == true;
    }

    private void OnContinue(object? sender, RoutedEventArgs e) => Close(true);
    private void OnQuit(object? sender, RoutedEventArgs e) => Close(false);
}
