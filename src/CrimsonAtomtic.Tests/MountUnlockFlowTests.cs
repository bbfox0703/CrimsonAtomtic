using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Tools → Unlock Mounts as the user runs it. The dragon needs its element,
/// its knowledge and full HP together to be summoned in-game, so the flow has
/// to complete whichever of them is missing and say when it could not.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class MountUnlockFlowTests(GameDataFixture game)
{
    private static readonly MountEntry Dragon =
        MountCatalog.All.Single(m => m.Kind == MountUnlockKind.DragonTransplant);

    private static List<BlockDetails> Dragons(WorldEditSession s, ISaveLoader? loader = null) =>
        LiveEdit.Field(s.Block(SaveSchemaNames.MercenaryClanSaveData, loader), SaveSchemaNames.MercenaryDataList).Elements!
            .Where(e => LiveEdit.Scalar(e, SaveSchemaNames.CharacterKey) == MountCatalog.DragonCharacterKey)
            .ToList();

    private static List<uint> Knowledge(WorldEditSession s, ISaveLoader? loader = null) =>
        LiveEdit.Field(s.Block(SaveSchemaNames.KnowledgeSaveData, loader), SaveSchemaNames.List).Elements!
            .Select(e => (uint)LiveEdit.Scalar(e, SaveSchemaNames.Key))
            .ToList();

    private static void RemoveKnowledge(WorldEditSession s, uint key)
    {
        var list = LiveEdit.Field(s.Block(SaveSchemaNames.KnowledgeSaveData), SaveSchemaNames.List);
        var index = list.Elements!.ToList().FindIndex(e => LiveEdit.Scalar(e, SaveSchemaNames.Key) == key);
        s.Loader.ListRemoveElement(s.BlockIndex(SaveSchemaNames.KnowledgeSaveData), [], list.FieldIndex, index);
    }

    private static void SetDragonHp(WorldEditSession s, ulong hp)
    {
        var list = new DragonService(s.Loader, s.Save.Path, s.Blocks).Load()!.Value;
        s.Loader.SetScalarField(list.BlockIndex, [new PathStep((uint)list.ListFieldIndex, (uint)list.DragonIndex)],
            LiveEdit.Field(list.Elements[list.DragonIndex], "_currentHp").FieldIndex, BitConverter.GetBytes(hp));
    }

    /// <summary>A save without the dragon.</summary>
    private async Task<WorldEditSession?> OpenLockedAsync()
    {
        var s = await WorldEditSession.OpenAsync(game);
        if (s is not null)
        {
            Assert.Empty(Dragons(s));
            Assert.NotEmpty(MountCatalog.DragonKnowledgeKeys.Except(Knowledge(s)));
        }
        return s;
    }

    /// <summary>A save the unlock has already completed.</summary>
    private async Task<WorldEditSession?> OpenUnlockedAsync()
    {
        var s = await OpenLockedAsync();
        if (s is not null)
        {
            var (ok, message) = await s.Vm.UnlockMountAsync(Dragon);
            Assert.True(ok, message);
            s.ForgetEdits();
        }
        return s;
    }

    [Fact]
    public async Task Dragon_GetsItsElementItsKnowledgeAndFullHp()
    {
        using var s = await OpenLockedAsync();
        if (s is null) return;
        var known = Knowledge(s);

        var (ok, message) = await s.Vm.UnlockMountAsync(Dragon);

        Assert.True(ok, message);
        Assert.True(s.Vm.IsDirty);
        Assert.Equal(1, s.Vm.Journal.Count);
        var (fresh, _) = LiveEdit.WriteAndReload(s.Loader, s.Save);
        using var __ = fresh;
        var dragon = Assert.Single(Dragons(s, fresh));
        Assert.Equal((long)MountCatalog.DragonFullHp, LiveEdit.Scalar(dragon, "_currentHp"));
        // Every key once: a second element of a known key is a shape the game never writes.
        Assert.Equal(known.Union(MountCatalog.DragonKnowledgeKeys).Order(), Knowledge(s, fresh).Order());
    }

    [Fact]
    public async Task Dragon_UnlockedAgain_ChangesNothing()
    {
        using var s = await OpenUnlockedAsync();
        if (s is null) return;
        var version = s.Loader.GetEditVersion();

        var (ok, message) = await s.Vm.UnlockMountAsync(Dragon);

        Assert.True(ok, message);
        Assert.Equal(version, s.Loader.GetEditVersion());
        Assert.False(s.Vm.IsDirty);
        Assert.Equal(0, s.Vm.Journal.Count);
    }

    /// <summary>Either repair alone changes the save, so either alone has to mark it as edited.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Dragon_ThatLacksKnowledgeOrHp_IsRepairedInPlace(bool lacksKnowledge, bool lacksHp)
    {
        using var s = await OpenUnlockedAsync();
        if (s is null) return;
        var known = Knowledge(s);
        if (lacksKnowledge)
        {
            RemoveKnowledge(s, MountCatalog.DragonKnowledgeKeys[0]);
        }
        if (lacksHp)
        {
            SetDragonHp(s, 1);
        }

        var (ok, message) = await s.Vm.UnlockMountAsync(Dragon);

        Assert.True(ok, message);
        Assert.Equal((long)MountCatalog.DragonFullHp, LiveEdit.Scalar(Assert.Single(Dragons(s)), "_currentHp"));
        Assert.Equal(known.Order(), Knowledge(s).Order());
        Assert.True(s.Vm.IsDirty);
        Assert.Equal(1, s.Vm.Journal.Count);
    }

    [Theory]
    [InlineData(nameof(ISaveLoader.ListInsertElementTemplate))]
    [InlineData(nameof(ISaveLoader.SetScalarField))] // the dragon's own _mercenaryNo
    public async Task Dragon_ThatCannotBeInserted_LeavesTheSaveAlone(string failingOp)
    {
        using var s = await OpenLockedAsync();
        if (s is null) return;
        var mercenaries = LiveEdit.Dump(s.Block(SaveSchemaNames.MercenaryClanSaveData));
        var known = Knowledge(s);
        s.Loader.Fail = c => c.Op == failingOp;

        var (ok, message) = await s.Vm.UnlockMountAsync(Dragon);

        Assert.False(ok);
        Assert.Contains(s.Loader.ErrorCodeName, message, StringComparison.Ordinal);
        Assert.Equal(1, s.Loader.Injected);
        Assert.Equal(mercenaries, LiveEdit.Dump(s.Block(SaveSchemaNames.MercenaryClanSaveData)));
        Assert.Equal(known, Knowledge(s));
        Assert.False(s.Vm.IsDirty);
        Assert.Equal(0, s.Vm.Journal.Count);
    }

    /// <summary>The element is in either way, so failed knowledge is a warning and the save has changed.</summary>
    [Fact]
    public async Task Dragon_WhoseKnowledgeFails_StaysAndSaysSo()
    {
        using var s = await OpenLockedAsync();
        if (s is null) return;
        var known = Knowledge(s);
        s.Loader.Fail = c => c.Op == nameof(ISaveLoader.ListCloneElement);

        var (ok, message) = await s.Vm.UnlockMountAsync(Dragon);

        Assert.True(ok, message);
        Assert.Contains(s.Loader.ErrorCodeName, message, StringComparison.Ordinal);
        Assert.DoesNotContain("to summon", message, StringComparison.Ordinal);
        Assert.Single(Dragons(s));
        Assert.Equal(known, Knowledge(s));
        Assert.True(s.Vm.IsDirty);
        Assert.Equal(1, s.Vm.Journal.Count);
    }

    [Fact]
    public async Task Dragon_WhoseMissingKnowledgeCannotBeAdded_IsNotCalledFullyUnlocked()
    {
        using var s = await OpenUnlockedAsync();
        if (s is null) return;
        RemoveKnowledge(s, MountCatalog.DragonKnowledgeKeys[0]);
        s.Loader.Fail = c => c.Op == nameof(ISaveLoader.ListCloneElement);

        var (ok, message) = await s.Vm.UnlockMountAsync(Dragon);

        Assert.False(ok);
        Assert.Equal(1, s.Loader.Injected);
        Assert.False(s.Vm.IsDirty);
        Assert.Contains(s.Loader.ErrorCodeName, message, StringComparison.Ordinal);
        Assert.DoesNotContain("already fully unlocked", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dragon_WhoseHpCannotBeFilled_IsNotCalledFullyUnlocked()
    {
        using var s = await OpenUnlockedAsync();
        if (s is null) return;
        SetDragonHp(s, 1);
        s.Loader.Fail = c => c.Op == nameof(ISaveLoader.SetScalarField);

        var (ok, message) = await s.Vm.UnlockMountAsync(Dragon);

        Assert.False(ok);
        Assert.Equal(1, s.Loader.Injected);
        Assert.False(s.Vm.IsDirty);
        Assert.Contains(s.Loader.ErrorCodeName, message, StringComparison.Ordinal);
        Assert.DoesNotContain("already fully unlocked", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dragon_WhoseKnowledgeCannotBeRead_IsNotCalledFullyUnlocked()
    {
        using var s = await OpenUnlockedAsync();
        if (s is null) return;
        // The unlock reads the mercenary list first and the knowledge list second.
        var knowledgeRead = s.Loader.Count(nameof(ISaveLoader.LoadBlockDetails)) + 2;
        s.Loader.Fail = c => c.Op == nameof(ISaveLoader.LoadBlockDetails) && c.Ordinal == knowledgeRead;

        var (ok, message) = await s.Vm.UnlockMountAsync(Dragon);

        Assert.False(ok);
        Assert.Equal(1, s.Loader.Injected);
        Assert.False(s.Vm.IsDirty);
        Assert.DoesNotContain("already fully unlocked", message, StringComparison.Ordinal);
    }

    /// <summary>Only the repair that was made is reported.</summary>
    [Fact]
    public async Task Dragon_ThatLacksOnlyHp_IsNotSaidToHaveGainedKnowledge()
    {
        using var s = await OpenUnlockedAsync();
        if (s is null) return;
        SetDragonHp(s, 1);

        var (ok, message) = await s.Vm.UnlockMountAsync(Dragon);

        Assert.True(ok, message);
        Assert.Contains("HP filled", message, StringComparison.Ordinal);
        Assert.DoesNotContain("injected", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SigilMount_PutsItsSigilIntoQuestArtifacts()
    {
        using var s = await WorldEditSession.OpenAsync(game);
        if (s is null) return;
        var sigil = MountCatalog.All.First(m => m.Kind == MountUnlockKind.SigilGrant);
        // Quest Artifacts is the container the game keeps under key 5.
        const uint questArtifacts = 5;
        Dictionary<uint, List<string>> Bags(ISaveLoader loader) =>
            LiveEdit.InventoryContainers(loader, s.Save.Path, s.Blocks).ToDictionary(
                c => (uint)LiveEdit.Scalar(LiveEdit.Walk(loader, s.Save.Path, c.Block, c.ContainerPath), SaveSchemaNames.InventoryKey),
                c => c.Items.Select(LiveEdit.Dump).ToList());
        var before = Bags(s.Loader);
        Assert.True(before.ContainsKey(questArtifacts));

        var (ok, message) = await s.Vm.UnlockMountAsync(sigil);

        Assert.True(ok, message);
        Assert.True(s.Vm.IsDirty);
        var (fresh, _) = LiveEdit.WriteAndReload(s.Loader, s.Save);
        using var __ = fresh;
        var after = Bags(fresh);
        var added = after[questArtifacts].ToList();
        foreach (var item in before[questArtifacts])
        {
            Assert.True(added.Remove(item), "an item that was in Quest Artifacts changed");
        }
        Assert.Contains($"{SaveSchemaNames.ItemKey} = {sigil.SigilItemKey} <", Assert.Single(added), StringComparison.Ordinal);
        Assert.All(before.Where(b => b.Key != questArtifacts), b => Assert.Equal(b.Value, after[b.Key]));
    }
}
