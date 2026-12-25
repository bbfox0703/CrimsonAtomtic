using CrimsonAtomtic.RustInterop;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// A language split over several files must read like the single file it was.
/// </summary>
public sealed class MultiPalocCatalogTests
{
    private static readonly (string, string)[] FirstPart = [("a", "1"), ("shared", "first")];
    private static readonly (string, string)[] SecondPart = [("b", "2"), ("shared", "second"), ("c", "3")];

    [Fact]
    public void Walk_VisitsEveryEntryOnceInLoadOrder()
    {
        // An empty file in between must not end the walk or shift it.
        using var all = new MultiPalocCatalog([new FakePart(FirstPart), new FakePart(), new FakePart(SecondPart)]);

        Assert.Equal(3, all.PartCount);
        Assert.Equal(5, all.EntryCount);
        Assert.Equal(FirstPart.Concat(SecondPart),
            Enumerable.Range(0, all.EntryCount).Select(i => all.GetEntry(i)!.Value));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(5)]
    public void GetEntry_OutOfRange_IsNull(int index)
    {
        using var all = new MultiPalocCatalog([new FakePart(FirstPart), new FakePart(SecondPart)]);
        Assert.Null(all.GetEntry(index));
    }

    [Fact]
    public void Lookup_AsksEveryPart_AndTheFirstOneHoldingTheKeyWins()
    {
        using var all = new MultiPalocCatalog([new FakePart(FirstPart), new FakePart(SecondPart)]);

        Assert.Equal("1", all.Lookup("a"));
        Assert.Equal("3", all.Lookup("c"));
        Assert.Equal("first", all.Lookup("shared"));
        Assert.Null(all.Lookup("nowhere"));
    }

    [Fact]
    public void NoParts_IsRefused() =>
        Assert.Throws<ArgumentException>(() => new MultiPalocCatalog([]));

    [Fact]
    public void Dispose_ReleasesEveryPart_AndEndsTheCatalog()
    {
        FakePart[] parts = [new(FirstPart), new(SecondPart)];
        var all = new MultiPalocCatalog(parts);

        all.Dispose();
        all.Dispose();

        Assert.All(parts, p => Assert.Equal(1, p.Disposals));
        Assert.Throws<ObjectDisposedException>(() => all.EntryCount);
        Assert.Throws<ObjectDisposedException>(() => all.Lookup("a"));
        Assert.Throws<ObjectDisposedException>(() => all.GetEntry(0));
    }

    private sealed class FakePart(params (string Key, string Value)[] entries) : IPalocCatalog
    {
        public int Disposals { get; private set; }

        public int EntryCount => entries.Length;

        public string? Lookup(string key) =>
            entries.Where(e => e.Key == key).Select(e => e.Value).FirstOrDefault();

        public (string Key, string Value)? GetEntry(int index) =>
            index >= 0 && index < entries.Length ? entries[index] : null;

        public void Dispose() => Disposals++;
    }
}
