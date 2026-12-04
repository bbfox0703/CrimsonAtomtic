using System.Globalization;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.ViewModels;

namespace CrimsonAtomtic.Ui.Services;

/// <summary>
/// One entry of the edit panel's value dropdown. <see cref="RawValue"/> is
/// the text the field's textbox takes, or null for unset: the field made
/// absent.
/// </summary>
public sealed record FieldValueChoice(string Label, string? RawValue)
{
    public override string ToString() => Label;
}

/// <summary>
/// The values offered for a field, the first of them unset.
/// <see cref="NamesValue"/> is set when the value is a code with a name, so
/// the Name column shows it. <see cref="ConfirmUnset"/> is set when the game
/// was never seen leaving the field absent, so unsetting it asks first.
/// </summary>
public sealed record FieldValueChoiceSet(IReadOnlyList<FieldValueChoice> Items, bool NamesValue, bool ConfirmUnset);

/// <summary>
/// Which scalar fields get a value dropdown in the generic editor, and what
/// it lists. Every list starts with unset. The dropdown only fills the
/// textbox: any value the type holds can still be typed, and nothing here
/// checks the save as a whole (two spouses, a witch's state), because these
/// are the user's raw edits.
/// </summary>
public static class FieldValueChoices
{
    /// <summary>
    /// Affinity and trust values to pick from. The first flirt sets 20 and
    /// turns the state to Dating; every NPC seen holds 0 to 100.
    /// </summary>
    internal static readonly IReadOnlyList<ulong> AffinityPresets = [20, 50, 100];

    /// <summary>The highest enchant level seen in saves; the item tables the editor reads give no maximum.</summary>
    internal const int EnchantLevelMax = 10;

    /// <summary>The socket count every item seen in saves holds in <c>_maxSocketCount</c>.</summary>
    internal const int SocketCountMax = 5;

    /// <summary>An endurance or sharpness that never wears down.</summary>
    internal const ulong Unbreakable = 65535;

    /// <summary>The most a socketed gem's endurance holds short of unbreakable, and the sharpness offered.</summary>
    internal const ulong GemEnduranceMax = 100;

    /// <summary>
    /// The choices for <paramref name="row"/>, or null for a plain textbox.
    /// <paramref name="rootClass"/> is the top-level block's class and
    /// <paramref name="enclosing"/> the block that holds the field: an
    /// <c>_exp</c> is affinity only inside an NPC, and a socket count is
    /// bounded by its item's own maximum. <paramref name="localization"/>
    /// names the dye tables; without it those fields get no dropdown.
    /// </summary>
    public static FieldValueChoiceSet? For(
        string rootClass, BlockDetails enclosing, DecodedFieldRow row, LocalizationProvider? localization = null)
    {
        if (Is(row.TypeName, SaveSchemaNames.NpcMaritalStateType))
        {
            return Set(
            [
                State(MaritalStateService.Single, "ChoiceMaritalSingle", "Single (absent)") with { RawValue = null },
                State(MaritalStateService.Dating, "ChoiceMaritalDating", "Dating"),
                State(MaritalStateService.Married, "ChoiceMaritalMarried", "Married"),
                State(MaritalStateService.Divorced, "ChoiceMaritalDivorced", "Divorced"),
            ], namesValue: true);
        }
        if (Is(row.ScalarTag ?? TagOf(row), "bool"))
        {
            // Item and NPC data store false by leaving the flag absent; some
            // faction and quest flags hold a present false. Both are offered.
            return Set([Unset(), new("true", "true"), new("false", "false")]);
        }
        if (Is(rootClass, SaveSchemaNames.FieldNpcSaveData)
            && Is(enclosing.ClassName, SaveSchemaNames.ExperienceLevelSaveData)
            && Is(row.Name, SaveSchemaNames.Exp))
        {
            return Set([new(UiText.Get("ChoiceAffinityZero", "0 (absent)"), null), .. Numbers(AffinityPresets)]);
        }
        if (Is(row.TypeName, SaveSchemaNames.EnchantLevelType))
        {
            return Set([Unset(), .. Numbers(Range(1, EnchantLevelMax))]);
        }
        if (Is(row.TypeName, SaveSchemaNames.EnduranceType))
        {
            return Endurance(enclosing, row, localization);
        }
        if (Is(row.Name, SaveSchemaNames.ValidSocketCount))
        {
            return Set([Unset(), .. Numbers(Range(1, MaxSocketsOf(enclosing)))]);
        }
        if (Is(row.TypeName, SaveSchemaNames.InventoryKeyType))
        {
            return Set([Unset(), .. LocalizationProvider.InventoryContainers.OrderBy(c => c.Key)
                .Select(c => Named(c.Key, c.Value))], namesValue: true, confirmUnset: true);
        }
        if (localization is not null && Is(row.TypeName, SaveSchemaNames.DyeColorGroupInfoKeyType)
            && DyeColorGroupOption.All(localization).ToList() is { Count: > 0 } themes)
        {
            return Set([Unset(), .. themes.Select(t => new FieldValueChoice(t.Display, Raw(t.Key)))],
                namesValue: true, confirmUnset: true);
        }
        if (localization is not null && Is(row.TypeName, SaveSchemaNames.TexturePalleteKeyType)
            && DyeMaterialOption.All(localization).ToList() is { Count: > 0 } tiers)
        {
            return Set([Unset(), .. tiers.Select(t => new FieldValueChoice(t.Display, Raw(t.Key)))], namesValue: true);
        }
        return null;
    }

    /// <summary>
    /// Unset, the most it holds and unbreakable. An item's own endurance tops
    /// out at its <c>MaxEndurance</c> from the item table, a gem's at 100. An
    /// endurance is never seen absent, so unsetting one asks first; a
    /// sharpness often is.
    /// </summary>
    private static FieldValueChoiceSet Endurance(BlockDetails enclosing, DecodedFieldRow row, LocalizationProvider? localization)
    {
        var max = UiText.Get("ChoiceMax", "max");
        var items = new List<FieldValueChoice> { Unset() };
        if (Is(row.Name, SaveSchemaNames.Endurance))
        {
            if (ItemKeyOf(enclosing) is { } key && localization?.LookupItemInfoSummary(key) is { } info
                && info.MaxEndurance is > 0 and not (ushort)Unbreakable)
            {
                items.Add(Named(info.MaxEndurance, max));
            }
        }
        else if (Is(enclosing.ClassName, SaveSchemaNames.ItemSocketSaveData))
        {
            items.Add(Named(GemEnduranceMax, max));
        }
        else
        {
            items.Add(new(Raw(GemEnduranceMax), Raw(GemEnduranceMax)));
        }
        items.Add(Named(Unbreakable, UiText.Get("ChoiceUnbreakable", "unbreakable")));
        return Set(items, namesValue: true, confirmUnset: !Is(row.Name, SaveSchemaNames.Sharpness));
    }

    private static uint? ItemKeyOf(BlockDetails item) =>
        item.Fields.FirstOrDefault(f => Is(f.Name, SaveSchemaNames.ItemKey)) is { Present: true } key
        && ScalarFieldEditing.TryParse(key.Value, out var raw, out _)
        && uint.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var k)
            ? k
            : null;

    private static FieldValueChoiceSet Set(
        IReadOnlyList<FieldValueChoice> items, bool namesValue = false, bool confirmUnset = false) =>
        new(items, namesValue, confirmUnset);

    private static FieldValueChoice Unset() => new(UiText.Get("ChoiceUnset", "(unset — absent)"), null);

    private static FieldValueChoice State(byte code, string key, string fallback) =>
        Named(code, UiText.Get(key, fallback));

    private static FieldValueChoice Named(ulong code, string name) =>
        new(string.Create(CultureInfo.InvariantCulture, $"{code} — {name}"), Raw(code));

    private static IEnumerable<FieldValueChoice> Numbers(IEnumerable<ulong> values) =>
        values.Select(v => new FieldValueChoice(Raw(v), Raw(v)));

    private static IEnumerable<ulong> Range(int first, int last) =>
        Enumerable.Range(first, Math.Max(0, last - first + 1)).Select(v => (ulong)v);

    /// <summary>The item's <c>_maxSocketCount</c>, or the usual maximum when it holds none.</summary>
    private static int MaxSocketsOf(BlockDetails item) =>
        item.Fields.FirstOrDefault(f => Is(f.Name, SaveSchemaNames.MaxSocketCount)) is { Present: true } max
        && ScalarFieldEditing.TryParse(max.Value, out var raw, out _)
        && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n > 0
            ? n
            : SocketCountMax;

    private static bool Is(string? a, string b) => string.Equals(a, b, StringComparison.Ordinal);

    private static string Raw(ulong value) => value.ToString(CultureInfo.InvariantCulture);

    private static string? TagOf(DecodedFieldRow row) =>
        ScalarFieldEditing.TryParse(row.Value, out _, out var tag) ? tag : null;
}
