using System.Runtime.InteropServices;
using CrimsonAtomtic.RustInterop;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Values a newer crimson-rs could hand over that this build has not learned.
/// They must throw: a default branch would show or edit the wrong thing.
/// </summary>
public sealed class AbiValueGuardTests
{
    [Fact]
    public void ItemRecord_KnownContainerKind_IsTyped() =>
        Assert.Equal(ContainerKind.MercenaryInventory, Record(containerKind: 4, pathLen: 2).Container);

    [Fact]
    public void ItemRecord_UnknownContainerKind_Throws()
    {
        var record = Record(containerKind: 5, pathLen: 2);
        Assert.Throws<InvalidDataException>(() => record.Container);
    }

    [Fact]
    public void ItemRecord_PathSteps_HonourThePathLength()
    {
        var first = new PathStep(10, 11);
        var second = new PathStep(20, 21);

        Assert.Equal([first, second], Record(containerKind: 2, pathLen: 2).ToPathSteps());
        Assert.Equal([first], Record(containerKind: 2, pathLen: 1).ToPathSteps());
        Assert.Empty(Record(containerKind: 2, pathLen: 0).ToPathSteps());
    }

    [Fact]
    public void ItemRecord_LongerPathThanItCarries_Throws()
    {
        var record = Record(containerKind: 2, pathLen: 3);
        Assert.Throws<InvalidDataException>(() => record.ToPathSteps());
    }

    [Fact]
    public void QuestRollupKey_KnownKinds_KeepTheirKey()
    {
        Assert.Equal(new QuestRollupKey(QuestRollupKeyKind.Unresolved, 0), QuestRollupKey.FromAbi(0, 0));
        Assert.Equal(new QuestRollupKey(QuestRollupKeyKind.Mission, 7), QuestRollupKey.FromAbi(1, 7));
        Assert.Equal(new QuestRollupKey(QuestRollupKeyKind.Quest, 7), QuestRollupKey.FromAbi(2, 7));
    }

    [Fact]
    public void QuestRollupKey_UnknownKind_Throws() =>
        Assert.Throws<InvalidDataException>(() => QuestRollupKey.FromAbi(3, 7));

    /// <summary>A record as crimson-rs writes it: block, kind, path length, then two path steps.</summary>
    private static ItemRecord Record(uint containerKind, uint pathLen)
    {
        var words = new uint[16];
        uint[] head = [0, containerKind, pathLen, 10, 11, 20, 21];
        head.CopyTo(words, 0);
        return MemoryMarshal.Cast<uint, ItemRecord>(words)[0];
    }
}
