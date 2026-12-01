namespace CrimsonAtomtic.Ui.Services;

/// <summary>
/// Where a game-data row comes from: the base game (<see cref="Dlc"/> null),
/// the DLC it names, or neither when the installed game has no such row.
/// </summary>
public readonly record struct GameDataSource(bool Known, string? Dlc)
{
    /// <summary>The source as the UI shows it: base game, "DLC (dlc_01)", or unknown.</summary>
    public string Label => Dlc is not null
        ? UiText.Format("GameDataSourceDlc", "DLC ({0})", Dlc)
        : Known
            ? UiText.Get("GameDataSourceBase", "Base game")
            : UiText.Get("GameDataSourceUnknown", "Unknown");
}
