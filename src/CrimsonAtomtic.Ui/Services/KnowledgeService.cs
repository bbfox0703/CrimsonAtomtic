using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;

namespace CrimsonAtomtic.Ui.Services;

/// <summary>
/// The player's knowledge list (<c>KnowledgeSaveData._list</c>): what is in it
/// and appending to it. Synchronous; callers run it off the UI thread.
/// </summary>
internal sealed class KnowledgeService(ISaveLoader loader, string savePath, IReadOnlyList<BlockSummary> blocks)
{
    /// <summary>
    /// Class name of the top-level block carrying the player's
    /// knowledge / discovery list. One per save.
    /// </summary>
    public const string KnowledgeSaveDataClass = SaveSchemaNames.KnowledgeSaveData;

    /// <summary>
    /// Object-list field on <see cref="KnowledgeSaveDataClass"/> that
    /// holds the player's known-knowledge entries. Each element is a
    /// <c>KnowledgeElementSaveData</c> with scalar fields
    /// <c>_key</c> (u32), <c>_level</c> (u8),
    /// <c>_learnedFieldTime</c> (u64) and <c>_isNewMark</c> (bool).
    /// </summary>
    private const string KnowledgeListFieldName = SaveSchemaNames.List;

    /// <summary>Scalar field names on a <c>KnowledgeElementSaveData</c> element.</summary>
    private const string KnowledgeElemKeyField = SaveSchemaNames.Key;
    private const string KnowledgeElemLearnedTimeField = SaveSchemaNames.LearnedFieldTime;
    private const string KnowledgeElemIsNewMarkField = SaveSchemaNames.IsNewMark;

    /// <summary>
    /// Resolved handles for appending into <c>KnowledgeSaveData._list</c>:
    /// the owning block, the list field index, the current element count
    /// (= append index), the per-element scalar field indices, and the
    /// set of <c>_key</c> values already present.
    /// </summary>
    internal sealed record KnowledgeList(
        int BlockIndex,
        int ListFieldIndex,
        int BaselineCount,
        int KeyFieldIndex,
        int LearnedTimeFieldIndex,
        int IsNewMarkFieldIndex,
        HashSet<uint> ExistingKeys);

    /// <summary>
    /// Locate <c>KnowledgeSaveData._list</c> (an <c>object_list</c>), read
    /// its per-element field indices off element 0, and collect the
    /// <c>_key</c> values already present. Returns <c>null</c> and sets
    /// <paramref name="error"/> on any not-found / schema-drift / empty-list
    /// condition.
    /// </summary>
    public KnowledgeList? Resolve(out string? error)
    {
        error = null;
        var blockSummary = blocks.FirstOrDefault(
            b => string.Equals(b.ClassName, KnowledgeSaveDataClass, StringComparison.Ordinal));
        if (blockSummary is null)
        {
            error = UiText.Format("KnowledgeErrNoBlock",
                "Nothing to do — no {0} block in this save.", KnowledgeSaveDataClass);
            return null;
        }
        BlockDetails details;
        try
        {
            details = loader.LoadBlockDetails(savePath, blockSummary.Index);
        }
        catch (CrimsonSaveException ex)
        {
            error = UiText.Format("KnowledgeErrReadFail", "Could not read {0}: {1}",
                KnowledgeSaveDataClass, ErrorText.Of(ex));
            return null;
        }
        var listField = SaveFieldValues.Field(details, KnowledgeListFieldName);
        if (listField is null)
        {
            error = UiText.Format("KnowledgeErrNoField",
                "Schema drift: {0} has no {1} field. Bridge needs a new schema baseline.",
                KnowledgeSaveDataClass, KnowledgeListFieldName);
            return null;
        }
        // Reject the legacy dynamic_array shape — would mean a fresh
        // schema we haven't designed for. The append path is built
        // for object_list elements only.
        if (!string.Equals(listField.Kind, "object_list", StringComparison.Ordinal)
            || listField.Elements is not { } existingElements)
        {
            error = UiText.Format("KnowledgeErrBadKind",
                "Schema drift: {0}.{1} is '{2}', expected object_list. Bridge needs an update.",
                KnowledgeSaveDataClass, KnowledgeListFieldName, listField.Kind);
            return null;
        }
        if (existingElements.Count == 0)
        {
            error = UiText.Format("KnowledgeErrEmptyList",
                "Refusing to bulk-append into an empty {0}._list "
                + "(need at least one template element to clone). "
                + "Discover any knowledge in-game first.", KnowledgeSaveDataClass);
            return null;
        }

        // Discover the per-element field indices from the first existing
        // element — schema is uniform within a list.
        int keyFieldIdx = -1, learnedTimeFieldIdx = -1, isNewMarkFieldIdx = -1;
        foreach (var f in existingElements[0].Fields)
        {
            if (string.Equals(f.Name, KnowledgeElemKeyField, StringComparison.Ordinal))
                keyFieldIdx = f.FieldIndex;
            else if (string.Equals(f.Name, KnowledgeElemLearnedTimeField, StringComparison.Ordinal))
                learnedTimeFieldIdx = f.FieldIndex;
            else if (string.Equals(f.Name, KnowledgeElemIsNewMarkField, StringComparison.Ordinal))
                isNewMarkFieldIdx = f.FieldIndex;
        }
        if (keyFieldIdx < 0)
        {
            error = UiText.Format("KnowledgeErrNoKeyField",
                "Schema drift: KnowledgeElementSaveData has no '{0}' field. Bridge needs an update.",
                KnowledgeElemKeyField);
            return null;
        }

        var existingSet = new HashSet<uint>(existingElements.Count);
        foreach (var elem in existingElements)
        {
            foreach (var f in elem.Fields)
            {
                if (!string.Equals(f.Name, KnowledgeElemKeyField, StringComparison.Ordinal))
                    continue;
                if (SaveFieldValues.TryParseUInt(f.Value, out var k) && k <= uint.MaxValue)
                {
                    existingSet.Add((uint)k);
                }
                break;
            }
        }

        return new KnowledgeList(
            blockSummary.Index, listField.FieldIndex, existingElements.Count,
            keyFieldIdx, learnedTimeFieldIdx, isNewMarkFieldIdx, existingSet);
    }

    /// <summary>
    /// Append <paramref name="keys"/> (none of them in the list yet) in one
    /// batch. A key that fails throws out of it, which rolls the batch back,
    /// since a clone whose <c>_key</c> patch failed would otherwise commit as
    /// a duplicate of element 0; the keys before it are then appended again.
    /// Returns how many are in the save, and the first error with its key.
    /// </summary>
    public (int Applied, CrimsonSaveException? Error, uint? FailedKey) Append(KnowledgeList list, List<uint> keys)
    {
        var first = Inject(list, keys);
        if (first.Error is not { } error)
        {
            return (first.Done, null, null);
        }
        if (!first.KeyFailed || first.Done == 0)
        {
            return (0, error, first.FailedKey);
        }
        var again = Inject(list, keys.Take(first.Done).ToList());
        return again.Error is null
            ? (first.Done, error, first.FailedKey)
            : (0, again.Error, again.FailedKey);
    }

    /// <summary>
    /// Append one knowledge element per key to the save's knowledge list
    /// inside one deferred batch: clone element 0, then set <c>_key</c>,
    /// <c>_learnedFieldTime</c> = 0 and <c>_isNewMark</c> = false, promoting
    /// a field the template has absent. The first key that fails throws,
    /// so the batch rolls back and nothing stays; <c>Done</c> counts the
    /// keys before it and <c>KeyFailed</c> is true. A failed commit leaves
    /// nothing, with <c>KeyFailed</c> false.
    /// </summary>
    private (int Done, CrimsonSaveException? Error, uint? FailedKey, bool KeyFailed) Inject(
        KnowledgeList list, List<uint> keys)
    {
        var done = 0;
        uint? current = null;
        try
        {
            loader.RunDeferred(() =>
            {
                for (var i = 0; i < keys.Count; i++)
                {
                    current = keys[i];
                    var newIdx = list.BaselineCount + i;
                    loader.ListCloneElement(list.BlockIndex, ReadOnlySpan<PathStep>.Empty, list.ListFieldIndex,
                        sourceIndex: 0, destinationIndex: newIdx);
                    var newPath = new[] { new PathStep((uint)list.ListFieldIndex, (uint)newIdx) };
                    WriteField(list.BlockIndex, newPath, list.KeyFieldIndex, BitConverter.GetBytes(keys[i]));
                    if (list.LearnedTimeFieldIndex >= 0)
                    {
                        WriteField(list.BlockIndex, newPath, list.LearnedTimeFieldIndex,
                            BitConverter.GetBytes((ulong)0));
                    }
                    if (list.IsNewMarkFieldIndex >= 0)
                    {
                        WriteField(list.BlockIndex, newPath, list.IsNewMarkFieldIndex, [0]);
                    }
                    done++;
                }
                current = null;
            });
        }
        catch (CrimsonSaveException ex)
        {
            return current is { } key ? (done, ex, key, true) : (0, ex, null, false);
        }
        return (done, null, null, false);
    }

    /// <summary>
    /// Write a scalar on a freshly cloned element: in place when the template
    /// had it present, else by promoting it, since an absent field has no
    /// bytes to overwrite (NOT_SCALAR).
    /// </summary>
    private void WriteField(int blockIdx, PathStep[] path, int fieldIdx, byte[] bytes)
    {
        try
        {
            loader.SetScalarField(blockIdx, path, fieldIdx, bytes);
        }
        catch (CrimsonSaveException ex) when (ex.ErrorCode == CrimsonErrorCode.NotScalar)
        {
            loader.SetScalarFieldPresent(blockIdx, path, fieldIdx, makePresent: true, bytes);
        }
    }
}
