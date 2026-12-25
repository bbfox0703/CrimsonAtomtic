using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;
using Xunit;
using Challenge = CrimsonAtomtic.Ui.Services.SealedAbyssService.CurrentChallengeContext;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Which Sealed Abyss Artifact challenges the sweep may complete. Completing
/// one the game has not opened leaves a card that never shows, so a challenge
/// whose save data lacks any mark of the pickup has to be left out, and
/// counted under the reason the dialog gives.
/// </summary>
[Collection(LiveEditGroup.Name)]
public sealed class SealedAbyssEligibilityTests(GameDataFixture game)
{
    /// <summary><c>_state</c> of a finished row: of a pickup, a tracker or a claimed challenge.</summary>
    private const long Finished = 5;

    private static DecodedFieldRow MissionList(WorldEditSession s, Challenge c) =>
        s.Loader.LoadBlockDetails(s.Save.Path, c.MissionTopBlockIdx).Fields[c.MissionListFieldIdx];

    private static PathStep[] Path(Challenge c, int element) => [new((uint)c.MissionListFieldIdx, (uint)element)];

    private static void SetState(WorldEditSession s, Challenge c, int element, long state)
    {
        var field = LiveEdit.Field(MissionList(s, c).Elements![element], SaveSchemaNames.State);
        s.Loader.SetScalarField(c.MissionTopBlockIdx, Path(c, element), field.FieldIndex, LiveEdit.EncodeLike(field, state));
    }

    private static uint[] Tags(WorldEditSession s, Challenge c, int element) =>
        s.Loader.DynamicArrayGetU32Elements(c.MissionTopBlockIdx, Path(c, element), c.FarUsedTagListFieldIdx);

    // What the untouched save offers. Every test starts from a copy of the same
    // file, and the scan is the slowest step.
    private static SealedAbyssService.BulkSaPreview? _untouched;

    private async Task<(WorldEditSession Session, SealedAbyssService.BulkSaPreview Offered)?> OpenAsync()
    {
        if (await WorldEditSession.OpenAsync(game) is not { } s) return null;
        var offered = _untouched ??= s.Vm.ScanSealedArtifactCandidates();
        Assert.True(offered.Candidates.Count > 3, $"{s.Save.Label} offers {offered.Candidates.Count} challenge(s)");
        return (s, offered);
    }

    /// <summary>
    /// Make <paramref name="breakIt"/> take one mark away from an eligible
    /// challenge, which must then be refused with a reason, and as not picked
    /// up exactly when <paramref name="notPickedUp"/> says so.
    /// </summary>
    private async Task AssertRefusedAsync(Action<WorldEditSession, Challenge> breakIt, bool notPickedUp)
    {
        if (await OpenAsync() is not var (s, offered)) return;
        using var _ = s;
        var c = offered.Candidates[0];
        breakIt(s, c);

        var built = Service(s).TryBuildContext(
            c.MissionTopBlockIdx, c.MissionListFieldIdx, c.CatalogElementIdx, out var __, out var reason, out var pickupMissing);

        Assert.False(built);
        Assert.NotNull(reason);
        Assert.Equal(notPickedUp, pickupMissing);
    }

    private SealedAbyssService Service(WorldEditSession s) =>
        new(s.Loader, game.Localization!, s.Save.Path, s.Blocks);

    /// <summary>The row next to the challenge, which the pickup finishes.</summary>
    private static void UnfinishPickup(WorldEditSession s, Challenge c) => SetState(s, c, c.CatalogElementIdx + 1, 2);

    /// <summary>The pickup's second tag, which makes the challenge's card visible.</summary>
    private static void HideCard(WorldEditSession s, Challenge c)
    {
        var twin = c.CatalogElementIdx + 1;
        s.Loader.DynamicArraySetU32Elements(c.MissionTopBlockIdx, Path(c, twin), c.FarUsedTagListFieldIdx,
            Tags(s, c, twin).AsSpan(0, 1));
    }

    [Fact]
    public Task APickupWithoutATime_IsNotPickedUp() => AssertRefusedAsync((s, c) =>
    {
        var twin = c.CatalogElementIdx + 1;
        var time = LiveEdit.Field(MissionList(s, c).Elements![twin], SaveSchemaNames.CompletedTime);
        s.Loader.SetScalarFieldPresent(c.MissionTopBlockIdx, Path(c, twin), time.FieldIndex, makePresent: false, []);
    }, notPickedUp: true);

    /// <summary>The game creates the tracker when the artifact is picked up.</summary>
    [Fact]
    public Task AMissingTracker_IsNotPickedUp() => AssertRefusedAsync((s, c) =>
    {
        Assert.Equal(c.TwinKey - 1, LiveEdit.Scalar(MissionList(s, c).Elements![c.FarElementIdx], SaveSchemaNames.Key));
        s.Loader.ListRemoveElement(c.MissionTopBlockIdx, [], c.MissionListFieldIdx, c.FarElementIdx);
    }, notPickedUp: true);

    /// <summary>What is left of such a challenge is the claim, which the player makes in-game.</summary>
    [Fact]
    public Task AFinishedTracker_IsRefusedForAnotherReason() =>
        AssertRefusedAsync((s, c) => SetState(s, c, c.FarElementIdx, Finished), notPickedUp: false);

    [Fact]
    public async Task Scan_DropsTheIneligible_AndCountsEachUnderItsReason()
    {
        if (await OpenAsync() is not var (s, before)) return;
        using var _ = s;
        var (unfinished, hidden, claimed) = (before.Candidates[0], before.Candidates[1], before.Candidates[2]);
        UnfinishPickup(s, unfinished);
        HideCard(s, hidden);
        SetState(s, claimed, claimed.CatalogElementIdx, Finished);

        var after = s.Vm.ScanSealedArtifactCandidates();

        Assert.Equal(before.Candidates.Skip(3).Select(c => c.CatalogKey), after.Candidates.Select(c => c.CatalogKey));
        Assert.Equal((before.SkippedNoFar + 1, before.SkippedAlreadyDone + 1, before.SkippedOther + 1),
            (after.SkippedNoFar, after.SkippedAlreadyDone, after.SkippedOther));
        Assert.Single(after.SkipDetails, d => d.Key == unfinished.CatalogKey);
        Assert.Single(after.SkipDetails, d => d.Key == hidden.CatalogKey);
    }

    /// <summary>
    /// The unread block may hold the newest completion time, and a completion
    /// stamped below it would sort before older ones.
    /// </summary>
    [Fact]
    public async Task AQuestBlockThatCannotBeRead_StopsTheSweepBeforeItWrites()
    {
        if (await OpenAsync() is not var (s, offered)) return;
        using var _ = s;
        var c = offered.Candidates.First(x => !x.FollowUpAlreadyExists);
        var before = MissionList(s, c).Elements!.Select(LiveEdit.Dump).ToList();
        // Only the scan for the time fails; every later read would work.
        s.Loader.Fail = call => call.Op == nameof(ISaveLoader.LoadBlockDetails) && s.Loader.Injected == 0;

        var (applied, error, errorKey) = await s.Vm.ApplySealedArtifactChallengesAsync([c]);

        Assert.Equal(1, s.Loader.Injected);
        Assert.Equal((0, 0u), (applied, errorKey));
        Assert.NotNull(error);
        Assert.Equal(before, MissionList(s, c).Elements!.Select(LiveEdit.Dump));
        Assert.False(s.Vm.IsDirty);
        Assert.Equal(0, s.Vm.Journal.Count);
    }

    /// <summary>A challenge whose follow-up mission is already in the list must not get a second one.</summary>
    [Fact]
    public async Task AChallengeWithItsFollowUpInPlace_IsCompletedWithoutAnother()
    {
        if (await OpenAsync() is not var (s, offered)) return;
        using var _ = s;
        var c = offered.Candidates.First(x => !x.FollowUpAlreadyExists);
        Assert.Null((await s.Vm.ApplySealedArtifactChallengesAsync([c])).Err);
        SetState(s, c, c.FarElementIdx, 2);
        Assert.True(Service(s).TryBuildContext(
            c.MissionTopBlockIdx, c.MissionListFieldIdx, c.CatalogElementIdx, out c, out var reason), reason);
        Assert.True(c.FollowUpAlreadyExists);
        var before = MissionList(s, c).Elements!;

        var (applied, error, errorKey) = await s.Vm.ApplySealedArtifactChallengesAsync([c]);

        Assert.Null(error);
        Assert.Equal((1, 0u), (applied, errorKey));
        var after = MissionList(s, c).Elements!;
        Assert.Equal(before.Count, after.Count);
        Assert.Single(after, m => LiveEdit.Scalar(m, SaveSchemaNames.Key) == c.FollowUpKey);
        Assert.Equal(Finished, LiveEdit.Scalar(after[c.FarElementIdx], SaveSchemaNames.State));
        Assert.True(LiveEdit.Scalar(after[c.FarElementIdx], SaveSchemaNames.CompletedTime)
            > LiveEdit.Scalar(before[c.FarElementIdx], SaveSchemaNames.CompletedTime));
        var tags = Tags(s, c, c.FarElementIdx);
        Assert.Equal(tags.Distinct(), tags);
    }

    [Fact]
    public void MergeTags_KeepsTheOrderAndDropsRepeats()
    {
        Assert.Equal([5u, 7u, 9u], SealedAbyssService.MergeTags([5, 7, 5], 7, 9));
        var once = SealedAbyssService.MergeTags([5], SealedAbyssService.VisibleTagHash);
        Assert.Equal(once, SealedAbyssService.MergeTags(once, SealedAbyssService.VisibleTagHash));
    }
}
