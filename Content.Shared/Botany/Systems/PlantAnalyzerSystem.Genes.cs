using System.Linq;
using Content.Shared.ActionBlocker;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Inventory;
using Robust.Shared.Containers;
using Robust.Shared.Audio;

namespace Content.Shared.Botany.Systems;

public sealed partial class PlantAnalyzerSystem
{
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private InventorySystem _inventory = default!;
    [Dependency] private SharedContainerSystem _containers = default!;
    [Dependency] private ActionBlockerSystem _blocker = default!;
    [Dependency] private PlantHolderSystem _holders = default!;

    private static readonly SoundPathSpecifier GeneExtractionSound = new(
        "/Audio/Machines/scan_finish.ogg", AudioParams.Default.WithVolume(-8f));

    private bool IsLivingSpecimen(PlantAnalyzerComponent analyzer, EntityUid target) =>
        analyzer.Plant == target && !TerminatingOrDeleted(target) && !EntityManager.IsQueuedForDeletion(target) &&
        TryComp<PlantHolderComponent>(target, out var holder) && !holder.Dead && holder.Health > 0 &&
        _plant.TryGetTray(target, out var tray) && tray.Comp.PlantEntity == target &&
        !TerminatingOrDeleted(tray.Owner) && !EntityManager.IsQueuedForDeletion(tray.Owner);

    // Gene writes and selector actions still require the active analyzer exactly as before.
    private bool CanReachScan(Entity<PlantAnalyzerComponent> ent, EntityUid user, EntityUid target) =>
        _hands.GetActiveItem(user) == ent.Owner && CanAccessScanTarget(ent, user, target);

    private bool CanAccessScanTarget(Entity<PlantAnalyzerComponent> ent, EntityUid user, EntityUid target) =>
        _toggle.IsActivated(ent.Owner) && _interaction.InRangeAndAccessible(user, target) &&
        _blocker.CanInteract(user, target) && _blocker.CanUseHeldEntity(user, ent.Owner);

    // Reading does not require the active hand, but the analyzer must remain in this
    // actor's own accessible inventory. Open storage is allowed only if its ownership
    // chain leads back to the actor's hands or equipped slots. A nearby dropped item
    // or an analyzer another player is holding must never continue the scan remotely.
    private bool CanObserveScan(Entity<PlantAnalyzerComponent> ent, EntityUid user, EntityUid target)
    {
        if (!CanAccessScanTarget(ent, user, target) ||
            !_interaction.InRangeAndAccessible(user, ent.Owner))
            return false;

        var carried = _inventory.GetHandOrInventoryEntities(user);
        var item = ent.Owner;
        while (!carried.Contains(item))
        {
            if (!_containers.TryGetContainingContainer((item, null, null), out var container) ||
                !_interaction.CanAccessViaStorage(user, item, container))
                return false;

            item = container.Owner;
        }

        return true;
    }

    private bool IsSeedSpecimen(PlantAnalyzerComponent analyzer, EntityUid target, out SeedComponent? seed)
    {
        seed = null;
        return !TerminatingOrDeleted(target) && !EntityManager.IsQueuedForDeletion(target) &&
            TryComp(target, out seed) && analyzer.Plant == seed.PlantData && analyzer.PlantProtoId == seed.PlantProtoId &&
            (seed.PlantData is not { } snapshot || (!TerminatingOrDeleted(snapshot) &&
                !EntityManager.IsQueuedForDeletion(snapshot) && Transform(snapshot).ParentUid == target));
    }

    private void OnGeneMessage(Entity<PlantAnalyzerComponent> ent, ref PlantGeneMessage args)
    {
        if (_net.IsClient || ent.Comp.User != args.Actor || ent.Comp.GeneRevision != args.Revision ||
            ent.Comp.Target is not { } target || TerminatingOrDeleted(target) || EntityManager.IsQueuedForDeletion(target) ||
            GetNetEntity(target) != args.Target || !_ui.IsUiOpen(ent.Owner, PlantAnalyzerUiKey.Key, args.Actor) ||
            !CanReachScan(ent, args.Actor, target))
            return;

        var isSeed = IsSeedSpecimen(ent.Comp, target, out var seed);
        if (!isSeed && !IsLivingSpecimen(ent.Comp, target))
            return;
        if (!_ui.TryGetUiState<BotanyAnalyzerState>(ent.Owner, PlantAnalyzerUiKey.Key, out var preview) ||
            preview.Target != args.Target || !preview.CanEdit || preview.IsSeed != isSeed)
            return;

        var bank = ent.Comp.Bank;
        var gene = args.Gene;
        var requested = args.Value;
        if (args.Action == PlantGeneAction.Clear)
        {
            var i = bank.FindIndex(s => s.Gene == gene && s.Value == requested);
            if (i < 0)
                return;
            AnalyzerGeneSample.SpendOne(bank, i);
        }
        else
        {
            var genes = new Dictionary<PlantGene, float>();
            ReadGenes(ent.Comp, genes);
            if (!genes.TryGetValue(args.Gene, out var current) ||
                !preview.Genes.TryGetValue(args.Gene, out var shown) || current != shown)
            {
                UpdateAnalyzerUi(ent);
                return;
            }
            if (args.Action == PlantGeneAction.Capture)
            {
                PlantHolderComponent? donor = null;
                if (!isSeed && (!TryComp(target, out donor) || donor.ExtractedGenes.Contains(gene)))
                    return;
                if (!AnalyzerGeneSample.TryCapture(bank, gene, current))
                    return;
                donor?.ExtractedGenes.Add(gene);
                PlayGeneExtractionSound(ent.Owner, args.Actor);
                if (isSeed)
                {
                    // The packet is gone, but its successful extraction should not shut
                    // the bank in the player's face. Keep the final reading until rescan.
                    var last = preview.ReadOnlyCopy(++ent.Comp.GeneRevision);
                    last.Bank = [.. bank];
                    ent.Comp.Target = null;
                    ent.Comp.Plant = null;
                    ent.Comp.PlantProtoId = null;
                    Dirty(ent);
                    _active.Remove(ent.Owner);
                    _ui.SetUiState(ent.Owner, PlantAnalyzerUiKey.Key, last);
                    QueueDel(target);
                    return;
                }
            }
            else if (args.Action == PlantGeneAction.Apply)
            {
                var i = bank.FindIndex(s => s.Gene == gene && s.Value == requested);
                if (i < 0 || !bank[i].CanApply(genes))
                    return;
                var editable = isSeed ? _botany.EnsureEditableSeedSnapshot((target, seed!)) : target;
                if (editable is not { } uid || !TryComp<PlantComponent>(uid, out var plant))
                    return;
                if (isSeed && ent.Comp.Plant != uid)
                {
                    ent.Comp.Plant = uid;
                    Dirty(ent);
                }
                WriteGene(uid, plant, bank[i], !isSeed);
                AnalyzerGeneSample.SpendOne(bank, i);
            }
            else
                return;
        }
        ent.Comp.GeneRevision++;
        UpdateAnalyzerUi(ent);
    }

    // The sample was captured on the server. Audio is optional feedback for the
    // actor only, never a condition for accepting the capture or paying a seed.
    private void PlayGeneExtractionSound(EntityUid analyzer, EntityUid actor)
    {
        try
        {
            _audio.PlayEntity(GeneExtractionSound, actor, analyzer);
        }
        catch (Exception e)
        {
            Log.Warning($"Gene extraction feedback unavailable: {e}");
        }
    }

    private void ReadGenes(PlantAnalyzerComponent analyzer, Dictionary<PlantGene, float> genes)
    {
        if (!_botany.TryGetPlantComponent<PlantComponent>(analyzer.Plant, analyzer.PlantProtoId, out var p))
            return;
        genes[PlantGene.Endurance] = p.Endurance;
        genes[PlantGene.Yield] = p.Yield;
        genes[PlantGene.Lifespan] = p.Lifespan;
        genes[PlantGene.Maturation] = p.Maturation;
        genes[PlantGene.Production] = p.Production;
        genes[PlantGene.Potency] = p.Potency;
    }

    private void WriteGene(EntityUid uid, PlantComponent plant, AnalyzerGeneSample sample, bool living)
    {
        switch (sample.Gene)
        {
            case PlantGene.Endurance: plant.Endurance = sample.Value; break;
            case PlantGene.Yield: plant.Yield = (int) sample.Value; break;
            case PlantGene.Lifespan: plant.Lifespan = sample.Value; break;
            case PlantGene.Maturation: plant.Maturation = sample.Value; break;
            case PlantGene.Production: plant.Production = sample.Value; break;
            case PlantGene.Potency: plant.Potency = sample.Value; break;
            default: throw new ArgumentOutOfRangeException(nameof(sample));
        }
        Dirty(uid, plant);
        if (living && sample.Gene == PlantGene.Endurance)
            _holders.AdjustsHealth(uid, 0);
    }
}
