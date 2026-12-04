using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// The edit panel's value dropdown: which fields get one, and how it and the
/// textbox follow each other.
/// </summary>
public sealed class FieldValueChoicesTests
{
    private static DecodedFieldRow Row(string name, string typeName, string tag, string? value) => new(
        FieldIndex: 1, Name: name, TypeName: typeName, MetaKind: 0, MetaSize: 1, MetaAux: 0,
        Present: value is not null, Kind: value is null ? "absent" : "fixed_prefix",
        Value: value is null ? "(absent)" : $"{value} <{tag}>", Start: 0, End: 0, Note: "",
        Child: null, Elements: null, ScalarTag: tag);

    private static DecodedFieldRow MaritalState(string? value) =>
        Row(SaveSchemaNames.MaritalState, SaveSchemaNames.NpcMaritalStateType, "u8", value);

    private static FieldRowViewModel Vm(DecodedFieldRow row, string root = SaveSchemaNames.FieldNpcSaveData,
        string enclosing = "FieldNPCMaritialStateSaveData") =>
        new(row, [], null, FieldValueChoices.For(root, enclosing, row));

    [Fact]
    public void MaritalState_ListsTheFourStates_SingleAsAbsent()
    {
        var set = FieldValueChoices.For(SaveSchemaNames.FieldNpcSaveData, "x", MaritalState("2"))!;
        Assert.True(set.NamesValue);
        Assert.Equal([null, "1", "2", "3"], set.Items.Select(c => c.RawValue));
    }

    [Fact]
    public void Exp_IsAffinityOnlyInsideAnNpc()
    {
        var exp = Row(SaveSchemaNames.Exp, "TExperience", "u64", "10");
        var npc = FieldValueChoices.For(SaveSchemaNames.FieldNpcSaveData, SaveSchemaNames.ExperienceLevelSaveData, exp);
        Assert.Equal([null, "20", "50", "100"], npc!.Items.Select(c => c.RawValue));
        Assert.Null(FieldValueChoices.For("MercenaryClanSaveData", SaveSchemaNames.ExperienceLevelSaveData, exp));
        Assert.Null(FieldValueChoices.For(SaveSchemaNames.FieldNpcSaveData, SaveSchemaNames.FieldNpcSaveData, exp));
    }

    [Fact]
    public void Bool_ListsTrueAndFalse_AndAnIntegerNone()
    {
        var party = FieldValueChoices.For("x", "y", Row(SaveSchemaNames.IsParty, "bool", "bool", null));
        Assert.Equal(["true", "false"], party!.Items.Select(c => c.RawValue));
        Assert.Null(FieldValueChoices.For("x", "y", Row("_count", "u32", "u32", "5")));
    }

    [Fact]
    public void PickingAChoice_FillsTheTextbox_AndTypingSelectsTheMatch()
    {
        var vm = Vm(MaritalState(null));
        Assert.Null(vm.SelectedChoice!.RawValue);
        Assert.False(vm.WantsAbsent);

        vm.SelectedChoice = vm.Choices[2];
        Assert.Equal("2", vm.RawText);
        Assert.True(vm.IsDirtyEdit);

        vm.RawText = "3";
        Assert.Same(vm.Choices[3], vm.SelectedChoice);
        vm.RawText = "7";
        Assert.Null(vm.SelectedChoice);
    }

    [Fact]
    public void Married_NamesItsState_AndPickingSingleAsksForAbsent()
    {
        var vm = Vm(MaritalState("2"));
        Assert.Same(vm.Choices[2], vm.SelectedChoice);
        Assert.Equal(vm.Choices[2].Label, vm.ResolvedName);

        vm.SelectedChoice = vm.Choices[0];
        Assert.Equal(string.Empty, vm.RawText);
        Assert.True(vm.WantsAbsent);

        vm.ApplyCommittedValue(MaritalState(null));
        Assert.False(vm.IsDirtyEdit);
        Assert.False(vm.WantsAbsent);
        Assert.Equal(vm.Choices[0].Label, vm.ResolvedName);
    }

    [Fact]
    public void ARowWithoutChoices_KeepsThePlainTextbox()
    {
        var vm = new FieldRowViewModel(Row("_count", "u32", "u32", "5"), []);
        Assert.False(vm.HasChoices);
        vm.RawText = "6";
        Assert.Null(vm.SelectedChoice);
        Assert.Equal(string.Empty, vm.ResolvedName);
    }
}
