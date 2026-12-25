using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using CrimsonAtomtic.RustInterop;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// <see cref="CrimsonErrorCode"/> against the Rust module it mirrors. Nothing
/// checks the two at build time, and a code with the wrong number sends a
/// caller down the wrong branch without any other sign.
/// </summary>
public sealed partial class CrimsonErrorCodeTests
{
    [Fact]
    public void Constants_AreTheOnesTheRustModuleDefines()
    {
        // The vendored source is a clone that not every checkout has.
        if (RustCodes() is not { } rust) return;
        Assert.True(rust.Count > 20, $"only {rust.Count} codes read from the Rust error module");

        Assert.Equal(
            rust.OrderByDescending(p => p.Value).Select(p => $"{p.Key} = {p.Value}"),
            Constants().OrderByDescending(c => c.Code).Select(c => $"{Screaming(c.Name)} = {c.Code}"));
    }

    [Fact]
    public void Name_OfEveryConstant_IsItsRustSpelling()
    {
        var constants = Constants();
        Assert.NotEmpty(constants);
        Assert.All(constants, c => Assert.Equal(Screaming(c.Name), CrimsonErrorCode.Name(c.Code)));
    }

    [Theory]
    [InlineData(-1000)]
    [InlineData(1)]
    public void Name_OfAnUnknownCode_KeepsTheNumber(int code) =>
        Assert.Equal($"UNKNOWN({code})", CrimsonErrorCode.Name(code));

    private static List<(string Name, int Code)> Constants() =>
        typeof(CrimsonErrorCode).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral)
            .Select(f => (f.Name, (int)f.GetRawConstantValue()!))
            .ToList();

    /// <summary><c>BodyParse</c> → <c>BODY_PARSE</c>.</summary>
    private static string Screaming(string pascal) =>
        WordStart().Replace(pascal, "_").ToUpperInvariant();

    private static Dictionary<string, int>? RustCodes()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (!File.Exists(Path.Combine(dir.FullName, "CrimsonAtomtic.slnx"))) continue;
            var source = Path.Combine(dir.FullName, "vendor", "crimson-rs", "src", "c_abi", "mod.rs");
            if (!File.Exists(source)) return null;
            var module = ErrorModule().Match(File.ReadAllText(source));
            Assert.True(module.Success, $"no error module in {source}");
            return RustConstant().Matches(module.Value).ToDictionary(
                m => m.Groups[1].Value,
                m => int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
        }
        return null;
    }

    [GeneratedRegex(@"(?<=[a-z])(?=[A-Z])")]
    private static partial Regex WordStart();

    [GeneratedRegex(@"^pub mod error \{.*?^\}", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex ErrorModule();

    [GeneratedRegex(@"pub const (\w+): i32 = (-?\d+);")]
    private static partial Regex RustConstant();
}
