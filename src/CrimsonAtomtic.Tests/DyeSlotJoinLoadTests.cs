using CrimsonAtomtic.RustInterop;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// The item to dye slot join when one of its tables does not read. A join with
/// no items looks like a game in which nothing can be dyed, so a dye slot
/// table that lists rows and gives none has to be an error the caller notes.
/// </summary>
public sealed class DyeSlotJoinLoadTests
{
    private const string PrefabGroup = "0009";

    private sealed record Tables(byte[] Items, byte[] Strings, byte[] DyeBody, byte[] DyeHeader, byte[] OtherHeader, string PrefabPamt)
    {
        public NativeItemPartPrefabCatalog Load(byte[] items, byte[] dyeHeader) =>
            NativeItemPartPrefabCatalog.LoadFromBytes(items, Strings, DyeBody, dyeHeader, PrefabPamt);
    }

    private static Tables? Live()
    {
        if (!File.Exists("crimson_rs.dll")
            || LiveInstall.FindGroupPamt(GameDataLayout.GameDataGroup) is not { } pamt
            || LiveInstall.FindGroupPamt(PrefabGroup) is not { } prefabs)
        {
            return null;
        }
        var paz = new NativePazExtractor();
        return new Tables(
            LiveInstall.Body(paz, pamt, "iteminfo"),
            LiveInstall.Body(paz, pamt, "stringinfo"),
            LiveInstall.Body(paz, pamt, "partprefabdyeslotinfo"),
            LiveInstall.Header(paz, pamt, "partprefabdyeslotinfo"),
            LiveInstall.Header(paz, pamt, "faction"),
            prefabs);
    }

    private static void AssertBodyParse(Func<IDisposable> load) =>
        Assert.Equal(CrimsonErrorCode.BodyParse,
            Assert.Throws<CrimsonSaveException>(() => load().Dispose()).ErrorCode);

    /// <summary>The dye slot table is checked on its own, whatever the item table holds.</summary>
    [Fact]
    public void DyeSlotTableOfWhichNoRowReads_IsRefused()
    {
        var (body, header) = HandBuiltStaticTable.BuildUnreadable((1, "cd_phm_00_ub_0001"));
        AssertBodyParse(() => NativeItemPartPrefabCatalog.LoadFromBytes([], [], body, header));
    }

    [Fact]
    public void DyeSlotTableWithoutItsHeader_IsRefused()
    {
        var (body, _) = HandBuiltStaticTable.Build((1, "cd_phm_00_ub_0001"));
        AssertBodyParse(() => NativeItemPartPrefabCatalog.LoadFromBytes([], [], body, []));
    }

    [Fact]
    public void DyeSlotTableWithoutRows_IsAnEmptyJoin()
    {
        var (body, header) = HandBuiltStaticTable.Build();
        using var join = NativeItemPartPrefabCatalog.LoadFromBytes([], [], body, header);
        Assert.Equal(0, join.ResolvedItemCount);
    }

    [Fact]
    public void LiveDyeSlotTableWithAWrongHeader_IsRefused()
    {
        if (Live() is not { } t) return;
        AssertBodyParse(() => t.Load(t.Items, []));
        AssertBodyParse(() => t.Load(t.Items, t.OtherHeader));
        AssertBodyParse(() => NativeItemPartPrefabCatalog.LoadFromBytes(t.Items, t.Strings, t.DyeBody, t.OtherHeader));
    }

    /// <summary>
    /// The join starts without items, so every item before the cut is one the
    /// failing merge has resolved and must not leave behind.
    /// </summary>
    [Fact]
    public void MergeOfATruncatedItemTable_AddsNothing()
    {
        if (Live() is not { } t) return;
        using var join = t.Load([], t.DyeHeader);
        Assert.Equal(0, join.ResolvedItemCount);

        Assert.Throws<CrimsonSaveException>(() => join.MergeDlcFromBytes(t.Items.AsSpan()[..^1], t.Strings, t.PrefabPamt));
        Assert.Equal(0, join.ResolvedItemCount);
        Assert.Null(join.LookupDyeSlotNumbers(DyeableItem));

        // The same call with the whole table does add them.
        var added = join.MergeDlcFromBytes(t.Items, t.Strings, t.PrefabPamt);
        Assert.True(added > 0);
        Assert.Equal(added, join.ResolvedItemCount);
        Assert.NotEmpty(join.LookupDyeSlotNumbers(DyeableItem)!);
    }

    [Fact]
    public void FailedMerge_KeepsTheLoadedItems()
    {
        if (Live() is not { } t) return;
        using var join = t.Load(t.Items, t.DyeHeader);
        var items = join.ResolvedItemCount;
        var numbers = join.LookupDyeSlotNumbers(DyeableItem);
        Assert.True(items > 0);
        Assert.NotEmpty(numbers!);

        Assert.Throws<CrimsonSaveException>(() => join.MergeDlcFromBytes([1, 2, 3], t.Strings, t.PrefabPamt));

        Assert.Equal(items, join.ResolvedItemCount);
        Assert.Equal(numbers, join.LookupDyeSlotNumbers(DyeableItem));
    }

    /// <summary>Demeniss Honor Armor, body-type armour with dye rows.</summary>
    private const uint DyeableItem = 111147;
}
