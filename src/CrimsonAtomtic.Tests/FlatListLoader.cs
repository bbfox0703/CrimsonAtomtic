using System.Runtime.InteropServices;
using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// An <see cref="ISaveLoader"/> that serves made-up flat lists and nothing
/// else, so the read-only browsers can be tested on a machine without a save.
/// Any other call throws: a browser that decodes blocks or writes shows up.
/// </summary>
internal sealed class FlatListLoader : ISaveLoader
{
    public IReadOnlyList<PositionedEntityRecord> Positions { get; init; } = [];

    public IReadOnlyList<CharacterRefRecord> CharacterRefs { get; init; } = [];

    /// <summary>A position record with the given fields and zero elsewhere.</summary>
    public static PositionedEntityRecord Position(
        PositionKind kind, float x = 0, float y = 0, float z = 0,
        uint characterKey = 0, uint gimmickKey = 0, uint mercenaryNo = 0)
    {
        // The record has readonly fields and no constructor: it is only ever
        // filled by the native core, so it is built from its 14 words here.
        Span<uint> words = stackalloc uint[14];
        words.Clear();
        words[1] = (uint)kind;
        words[4] = characterKey;
        words[5] = gimmickKey;
        words[8] = BitConverter.SingleToUInt32Bits(x);
        words[9] = BitConverter.SingleToUInt32Bits(y);
        words[10] = BitConverter.SingleToUInt32Bits(z);
        words[12] = mercenaryNo;
        return MemoryMarshal.Cast<uint, PositionedEntityRecord>(words)[0];
    }

    public static CharacterRefRecord CharacterRef(uint blockIndex, uint characterKey)
    {
        ReadOnlySpan<uint> words = [blockIndex, characterKey, 0, 0];
        return MemoryMarshal.Cast<uint, CharacterRefRecord>(words)[0];
    }

    public IReadOnlyList<PositionedEntityRecord> ListFieldPositions(out ulong version)
    {
        version = 1;
        return Positions;
    }

    public IReadOnlyList<CharacterRefRecord> ListCharacterRefs(out ulong version)
    {
        version = 1;
        return CharacterRefs;
    }

    public bool HasStructuralEdit => false;

    public ulong GetMutationVersion() => 1;

    public ulong GetEditVersion() => 1;

    public bool IsDeferredRedecodeOpen() => false;

    public SaveSummary Load(string savePath, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public BlockDetails LoadBlockDetails(string savePath, int blockIndex, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public void BeginDeferredRedecode() => throw new NotSupportedException();

    public void EndDeferredRedecode() => throw new NotSupportedException();

    public void AbortDeferredRedecode() => throw new NotSupportedException();

    public void RunDeferred(Action body) => throw new NotSupportedException();

    public IReadOnlyList<InventoryItemRecord> ListInventoryItems(out ulong version) => throw new NotSupportedException();

    public IReadOnlyList<ItemRecord> ListAllItems(out ulong version) => throw new NotSupportedException();

    public void SetScalarField(int blockIndex, int fieldIndex, ReadOnlySpan<byte> bytes) => throw new NotSupportedException();

    public void SetScalarField(int blockIndex, ReadOnlySpan<PathStep> path, int fieldIndex, ReadOnlySpan<byte> bytes) =>
        throw new NotSupportedException();

    public void SetScalarFieldsBatch(IReadOnlyList<ScalarBatchOp> ops) => throw new NotSupportedException();

    public void WriteToFile(string destinationPath) => throw new NotSupportedException();

    public void SetAllowHmacRewrap(bool allow) => throw new NotSupportedException();

    public void ListRemoveElement(int blockIndex, ReadOnlySpan<PathStep> path, int fieldIndex, int elementIndex) =>
        throw new NotSupportedException();

    public void ListCloneElement(int blockIndex, ReadOnlySpan<PathStep> path, int fieldIndex, int sourceIndex, int destinationIndex) =>
        throw new NotSupportedException();

    public void TransplantListElement(
        ISaveLoader source, int targetBlockIndex, ReadOnlySpan<PathStep> targetPath, int targetFieldIndex, int insertAt,
        int sourceBlockIndex, ReadOnlySpan<PathStep> sourcePath, int sourceFieldIndex, int sourceElementIndex) =>
        throw new NotSupportedException();

    public void SetScalarFieldPresent(
        int blockIndex, ReadOnlySpan<PathStep> path, int fieldIndex, bool makePresent, ReadOnlySpan<byte> initialBytes) =>
        throw new NotSupportedException();

    public void SetObjectListPresent(int blockIndex, ReadOnlySpan<PathStep> path, int fieldIndex, bool makePresent) =>
        throw new NotSupportedException();

    public void SetScalarFieldsPresentBatch(IReadOnlyList<ScalarPresentBatchOp> ops) => throw new NotSupportedException();

    public void ListRemoveElementsBatch(IReadOnlyList<ListRemoveBatchOp> ops) => throw new NotSupportedException();

    public void DynamicArraySetU32Elements(int blockIndex, ReadOnlySpan<PathStep> path, int fieldIndex, ReadOnlySpan<uint> newElements) =>
        throw new NotSupportedException();

    public uint[] DynamicArrayGetU32Elements(int blockIndex, ReadOnlySpan<PathStep> path, int fieldIndex) =>
        throw new NotSupportedException();

    public void SetInlineBytesField(int blockIndex, ReadOnlySpan<PathStep> path, int fieldIndex, ReadOnlySpan<byte> newBytes) =>
        throw new NotSupportedException();

    public byte[] GetInlineBytesField(int blockIndex, ReadOnlySpan<PathStep> path, int fieldIndex) => throw new NotSupportedException();

    public byte[] MakeEmptyElementBytes(int classIndex) => throw new NotSupportedException();

    public void ListInsertElement(int blockIndex, ReadOnlySpan<PathStep> path, int fieldIndex, int insertAt, ReadOnlySpan<byte> bytes) =>
        throw new NotSupportedException();

    public byte[] ExportElementTemplate(int blockIndex, ReadOnlySpan<PathStep> path, int fieldIndex, int elementIndex) =>
        throw new NotSupportedException();

    public int ListInsertElementTemplate(
        int blockIndex, ReadOnlySpan<PathStep> path, int fieldIndex, int insertAt, ReadOnlySpan<byte> templateBytes) =>
        throw new NotSupportedException();
}
