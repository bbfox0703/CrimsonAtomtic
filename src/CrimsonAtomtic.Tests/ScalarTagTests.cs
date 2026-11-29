using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// An absent scalar's type comes from the decoder's schema, so the editor
/// never guesses a width or signedness from a type's name.
/// </summary>
public sealed class ScalarTagTests
{
    [Fact]
    public void LiveSave_EveryFixedScalarCarriesItsTag_AndPresentValuesAgree()
    {
        var path = LiveSaves.Newest();
        if (path is null) return;
        using var loader = new NativeSaveLoader();
        var summary = loader.Load(path);

        var problems = new SortedSet<string>(StringComparer.Ordinal);
        var absentTagged = 0;
        void Check(BlockDetails block)
        {
            foreach (var f in block.Fields)
            {
                var isScalar = f.MetaKind is 0 or 2 && f.MetaSize > 0;
                if (isScalar != f.ScalarTag is not null)
                {
                    problems.Add($"{f.TypeName} (meta kind {f.MetaKind}, size {f.MetaSize}): tag {f.ScalarTag ?? "none"}");
                }
                if (isScalar && !f.Present)
                {
                    absentTagged++;
                }
                if (f.Present && ScalarFieldEditing.IsScalarKind(f.Kind)
                    && ScalarFieldEditing.TryParse(f.Value, out _, out var shown) && shown != f.ScalarTag)
                {
                    problems.Add($"{f.TypeName}: value says {shown}, schema says {f.ScalarTag}");
                }
                if (f.Child is { } child) Check(child);
                foreach (var e in f.Elements ?? []) Check(e);
            }
        }
        for (var i = 0; i < summary.Blocks.Count; i++)
        {
            Check(loader.LoadBlockDetails(path, i));
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
        Assert.True(absentTagged > 0);
    }

    [Theory]
    [InlineData("u64", true)]
    [InlineData("i32", true)]
    [InlineData("bytes", false)]
    [InlineData(null, false)]
    public void AbsentRow_IsEditableOnlyWithATextTag(string? tag, bool editable)
    {
        var row = new DecodedFieldRow(
            FieldIndex: 0, Name: "_stackCount", TypeName: "TStackCount", MetaKind: 2, MetaSize: 8, MetaAux: 0,
            Present: false, Kind: "absent", Value: "(absent)", Start: 0, End: 0, Note: "",
            Child: null, Elements: null, ScalarTag: tag);

        Assert.Equal(editable, new FieldRowViewModel(row, []).IsEditable);
    }
}
