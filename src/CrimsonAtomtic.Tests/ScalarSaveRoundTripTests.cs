using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// Every scalar the editor lets the user edit must survive Apply without a
/// change typed: the text shown for it encodes back to the bytes it was read
/// from. Run over every value of a real save, whose extremes no hand-picked
/// list covers.
/// </summary>
public sealed class ScalarSaveRoundTripTests
{
    [Fact]
    public void WritingBackEveryDisplayedValue_LeavesTheSaveByteForByte()
    {
        if (TestSaves.Newest() is not { } live) return;
        using var save = new ScratchSave(live);
        using var loader = new NativeSaveLoader();
        var summary = loader.Load(save.Path);
        var untouched = Path.Combine(save.Directory, "untouched.save");
        loader.WriteToFile(untouched);

        var ops = new List<ScalarBatchOp>();
        var tags = new HashSet<string>(StringComparer.Ordinal);
        var failures = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var block in summary.Blocks)
        {
            Collect(loader.LoadBlockDetails(save.Path, block.Index), block.Index, []);
        }

        Assert.True(failures.Count == 0, string.Join("\n", failures));
        Assert.Contains("u64", tags);
        Assert.Contains("f32", tags);
        Assert.True(tags.Overlaps(["f32x3", "f32x4", "u32x4"]), "no composite scalar in the save");

        loader.SetScalarFieldsBatch(ops);

        Assert.False(loader.HasStructuralEdit);
        var rewritten = Path.Combine(save.Directory, "rewritten.save");
        loader.WriteToFile(rewritten);
        Assert.True(File.ReadAllBytes(untouched).AsSpan().SequenceEqual(File.ReadAllBytes(rewritten)),
            "writing the displayed values back changed the save");

        void Collect(BlockDetails b, int top, PathStep[] path)
        {
            foreach (var f in b.Fields)
            {
                if (f.Present && ScalarFieldEditing.IsTextEditable(f))
                {
                    Assert.True(ScalarFieldEditing.TryParse(f.Value, out var raw, out var tag));
                    if (!ScalarFieldEditing.TryEncode(tag, raw, out var bytes, out var error))
                    {
                        // Refusing a NaN or an infinity is by design, so the
                        // field keeps its bytes; any other refusal is a failure.
                        if (!IsNonFinite(raw))
                        {
                            failures.Add($"{b.ClassName}.{f.Name} {f.TypeName}: {error}");
                        }
                    }
                    else if (bytes.Length != f.MetaSize)
                    {
                        failures.Add($"{b.ClassName}.{f.Name} {f.TypeName} <{tag}>: {bytes.Length} bytes for {f.MetaSize}");
                    }
                    else
                    {
                        tags.Add(tag);
                        ops.Add(new ScalarBatchOp(top, path, f.FieldIndex, bytes));
                    }
                }
                if (f.Child is { } child)
                {
                    Collect(child, top, [.. path, new PathStep((uint)f.FieldIndex, 0)]);
                }
                for (var i = 0; i < (f.Elements?.Count ?? 0); i++)
                {
                    Collect(f.Elements![i], top, [.. path, new PathStep((uint)f.FieldIndex, (uint)i)]);
                }
            }
        }
    }

    private static bool IsNonFinite(string raw) =>
        raw.Contains("nan", StringComparison.OrdinalIgnoreCase) || raw.Contains("inf", StringComparison.OrdinalIgnoreCase);
}
