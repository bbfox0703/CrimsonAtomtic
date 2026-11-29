using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.SaveModel;
using CrimsonAtomtic.Ui.Services;

namespace CrimsonAtomtic.Ui.ViewModels;

/// <summary>
/// Unlocking mounts: sigil items and the dragon.
/// </summary>
public sealed partial class MainWindowViewModel
{
    /// <summary>
    /// Apply the unlock for one <see cref="MountEntry"/>, dispatching on its
    /// <see cref="MountEntry.Kind"/>: sigil mounts get the sigil item granted
    /// into Quest Artifacts (use in-game to finish); the dragon gets its real
    /// element transplanted + knowledge injected. Returns <c>(ok, message)</c>.
    /// </summary>
    internal async Task<(bool Ok, string Message)> UnlockMountAsync(MountEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        switch (entry.Kind)
        {
            case MountUnlockKind.SigilGrant:
            {
                var (ok, msg) = await GrantItemToContainerAsync(
                    MountCatalog.QuestArtifactsInventoryKey, entry.SigilItemKey);
                if (!ok)
                {
                    return (false, msg);
                }
                return (true, msg
                    + " Load the game and USE the sigil from Quest Artifacts to finish the unlock.");
            }
            case MountUnlockKind.DragonTransplant:
                return await UnlockDragonAsync(entry);
            default:
                return (false, $"Unsupported unlock kind: {entry.Kind}.");
        }
    }

    /// <summary>
    /// Unlock the dragon: insert its real <c>_mercenaryDataList</c> element
    /// (a charKey swap on a generic clone CTDs — the element content must
    /// match the charKey), then inject its identity / summon knowledge and
    /// fill its HP. See <see cref="InsertDragonElementAsync"/>.
    /// </summary>
    private async Task<(bool Ok, string Message)> UnlockDragonAsync(MountEntry entry)
    {
        if (_loadedPath is null || Summary is not { Blocks: { } blocks })
        {
            return (false, "No save loaded.");
        }
        var tgt = LoadMercList(loader, _loadedPath, blocks);
        if (tgt is null)
        {
            return (false, UiText.Get("MountNoMercList", "No MercenaryClanSaveData._mercenaryDataList in this save."));
        }
        // If the dragon element is already present (e.g. an earlier run added
        // the element but with an incomplete knowledge set), skip the
        // transplant and fall through to the knowledge inject below — this
        // makes the unlock idempotent and lets a half-done run be repaired.
        var dragonAlreadyPresent = false;
        foreach (var el in tgt.Value.Elements)
        {
            foreach (var f in el.Fields)
            {
                if (string.Equals(f.Name, SaveSchemaNames.CharacterKey, StringComparison.Ordinal)
                    && SaveFieldValues.TryParseUInt(f.Value, out var ck)
                    && ck == MountCatalog.DragonCharacterKey)
                {
                    dragonAlreadyPresent = true;
                    break;
                }
            }
            if (dragonAlreadyPresent)
            {
                break;
            }
        }

        if (!dragonAlreadyPresent)
        {
            var graftError = await InsertDragonElementAsync(tgt.Value);
            if (graftError is not null)
            {
                return (false, graftError);
            }
        }

        // Inject the dragon's identity / summon knowledge (the proven 187-key
        // "no-quests" set), filtered to what's not already present. A
        // knowledge failure here is non-fatal — the element already landed —
        // so we report it as a warning.
        var kApplied = 0;
        string knowledgeNote;
        var ctx = ResolveKnowledgeList(blocks, out var kErr);
        if (ctx is null)
        {
            knowledgeNote = " " + UiText.Format("DragonKnowSkipped", "Knowledge inject skipped: {0}", kErr);
        }
        else
        {
            var toAdd = MountCatalog.DragonKnowledgeKeys
                .Where(k => !ctx.ExistingKeys.Contains(k))
                .ToList();
            if (toAdd.Count == 0)
            {
                knowledgeNote = " " + UiText.Get("DragonKnowPresent", "Knowledge already present.");
            }
            else
            {
                var (applied, injectErr, _) = await ApplyKnowledgeInjectAsync(ctx, toAdd);
                kApplied = applied;
                knowledgeNote = " " + (injectErr is null
                    ? UiText.Format("DragonKnowAdded", "+ {0} knowledge key(s).", applied)
                    : UiText.Format("DragonKnowFailed", "Knowledge inject failed: {0}.", injectErr.Message));
            }
        }

        // Fill the inserted/existing dragon's HP to full (the element was
        // captured mid-fight at 1032/2500). Runs on both the fresh and the
        // already-present paths so a half-done earlier run gets healed too.
        var (hpChanged, hpNote) = await FillDragonHpAsync();

        RefreshSelectedBlockSilently();

        // Only dirty the save if something actually changed (a re-run with the
        // element + all 187 keys + full HP already in place is a no-op).
        var changed = !dragonAlreadyPresent || kApplied > 0 || hpChanged;
        if (changed)
        {
            IsDirty = true;
            Journal.Log(UiText.Get("JournalCatMountUnlock", "Mount unlock"), dragonAlreadyPresent
                ? UiText.Format("JournalDragonPresent",
                    "Dragon already present — injected {0} knowledge key(s){1}", kApplied, hpNote)
                : UiText.Format("JournalDragonTransplant",
                    "Transplanted dragon (charKey {0}) + {1} knowledge key(s){2}",
                    MountCatalog.DragonCharacterKey, kApplied, hpNote));
            OnPropertyChanged(nameof(WindowTitle));
        }

        if (dragonAlreadyPresent && kApplied == 0 && !hpChanged)
        {
            return (true, UiText.Get("DragonAlreadyFull",
                "Dragon already fully unlocked (element + all knowledge + full HP). "
                + "If it still won't summon, the issue is outside the save."));
        }
        return (true,
            (dragonAlreadyPresent
                ? UiText.Get("DragonWasPresent", "Dragon element was already present — injected the missing knowledge.")
                : UiText.Get("DragonUnlocked", "Dragon unlocked: real element transplanted."))
            + knowledgeNote + hpNote + " " + UiText.Get("DragonLoadInGame", "Load in-game to summon."));
    }

    /// <summary>
    /// Fill the (already-present) dragon's <c>_currentHp</c> to
    /// <see cref="MountCatalog.DragonFullHp"/>. The field is a plain u64; it
    /// is only written when it is present, 8 bytes wide and below full, so
    /// an unexpected layout is never touched. Returns <c>(changed, note)</c>:
    /// <c>changed</c> is true only when HP was actually raised; <c>note</c>
    /// is a short status fragment for the result message.
    /// </summary>
    private async Task<(bool Changed, string Note)> FillDragonHpAsync()
    {
        using var writeGate = await WriteGate.EnterAsync().ConfigureAwait(true);
        if (_loadedPath is null || Summary is not { Blocks: { } blocks })
        {
            return (false, string.Empty);
        }
        var merc = LoadMercList(loader, _loadedPath, blocks);
        if (merc is null)
        {
            return (false, string.Empty);
        }

        // Find the dragon element + its _currentHp field.
        var dragonIdx = -1;
        DecodedFieldRow? hpField = null;
        for (var i = 0; i < merc.Value.Elements.Count && dragonIdx < 0; i++)
        {
            var el = merc.Value.Elements[i];
            if (FindFieldByName(el, SaveSchemaNames.CharacterKey) is { } ckField
                && SaveFieldValues.TryParseUInt(ckField.Value, out var ck)
                && ck == MountCatalog.DragonCharacterKey)
            {
                dragonIdx = i;
                hpField = FindFieldByName(el, "_currentHp");
            }
        }
        if (hpField is not { Present: true, MetaSize: 8 }
            || !SaveFieldValues.TryParseUInt(hpField.Value, out var current))
        {
            return (false, string.Empty);
        }
        if (current >= MountCatalog.DragonFullHp)
        {
            return (false, " " + UiText.Get("DragonHpAlreadyFull", "HP already full."));
        }

        var path = new[] { new PathStep((uint)merc.Value.ListFieldIndex, (uint)dragonIdx) };
        var blockIdx = merc.Value.BlockIndex;
        var hpFieldIdx = hpField.FieldIndex;
        var bytes = BitConverter.GetBytes(MountCatalog.DragonFullHp);
        CrimsonSaveException? error = null;
        await Task.Run(() =>
        {
            try { loader.SetScalarField(blockIdx, path, hpFieldIdx, bytes); }
            catch (CrimsonSaveException ex) { error = ex; }
        });
        return error is not null
            ? (false, " " + UiText.Format("DragonHpFillFailed", "HP fill failed: {0}.", error.Message))
            : (true, " " + UiText.Format("DragonHpFilled", "HP filled to {0}.", MountCatalog.DragonFullHp));
    }

    /// <summary>
    /// Insert the dragon's real <c>_mercenaryDataList</c> element into the
    /// loaded save (a charKey swap on a generic clone CTDs — the element
    /// content must match the charKey). crimson-rs rebuilds
    /// <see cref="MountCatalog.DragonElementTemplateHex"/> under THIS save's
    /// schema by field name, so the element fits whichever patch wrote the
    /// save. The inserted element is re-numbered (fresh u64
    /// <c>_mercenaryNo</c>) and de-flagged as main so it doesn't displace the
    /// player's active mount. Returns <c>null</c> on success, else an error
    /// message.
    /// </summary>
    private async Task<string?> InsertDragonElementAsync(
        (int BlockIndex, int ListFieldIndex, IReadOnlyList<BlockDetails> Elements) tgt)
    {
        using var writeGate = await WriteGate.EnterAsync().ConfigureAwait(true);
        if (_loadedPath is not { } savePath)
        {
            return "No save loaded.";
        }

        // Append at the tail; pick a collision-free _mercenaryNo (u64).
        var insertAt = tgt.Elements.Count;
        ulong maxMercNo = 0;
        foreach (var el in tgt.Elements)
        {
            foreach (var f in el.Fields)
            {
                if (string.Equals(f.Name, SaveSchemaNames.MercenaryNo, StringComparison.Ordinal)
                    && f.Present && SaveFieldValues.TryParseUInt(f.Value, out var mn) && mn > maxMercNo)
                {
                    maxMercNo = mn;
                }
            }
        }
        var newMercNo = maxMercNo + 1;

        var template = Convert.FromHexString(MountCatalog.DragonElementTemplateHex);
        var blockIdx = tgt.BlockIndex;
        var listFieldIdx = tgt.ListFieldIndex;
        Exception? error = null;
        await Task.Run(() =>
        {
            try
            {
                // One batch: a dragon that cannot get its own _mercenaryNo
                // would collide with the captured element's number, so the
                // insert is rolled back instead of kept.
                loader.RunDeferred(() =>
                {
                    loader.ListInsertElementTemplate(
                        blockIdx, ReadOnlySpan<PathStep>.Empty, listFieldIdx, insertAt, template);
                    // Field indices come from the element just built, i.e. from
                    // this save's schema — they move between patches.
                    var list = FindFieldByName(loader.LoadBlockDetails(savePath, blockIdx), SaveSchemaNames.MercenaryDataList);
                    var dragon = list?.Elements is { } els && insertAt < els.Count ? els[insertAt] : null;
                    var dragonPath = new[] { new PathStep((uint)listFieldIdx, (uint)insertAt) };
                    if (dragon is null || FindFieldByName(dragon, SaveSchemaNames.MercenaryNo) is not { Present: true } mercNo)
                    {
                        throw new InvalidOperationException("the inserted dragon has no _mercenaryNo to make unique");
                    }
                    loader.SetScalarField(blockIdx, dragonPath, mercNo.FieldIndex, BitConverter.GetBytes(newMercNo));
                    // Clear _isMainMercenary so the dragon doesn't displace the
                    // player's current active mount on load.
                    if (FindFieldByName(dragon, "_isMainMercenary") is { Present: true } isMain)
                    {
                        loader.SetScalarField(blockIdx, dragonPath, isMain.FieldIndex, new byte[] { 0 });
                    }
                });
            }
            catch (Exception ex) when (ex is CrimsonSaveException or InvalidOperationException)
            {
                error = ex;
            }
        });

        return error is not null
            ? $"Dragon element insert failed: {error.Message}"
              + (error is CrimsonSaveException cse ? $" (code {cse.ErrorCode})." : ".")
            : null;
    }

    /// <summary>
    /// Locate <c>MercenaryClanSaveData._mercenaryDataList</c> on a loader and
    /// return its block index, list field index, and current elements. Used
    /// by the dragon unlock. Returns <c>null</c> when the block / field is
    /// absent.
    /// </summary>
    private static (int BlockIndex, int ListFieldIndex, IReadOnlyList<BlockDetails> Elements)? LoadMercList(
        ISaveLoader ld, string savePath, IReadOnlyList<BlockSummary> blocks)
    {
        var b = FindFirstBlockByClassName(blocks, SaveSchemaNames.MercenaryClanSaveData);
        if (b is null)
        {
            return null;
        }
        BlockDetails d;
        try { d = ld.LoadBlockDetails(savePath, b.Index); }
        catch (CrimsonSaveException) { return null; }
        var listField = FindFieldByName(d, SaveSchemaNames.MercenaryDataList);
        if (listField?.Elements is not { } elements)
        {
            return null;
        }
        return (b.Index, listField.FieldIndex, elements);
    }
}
