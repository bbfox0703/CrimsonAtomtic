using CrimsonAtomtic.SaveModel;

namespace CrimsonAtomtic.Ui.Services;

/// <summary>
/// One entry of the edit panel's value dropdown. <see cref="RawValue"/> is
/// the text the field's textbox takes, or null for "absent": the shape the
/// game writes for the field's zero.
/// </summary>
public sealed record FieldValueChoice(string Label, string? RawValue)
{
    public override string ToString() => Label;
}

/// <summary>
/// The values offered for a field. <see cref="NamesValue"/> is set when the
/// value is a code with a name (an enum), so the Name column shows it.
/// </summary>
public sealed record FieldValueChoiceSet(IReadOnlyList<FieldValueChoice> Items, bool NamesValue);

/// <summary>
/// Which scalar fields get a value dropdown in the generic editor, and what
/// it lists. The dropdown only fills the textbox: any value the type holds
/// can still be typed, and nothing here checks the save as a whole (two
/// spouses, a witch's state), because these are the user's raw edits.
/// </summary>
public static class FieldValueChoices
{
    /// <summary>
    /// Affinity and trust values to pick from. The first flirt sets 20 and
    /// turns the state to Dating; every NPC seen holds 0 to 100.
    /// </summary>
    internal static readonly IReadOnlyList<ulong> AffinityPresets = [20, 50, 100];

    /// <summary>
    /// The choices for <paramref name="row"/>, or null for a plain textbox.
    /// <paramref name="rootClass"/> is the top-level block's class and
    /// <paramref name="enclosingClass"/> the class of the block that holds the
    /// field: an <c>_exp</c> is affinity only inside an NPC.
    /// </summary>
    public static FieldValueChoiceSet? For(string rootClass, string enclosingClass, DecodedFieldRow row)
    {
        if (string.Equals(row.TypeName, SaveSchemaNames.NpcMaritalStateType, StringComparison.Ordinal))
        {
            return new FieldValueChoiceSet(
            [
                State(MaritalStateService.Single, "ChoiceMaritalSingle", "Single (absent)") with { RawValue = null },
                State(MaritalStateService.Dating, "ChoiceMaritalDating", "Dating"),
                State(MaritalStateService.Married, "ChoiceMaritalMarried", "Married"),
                State(MaritalStateService.Divorced, "ChoiceMaritalDivorced", "Divorced"),
            ], NamesValue: true);
        }
        if (string.Equals(row.ScalarTag ?? TagOf(row), "bool", StringComparison.Ordinal))
        {
            return new FieldValueChoiceSet(
            [
                new("true", "true"),
                new("false", "false"),
            ], NamesValue: false);
        }
        if (string.Equals(rootClass, SaveSchemaNames.FieldNpcSaveData, StringComparison.Ordinal)
            && string.Equals(enclosingClass, SaveSchemaNames.ExperienceLevelSaveData, StringComparison.Ordinal)
            && string.Equals(row.Name, SaveSchemaNames.Exp, StringComparison.Ordinal))
        {
            var items = new List<FieldValueChoice> { new(UiText.Get("ChoiceAffinityZero", "0 (absent)"), null) };
            items.AddRange(AffinityPresets.Select(v => new FieldValueChoice(Raw(v), Raw(v))));
            return new FieldValueChoiceSet(items, NamesValue: false);
        }
        return null;
    }

    private static FieldValueChoice State(byte code, string key, string fallback) =>
        new(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{code} — {UiText.Get(key, fallback)}"),
            Raw(code));

    private static string Raw(ulong value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string? TagOf(DecodedFieldRow row) =>
        ScalarFieldEditing.TryParse(row.Value, out _, out var tag) ? tag : null;
}
