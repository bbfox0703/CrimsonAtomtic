using CrimsonAtomtic.RustInterop;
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
                    + " " + UiText.Get("MountUseSigil", "Load the game and use the sigil from Quest Artifacts to finish the unlock."));
            }
            case MountUnlockKind.DragonTransplant:
                return await UnlockDragonAsync(entry);
            default:
                return (false, UiText.Format("MountUnsupported", "Unsupported unlock kind: {0}.", entry.Kind));
        }
    }

    /// <summary>
    /// Unlock the dragon: insert its real <c>_mercenaryDataList</c> element
    /// (a charKey swap on a generic clone CTDs — the element content must
    /// match the charKey), then inject its identity / summon knowledge and
    /// fill its HP. See <see cref="DragonService"/>.
    /// </summary>
    private async Task<(bool Ok, string Message)> UnlockDragonAsync(MountEntry entry)
    {
        if (_loadedPath is null || Summary is not { Blocks: { } blocks })
        {
            return (false, UiText.Get("DialogNoSaveLoaded", "No save loaded."));
        }
        var document = _documentNumber;
        // Held from the first read: what the lists hold decides what is added.
        using var writeGate = await WriteGate.EnterAsync().ConfigureAwait(true);
        if (document != _documentNumber)
        {
            return (false, RefuseForAnotherSave());
        }
        var dragons = new DragonService(loader, _loadedPath, blocks);
        if (dragons.Load() is not { } list)
        {
            return (false, UiText.Get("MountNoMercList", "No MercenaryClanSaveData._mercenaryDataList in this save."));
        }
        // A dragon already there (an earlier run whose knowledge was
        // incomplete) is kept, so running the unlock again repairs it.
        var dragonAlreadyPresent = list.DragonIndex >= 0;
        if (!dragonAlreadyPresent)
        {
            try
            {
                await Task.Run(() => dragons.Insert(list));
            }
            catch (CrimsonSaveException ex)
            {
                return (false, UiText.Format("DragonInsertFailed", "The dragon could not be inserted: {0}", ErrorText.Of(ex)));
            }
            catch (InvalidOperationException ex)
            {
                return (false, UiText.Format("DragonInsertFailed", "The dragon could not be inserted: {0}", ErrorText.Of(ex)));
            }
        }

        // Inject the dragon's identity / summon knowledge (the proven 187-key
        // "no-quests" set), filtered to what's not already present. A
        // knowledge failure here is non-fatal — the element already landed —
        // so we report it as a warning.
        var kApplied = 0;
        var knowledgeComplete = false;
        string knowledgeNote;
        var knowledge = new KnowledgeService(loader, _loadedPath, blocks);
        var ctx = knowledge.Resolve(out var kErr);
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
                knowledgeComplete = true;
                knowledgeNote = " " + UiText.Get("DragonKnowPresent", "Knowledge already present.");
            }
            else
            {
                var (applied, injectErr, _) = await Task.Run(() => knowledge.Append(ctx, toAdd));
                kApplied = applied;
                knowledgeComplete = injectErr is null;
                knowledgeNote = " " + (injectErr is null
                    ? UiText.Format("DragonKnowAdded", "+ {0} knowledge key(s).", applied)
                    : UiText.Format("DragonKnowFailed", "Knowledge inject failed: {0}.", ErrorText.Of(injectErr)));
            }
        }

        // Fill the inserted/existing dragon's HP to full (the element was
        // captured mid-fight at 1032/2500). Runs on both the fresh and the
        // already-present paths so a half-done earlier run gets healed too.
        var (hpChanged, hpFull, hpNote) = await FillDragonHpAsync(dragons);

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

        if (!changed && knowledgeComplete && hpFull)
        {
            return (true, UiText.Get("DragonAlreadyFull",
                "Dragon already fully unlocked (element + all knowledge + full HP). "
                + "If it still won't summon, the issue is outside the save."));
        }
        var outcome = (dragonAlreadyPresent
                ? UiText.Get("DragonWasPresent", "The dragon was already in the save.")
                : UiText.Get("DragonUnlocked", "Dragon unlocked: real element transplanted."))
            + knowledgeNote + hpNote;
        // Nothing was repaired and something is still missing or unknown.
        if (!changed)
        {
            return (false, outcome);
        }
        // Without its knowledge the dragon cannot be summoned.
        return (true, knowledgeComplete
            ? outcome + " " + UiText.Get("DragonLoadInGame", "Load in-game to summon.")
            : outcome);
    }

    /// <summary>Whether the dragon's HP was raised, whether it is full now, and a fragment for the result message.</summary>
    private static async Task<(bool Changed, bool Full, string Note)> FillDragonHpAsync(DragonService dragons)
    {
        var unknown = (false, false,
            " " + UiText.Get("DragonHpUnknown", "Its HP could not be read, so it was left as it is."));
        if (dragons.Load() is not { } list)
        {
            return unknown;
        }
        try
        {
            return await Task.Run(() => dragons.FillHp(list)) switch
            {
                true => (true, true, " " + UiText.Format("DragonHpFilled", "HP filled to {0}.", MountCatalog.DragonFullHp)),
                false => (false, true, " " + UiText.Get("DragonHpAlreadyFull", "HP already full.")),
                null => unknown,
            };
        }
        catch (CrimsonSaveException ex)
        {
            return (false, false, " " + UiText.Format("DragonHpFillFailed", "HP fill failed: {0}.", ErrorText.Of(ex)));
        }
    }
}
