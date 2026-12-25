using CrimsonAtomtic.RustInterop;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Merging a DLC's copy of a key table into the base table, on hand-built
/// tables. The base rows keep their place and win a shared key; a DLC table
/// that does not read is an error, because "0 rows added" would hide a layout
/// change behind a DLC that seems to add nothing.
/// </summary>
public sealed class KeyTableDlcMergeTests
{
    private const string Character = "characterinfo";
    private const string Faction = "faction";
    private const string FactionNode = "factionnode";
    private const string Knowledge = "knowledgeinfo";

    /// <summary>One catalog behind the members the merge contract is about.</summary>
    private sealed class Table : IDisposable
    {
        private readonly NativeCatalog _catalog;
        private readonly Func<byte[], byte[], int> _merge;

        public Table(string table)
        {
            var (body, header) = HandBuiltStaticTable.Build(BaseRows);
            switch (table)
            {
                case Character:
                    var character = NativeCharacterInfoCatalog.LoadFromBytes(body, header);
                    (_catalog, _merge) = (character, (b, h) => character.MergeDlcFromBytes(b, h));
                    (Name, KeyAt) = (character.LookupStringKey, i => character.GetEntry(i)?.Key);
                    break;
                case Faction:
                    var faction = NativeFactionInfoCatalog.LoadFromBytes(body, header);
                    (_catalog, _merge) = (faction, (b, h) => faction.MergeDlcFromBytes(b, h));
                    (Name, KeyAt) = (faction.LookupStringKey, faction.GetEntryKey);
                    break;
                case FactionNode:
                    var node = NativeFactionNodeInfoCatalog.LoadFromBytes(body, header);
                    (_catalog, _merge) = (node, (b, h) => node.MergeDlcFromBytes(b, h));
                    (Name, KeyAt) = (node.LookupStringKey, node.GetEntryKey);
                    break;
                default:
                    Assert.Equal(Knowledge, table);
                    var knowledge = NativeKnowledgeInfoCatalog.LoadFromBytes(body, header);
                    (_catalog, _merge) = (knowledge, (b, h) => knowledge.MergeDlcFromBytes(b, h));
                    (Name, KeyAt) = (knowledge.LookupStringKey, i => knowledge.GetEntry(i)?.Key);
                    break;
            }
        }

        public Func<uint, string?> Name { get; }

        public Func<int, uint?> KeyAt { get; }

        public int Count => _catalog.EntryCount;

        public int Merge((byte[] Body, byte[] Header) dlc) => _merge(dlc.Body, dlc.Header);

        /// <summary>Every row in table order, by the count, key and name the catalog reports.</summary>
        public List<(uint, string)> Rows() =>
            Enumerable.Range(0, Count).Select(i => KeyAt(i)!.Value).Select(k => (k, Name(k)!)).ToList();

        public void Dispose() => _catalog.Dispose();
    }

    /// <summary>What every <see cref="Table"/> holds before a merge.</summary>
    private static readonly (uint, string)[] BaseRows = [(1, "Base_One"), (2, "Base_Two")];

    private static (byte[] Body, byte[] Header) Dlc() => HandBuiltStaticTable.Build((2, "Dlc_Two"), (3, "Dlc_Three"));

    private static void AssertRefused(Table table, (byte[] Body, byte[] Header) dlc)
    {
        var ex = Assert.Throws<CrimsonSaveException>(() => table.Merge(dlc));
        Assert.Equal(CrimsonErrorCode.BodyParse, ex.ErrorCode);
        Assert.Equal(BaseRows, table.Rows());
        Assert.Null(table.Name(3));
    }

    [Theory]
    [InlineData(Character)]
    [InlineData(Faction)]
    [InlineData(FactionNode)]
    [InlineData(Knowledge)]
    public void NewRows_AreAppendedAndASharedKeyKeepsTheBaseRow(string name)
    {
        using var table = new Table(name);
        Assert.Equal(1, table.Merge(Dlc()));
        Assert.Equal([.. BaseRows, (3, "Dlc_Three")], table.Rows());
    }

    [Theory]
    [InlineData(Character)]
    [InlineData(Faction)]
    [InlineData(FactionNode)]
    [InlineData(Knowledge)]
    public void SameDlcTwice_AddsNothingTheSecondTime(string name)
    {
        using var table = new Table(name);
        table.Merge(Dlc());
        Assert.Equal(0, table.Merge(Dlc()));
        Assert.Equal(3, table.Count);
    }

    [Theory]
    [InlineData(Character)]
    [InlineData(Faction)]
    [InlineData(FactionNode)]
    [InlineData(Knowledge)]
    public void HeaderThatDoesNotFitTheBody_IsRefused(string name)
    {
        using var table = new Table(name);
        var (body, header) = Dlc();
        AssertRefused(table, (body, []));
        AssertRefused(table, (body, HandBuiltStaticTable.Build((3, "Dlc_Three")).Header));
        AssertRefused(table, (body[..^1], header));
    }

    /// <summary>Knowledge takes its rows from the header alone, so a listed row always reads there.</summary>
    [Theory]
    [InlineData(Character)]
    [InlineData(Faction)]
    [InlineData(FactionNode)]
    public void ListedRowsOfWhichNoneReads_AreRefused(string name)
    {
        using var table = new Table(name);
        AssertRefused(table, HandBuiltStaticTable.BuildUnreadable((3, "Dlc_Three")));
    }

    [Theory]
    [InlineData(Character)]
    [InlineData(Faction)]
    [InlineData(FactionNode)]
    [InlineData(Knowledge)]
    public void TableWithoutRows_AddsNothing(string name)
    {
        using var table = new Table(name);
        Assert.Equal(0, table.Merge(HandBuiltStaticTable.Build()));
        Assert.Equal(BaseRows, table.Rows());
    }
}
