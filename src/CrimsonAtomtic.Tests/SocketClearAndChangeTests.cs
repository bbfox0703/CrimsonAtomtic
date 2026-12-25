using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using CrimsonAtomtic.Ui.ViewModels;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Clearing a filled socket and swapping its gem: what lands in the save body,
/// and that a failed write leaves the socket as it was.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class SocketClearAndChangeTests(GameDataFixture game)
{
    /// <summary>A filled socket of an item with another filled one, so a write to the wrong slot shows.</summary>
    private static SocketRow? OneOfSeveralFilled(SocketEditorViewModel vm) =>
        vm.Sockets.FirstOrDefault(r => r.IsFilled && r.SocketIndex < r.CurrentValidSocketCount
            && vm.Sockets.Any(o => o.ItemIdentity == r.ItemIdentity && o.IsFilled && o != r));

    private (SocketEditorOnACopy H, SocketRow Row)? Open(Action<SocketEditorOnACopy, SocketRow>? prepare = null) =>
        SocketEditorOnACopy.Open(game.Localization, OneOfSeveralFilled, prepare);

    /// <summary>An empty socket has both fields absent, which is how the game writes one.</summary>
    [Fact]
    public async Task Clear_MakesKeyAndEnduranceAbsentAndTouchesNothingElse()
    {
        if (Open() is not var (h, row)) return;
        using var _ = h;
        var before = h.Item(row);

        await row.ClearGemCommand.ExecuteAsync(null);

        Assert.False(row.IsFilled);
        Assert.Null(row.LastError);
        Assert.True(h.Vm.IsDirty);
        Assert.Equal(1, h.Journal.Count);

        var after = h.ItemOnDisk(row);
        var cleared = SocketEditorOnACopy.SocketsOf(after)[row.SocketIndex];
        Assert.False(LiveEdit.Field(cleared, SaveSchemaNames.ItemKey).Present);
        Assert.False(LiveEdit.Field(cleared, SaveSchemaNames.CurrentEndurance).Present);
        Assert.Empty(LiveEdit.ChangedFields(before, after));
        var others = Enumerable.Range(0, row.MaxSocketCount).Where(i => i != row.SocketIndex).ToList();
        Assert.Equal(
            others.Select(i => LiveEdit.Dump(SocketEditorOnACopy.SocketsOf(before)[i])),
            others.Select(i => LiveEdit.Dump(SocketEditorOnACopy.SocketsOf(after)[i])));
    }

    [Fact]
    public async Task ClearThenFill_GivesTheSlotTheNewGemAtItsOwnMaximum()
    {
        if (Open() is not var (h, row)) return;
        using var _ = h;
        var gems = SocketEditorOnACopy.Gems(game.Localization!);

        await row.ClearGemCommand.ExecuteAsync(null);
        Assert.Equal(GemPickResult.Changed, await h.Vm.ApplyGemPickAsync(row, gems.DurableB));

        var socket = SocketEditorOnACopy.SocketsOf(h.ItemOnDisk(row))[row.SocketIndex];
        Assert.Equal(gems.DurableB, SocketEditorOnACopy.KeyOf(socket));
        Assert.Equal(gems.MaxB, SocketEditorOnACopy.EnduranceOf(socket));
    }

    [Fact]
    public async Task Clear_ThatFails_KeepsTheGemSaysSoAndCanBeRetried()
    {
        if (Open() is not var (h, row)) return;
        using var _ = h;
        var before = LiveEdit.Dump(h.Item(row));
        h.Loader.Fail = c => c.Op == nameof(ISaveLoader.SetScalarFieldsPresentBatch) && h.Loader.Injected == 0;

        await row.ClearGemCommand.ExecuteAsync(null);

        Assert.Equal(1, h.Loader.Injected);
        Assert.Equal(before, LiveEdit.Dump(h.Item(row)));
        Assert.True(row.IsFilled);
        Assert.NotNull(row.LastError);
        Assert.StartsWith("Clear failed", h.Vm.StatusMessage, StringComparison.Ordinal);
        Assert.False(h.Vm.IsDirty);
        Assert.Equal(0, h.Journal.Count);

        await row.ClearGemCommand.ExecuteAsync(null);

        Assert.False(row.IsFilled);
        Assert.Null(row.LastError);
        Assert.False(LiveEdit.Field(SocketEditorOnACopy.SocketsOf(h.Item(row))[row.SocketIndex], SaveSchemaNames.ItemKey).Present);
        Assert.Equal(1, h.Journal.Count);
    }

    /// <summary>
    /// A swapped gem is a fresh one: it starts at its own maximum, not at the
    /// durability the replaced gem was worn down to.
    /// </summary>
    [Fact]
    public async Task Change_ResetsAWornDurabilityToTheNewGemsMaximum()
    {
        if (game.Localization is not { } localization) return;
        var gems = SocketEditorOnACopy.Gems(localization);
        if (Open((c, r) => c.PutGem(r, gems.DurableA, 1)) is not var (h, row)) return;
        using var _ = h;
        Assert.Equal(gems.DurableA, row.CurrentGemKey);
        Assert.Equal(1, SocketEditorOnACopy.EnduranceOf(SocketEditorOnACopy.SocketsOf(h.Item(row))[row.SocketIndex]));

        Assert.Equal(GemPickResult.Changed, await h.Vm.ApplyGemPickAsync(row, gems.DurableB));

        var socket = SocketEditorOnACopy.SocketsOf(h.ItemOnDisk(row))[row.SocketIndex];
        Assert.Equal(gems.DurableB, SocketEditorOnACopy.KeyOf(socket));
        Assert.Equal(gems.MaxB, SocketEditorOnACopy.EnduranceOf(socket));
    }

    /// <summary>
    /// Key and durability go in one write, so a failure cannot leave the new
    /// gem with the old one's durability or the other way round.
    /// </summary>
    [Fact]
    public async Task Change_ThatFails_KeepsTheOldGemAndItsDurability()
    {
        if (game.Localization is not { } localization) return;
        var gems = SocketEditorOnACopy.Gems(localization);
        if (Open((c, r) => c.PutGem(r, gems.DurableA, 1)) is not var (h, row)) return;
        using var _ = h;
        var before = LiveEdit.Dump(h.Item(row));
        // The batch fails at once, and so does a lone durability write, so a
        // split write would be caught with the key alone changed.
        h.Loader.Fail = c => c.Op == nameof(ISaveLoader.SetScalarFieldsBatch)
            || (c.Op == nameof(ISaveLoader.SetScalarField) && c.FieldIndex == row.EnduranceFieldIdx);

        Assert.Equal(GemPickResult.Failed, await h.Vm.ApplyGemPickAsync(row, gems.DurableB));

        Assert.Equal(1, h.Loader.Injected);
        Assert.Equal(before, LiveEdit.Dump(h.Item(row)));
        Assert.Equal(gems.DurableA, row.CurrentGemKey);
        Assert.NotNull(row.LastError);
        Assert.False(h.Vm.IsDirty);
        Assert.Equal(0, h.Journal.Count);
    }
}
