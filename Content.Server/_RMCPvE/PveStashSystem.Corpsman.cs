using System;
using System.Collections.Generic;
using System.Linq;
using Content.Server._RMC14.Trigger;
using Content.Server.Storage.Components;
using Content.Shared._RMC14.Chemistry.PillBottle;
using Content.Shared._RMC14.Medical.IV;
using Content.Shared._RMC14.Medical.Scanner;
using Content.Shared._RMC14.Medical.Stasis;
using Content.Shared._RMC14.Xenonids.Acid;
using Content.Shared.Actions.Components;
using Content.Shared.Atmos.Components;
using Content.Shared.Buckle;
using Content.Shared.Buckle.Components;
using Content.Shared.Chemistry.Components.SolutionManager;
using Content.Shared.Explosion.Components;
using Content.Shared.FixedPoint;
using Content.Shared.Foldable;
using Content.Shared.Mobs.Components;
using Content.Shared.Stacks;
using Content.Shared.Storage;
using Content.Shared.Storage.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._RMCPvE;

public sealed partial class PveStashSystem
{
    [Dependency] private readonly FoldableSystem _foldable = default!;
    [Dependency] private readonly SharedBuckleSystem _medicalBuckle = default!;

    private bool SafeMedicalPart(EntityUid item) => !EntityManager.IsQueuedForDeletion(item) &&
        !Transform(item).Anchored && !HasComp<MobStateComponent>(item) && !HasComp<ExplosiveComponent>(item) &&
        !HasComp<ActiveTimerTriggerComponent>(item) && !HasComp<TriggerOnThrowEndComponent>(item) &&
        !HasComp<ActiveTriggerOnThrowEndComponent>(item) && !HasComp<DamageableCorrodingComponent>(item) &&
        !HasComp<TimedCorrodingComponent>(item) && (!TryComp(item, out FlammableComponent? fire) || !fire.OnFire);

    private bool CorpsmanItem(EntityUid item, string proto)
    {
        if (!SafeMedicalPart(item))
            return false;

        var children = ItemChildren(item);
        var template = _prototypes.Index<EntityPrototype>(proto);
        if (template.TryGetComponent<SolutionContainerManagerComponent>("SolutionContainerManager", out var manager))
        {
            // Compare against the actual recipe, including fractional doses and mixed medicines.
            if (manager.Solutions is not { Count: 1 } recipes)
                return false;
            var (name, recipe) = recipes.Single();
            if (!_solutions.TryGetSolution(item, name, out var source, out var liquid) ||
                Transform(source.Value.Owner).ParentUid != item || !SafeMedicalPart(source.Value.Owner) ||
                ItemChildren(source.Value.Owner) != 0 || MetaData(source.Value.Owner).EntityPrototype != null ||
                !TryComp(source.Value.Owner, out ContainedSolutionComponent? relation) ||
                relation.Container != item || relation.ContainerName != name || liquid.MaxVolume != recipe.MaxVolume ||
                liquid.Volume < 0 || liquid.Volume > recipe.Volume || liquid.Contents.Count > recipe.Contents.Count)
                return false;

            var total = FixedPoint2.Zero;
            foreach (var (reagent, quantity) in liquid.Contents)
            {
                if (quantity <= 0 || liquid.GetReagentQuantity(reagent) != quantity ||
                    liquid.GetTotalPrototypeQuantity(reagent.Prototype.Id) > recipe.GetReagentQuantity(reagent))
                    return false;
                total += quantity;
            }
            if (total != liquid.Volume || name == "food" && total != recipe.Volume)
                return false;
            children--;
        }

        // A labelled bottle can sit in a kit, but may only contain its own tablets.
        if (proto.StartsWith("CMPillCanister", StringComparison.Ordinal))
        {
            if (!TryComp(item, out RMCBreakablePillBottleComponent? bottle) || bottle.Broken ||
                !TryComp(item, out StorageComponent? pills) || children > 16 ||
                children != pills.StoredItems.Count || children != pills.Container.ContainedEntities.Count)
                return false;
            var expected = "CMPill" + proto["CMPillCanister".Length..];
            foreach (var pill in pills.Container.ContainedEntities)
            {
                if (!pills.StoredItems.ContainsKey(pill) || MetaData(pill).EntityPrototype?.ID != expected ||
                    !CorpsmanItem(pill, expected))
                    return false;
            }
            return true;
        }

        switch (proto)
        {
            case "CMHealthAnalyzer":
                return children == 0 && TryComp(item, out HealthScannerComponent? scanner) && scanner.Target == null;
            case "CMBloodPackFull":
                return children == 0 && TryComp(item, out BloodPackComponent? pack) && pack.AttachedTo == null && pack.Solution == "pack";
            case "CMBurnKit10" or "CMTraumaKit10":
                return children == 0 && TryComp(item, out StackComponent? stack) && !stack.Unlimited &&
                    stack.Count is > 0 and <= 10 && stack.StackTypeId == (proto == "CMBurnKit10" ? "CMBurnKit" : "CMTraumaKit");
            case "CMRollerBedSpawnFolded" or "CMPortableSurgicalBedSpawnFolded":
                return children == 0 && _foldable.IsFolded(item) && TryComp(item, out StrapComponent? strap) &&
                    !strap.Enabled && strap.BuckledEntities.Count == 0;
            case "CMStasisBagFolded" or "CMBodyBagFolded":
                return children == 0 && _foldable.IsFolded(item) && !_medicalBuckle.IsBuckled(item) &&
                    TryComp(item, out EntityStorageComponent? bag) && !bag.Open && bag.Contents.ContainedEntities.Count == 0 &&
                    (proto == "CMBodyBagFolded" || TryComp(item, out CMStasisBagComponent? stasis) &&
                        stasis.StasisMaxTime == TimeSpan.FromMinutes(15) && stasis.StasisLeft > TimeSpan.Zero &&
                        stasis.StasisLeft <= stasis.StasisMaxTime);
            case "RMCGlassesMedicalHUDGlasses":
                return children == 1 && MedicalPart(ActionsContainerComponent.ContainerId, "RMCActionToggleMedhud");
            case "CMArmorHelmetM10Medic" or "RMCArmorHelmetM10MedicWhite":
                // The cycle action is created lazily on first pickup; both visors are permanent.
                return TryComp(item, out StorageComponent? helmet) && helmet.StoredItems.Count == 0 &&
                    MedicalPart("rmc_visor_one", "RMCVisorMedicalAdvancedIntegrated") &&
                    MedicalPart("rmc_visor_two", "RMCVisorSquadIntegrated") &&
                    (children == 2 || children == 3 && MedicalPart(ActionsContainerComponent.ContainerId, "RMCActionCycleVisor"));
            default:
                return children == 0 && !HasComp<StorageComponent>(item);
        }

        bool MedicalPart(string slot, string id) => _containers.TryGetContainer(item, slot, out var container) &&
            container.ContainedEntities is [var part] && MetaData(part).EntityPrototype?.ID == id &&
            Transform(part).ParentUid == item && SafeMedicalPart(part) && ItemChildren(part) == 0 &&
            (slot != ActionsContainerComponent.ContainerId || HasComp<ActionComponent>(part));
    }
}

public sealed partial class PveRaidSystem
{
    private int CorpsmanValue(EntityUid item, string id, int value)
    {
        if (id is "CMTraumaKit10" or "CMBurnKit10")
            return value * _stacks.GetCount(item) / 10;
        if (id == "CMStasisBagFolded")
        {
            var bag = Comp<CMStasisBagComponent>(item);
            return (int) (value * bag.StasisLeft.Ticks / bag.StasisMaxTime.Ticks);
        }

        var template = _catalog.Index<EntityPrototype>(id);
        // ResaleValue adds the actual contents later, even after an item was taken out or replaced.
        if (template.TryGetComponent<StorageFillComponent>("StorageFill", out var kit))
        {
            foreach (var entry in kit.Contents)
            {
                if (entry.PrototypeId is { } part)
                    value -= entry.Amount * (Prices.GetValueOrDefault(part.Id) / 2);
            }
            return Math.Max(0, value);
        }

        if (id == "CMBloodPackFull" || id.EndsWith("AutoInjector", StringComparison.Ordinal))
        {
            var name = id == "CMBloodPackFull" ? "pack" : "pen";
            if (!_solutions.TryGetSolution(item, name, out _, out var liquid) || liquid.MaxVolume <= 0)
                return 0;
            return value * liquid.Volume.Value / liquid.MaxVolume.Value;
        }
        return value;
    }
}
