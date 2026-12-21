using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Raising animal and NPC friendliness on a copy of the main 2.07.03 test
/// save, which holds strays, farm animals, townsfolk, named NPCs, one
/// peddler at -100, and characters without a value (criminals, Ashton, Devan).
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class FriendlinessTests(GameDataFixture game)
{
    private const string MainSave = "crimsonatomtic/2.07.03/1-main";
    private const uint Kliff = 1;
    private const uint Peddler = 6457;
    private const uint Ashton = 574;
    private const uint Devan = 1002975;

    /// <summary>One friendliness value as read from the save, independent of the service.</summary>
    private sealed record Value(string Where, uint Key, bool Present, long Exp);

    [Fact]
    public void RaiseAnimals_LiftsEveryAnimalBelow95_AndLeavesPeopleAlone()
    {
        if (game.Localization is not { } localization || TestSaves.Fixture(MainSave) is not { } live) return;
        using var save = new ScratchSave(live);
        using var native = new NativeSaveLoader();
        var summary = native.Load(save.Path);
        var service = new FriendlinessService(native, save.Path, summary.Blocks, localization.LookupCharacterInternalName);
        var before = Values(native, save.Path, summary.Blocks);
        bool IsAnimal(Value v) =>
            localization.LookupCharacterInternalName(v.Key)?.StartsWith(FriendlinessService.AnimalNamePrefix, StringComparison.Ordinal) == true;

        var scan = service.Scan(FriendlinessGroup.Animals);
        Assert.Equal(before.Count(v => IsAnimal(v) && v.Present && v.Exp < 95), scan.Below.Count);
        Assert.Equal(before.Count(v => IsAnimal(v) && v.Present && v.Exp >= 95), scan.AtOrAbove);
        Assert.True(scan.Below.Count > 10, $"expected the strays and farm animals, found {scan.Below.Count}");
        Assert.Equal(0, scan.Unnamed);

        Assert.Equal(scan.Below.Count, service.Raise(FriendlinessGroup.Animals));
        Assert.Empty(service.Scan(FriendlinessGroup.Animals).Below);
        Assert.False(native.HasStructuralEdit);

        var (fresh, after) = LiveEdit.WriteAndReload(native, save);
        using (fresh)
        {
            var now = Values(fresh, save.Path, after.Blocks);
            Assert.Equal(before.Select(v => (v.Where, v.Key)), now.Select(v => (v.Where, v.Key)));
            foreach (var (was, v) in before.Zip(now))
            {
                var expected = IsAnimal(was) && was.Present && was.Exp < 95 ? new Value(was.Where, was.Key, true, 95) : was;
                Assert.Equal(expected, v);
            }
        }
    }

    [Fact]
    public async Task RaiseNpcs_FromTheMenuCommand_LiftsNegative_LeavesAbsentHeroesAndAnimals()
    {
        if (game.Localization is not { } localization || TestSaves.Fixture(MainSave) is not { } live) return;
        using var save = new ScratchSave(live);
        using var native = new NativeSaveLoader();
        var vm = await LiveEdit.OpenMainAsync(native, localization, save);
        var before = Values(native, save.Path, vm.Summary!.Blocks);
        Assert.Contains(before, v => v.Key == Peddler && v.Exp < 0);
        Assert.Contains(before, v => v.Key == Kliff && !v.Present);
        bool IsNpc(Value v) => v.Key != Kliff
            && localization.LookupCharacterInternalName(v.Key) is { } n
            && !n.StartsWith(FriendlinessService.AnimalNamePrefix, StringComparison.Ordinal);
        Assert.Contains(before, v => v.Key == Ashton && !v.Present);
        Assert.Contains(before, v => v.Key == Devan && !v.Present);

        var asked = 0;
        vm.ConfirmRequested = (_, _) => { asked++; return Task.FromResult(true); };
        await vm.RaiseNpcFriendlinessCommand.ExecuteAsync(null);

        Assert.Equal(1, asked);
        Assert.True(vm.IsDirty, vm.BulkOpStatus);
        Assert.Equal(1, vm.Journal.Count);
        Assert.False(native.HasStructuralEdit);
        var (fresh, after) = LiveEdit.WriteAndReload(native, save);
        using (fresh)
        {
            var now = Values(fresh, save.Path, after.Blocks);
            foreach (var (was, v) in before.Zip(now))
            {
                var expected = IsNpc(was) && was.Present && was.Exp < 95 ? new Value(was.Where, was.Key, true, 95) : was;
                Assert.Equal(expected, v);
            }
        }
    }

    [Fact]
    public void Scan_WithoutNames_TouchesNoGroup()
    {
        if (TestSaves.Fixture(MainSave) is not { } live) return;
        using var native = new NativeSaveLoader();
        var summary = native.Load(live);
        var service = new FriendlinessService(native, live, summary.Blocks, _ => null);
        foreach (var group in (FriendlinessGroup[])[FriendlinessGroup.Animals, FriendlinessGroup.Npcs])
        {
            var scan = service.Scan(group);
            Assert.Empty(scan.Below);
            Assert.Equal(0, scan.AtOrAbove);
            Assert.True(scan.Unnamed > 100, $"{group}: {scan.Unnamed}");
        }
    }

    [Fact]
    public async Task Cancel_WritesNothing()
    {
        if (game.Localization is not { } localization || TestSaves.Fixture(MainSave) is not { } live) return;
        using var save = new ScratchSave(live);
        using var native = new NativeSaveLoader();
        var vm = await LiveEdit.OpenMainAsync(native, localization, save);
        var version = native.GetEditVersion();
        vm.ConfirmRequested = (_, _) => Task.FromResult(false);

        await vm.RaiseAnimalFriendlinessCommand.ExecuteAsync(null);

        Assert.Equal(version, native.GetEditVersion());
        Assert.False(vm.IsDirty);
    }

    /// <summary>
    /// Every friendliness value in the save, in block order: each world
    /// character's <c>_friendly</c>, then each <c>_friendlyDataList</c> entry.
    /// </summary>
    private static List<Value> Values(NativeSaveLoader loader, string path, IReadOnlyList<BlockSummary> blocks)
    {
        var values = new List<Value>();
        foreach (var b in blocks)
        {
            if (b.ClassName == SaveSchemaNames.FieldNpcSaveData)
            {
                var npc = loader.LoadBlockDetails(path, b.Index);
                if (LiveEdit.FieldOrNull(npc, SaveSchemaNames.Friendly) is { Present: true, Child: { } level })
                {
                    values.Add(Read($"npc {b.Index}", (uint)LiveEdit.Scalar(npc, SaveSchemaNames.CharacterKey), level));
                }
            }
            else if (b.ClassName == SaveSchemaNames.FriendlySaveData)
            {
                var list = LiveEdit.Field(loader.LoadBlockDetails(path, b.Index), SaveSchemaNames.FriendlyDataList).Elements!;
                for (var i = 0; i < list.Count; i++)
                {
                    values.Add(Read($"friendly {i}", (uint)LiveEdit.Scalar(list[i], SaveSchemaNames.CharacterKey),
                        LiveEdit.Field(list[i], SaveSchemaNames.LevelData).Child!));
                }
            }
        }
        return values;

        static Value Read(string where, uint key, BlockDetails level)
        {
            var exp = LiveEdit.Field(level, SaveSchemaNames.Exp);
            // Unsigned in the schema; a negative value is stored in two's complement.
            return new Value(where, key, exp.Present, unchecked((long)(SaveFieldValues.TryU64(exp) ?? 0)));
        }
    }
}
