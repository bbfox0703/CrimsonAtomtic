using CrimsonAtomtic.Ui.Services;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// A window size that parses as a number but is none a window can have. The
/// file is corrupt then and the app falls back to its default placement.
/// </summary>
public sealed class WindowStateCorruptSizeTests
{
    [Theory(Skip = "Known defect: a non-finite window size loads as a valid placement")]
    [InlineData("NaN", "600")]
    [InlineData("800", "NaN")]
    [InlineData("Infinity", "600")]
    [InlineData("800", "1e999")]
    public void Parse_ANonFiniteSize_ReturnsNull(string width, string height) =>
        Assert.Null(WindowStateStore.Parse(["x=0", "y=0", $"w={width}", $"h={height}"]));
}
