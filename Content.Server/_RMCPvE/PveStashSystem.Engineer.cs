using Content.Server._RMC14.Trigger;
using Content.Shared._RMC14.Entrenching;
using Content.Shared._RMC14.Explosion;
using Content.Shared._RMC14.Item.Deploy;
using Content.Shared._RMC14.Sentry;
using Content.Shared._RMC14.Xenonids.Acid;
using Content.Shared.Actions.Components;
using Content.Shared.Atmos.Components;
using Content.Shared.CombatMode;
using Content.Shared.DeviceNetwork.Components;
using Content.Shared.Explosion.Components;
using Content.Shared.Stacks;
using Content.Shared.Sticky.Components;
using Content.Shared.Storage;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._RMCPvE;

public sealed partial class PveStashSystem
{
    private bool EngineerItem(EntityUid item, string proto)
    {
        if (EntityManager.IsQueuedForDeletion(item) || Transform(item).Anchored ||
            HasComp<ActiveTimerTriggerComponent>(item) || HasComp<TriggerOnThrowEndComponent>(item) ||
            HasComp<ActiveTriggerOnThrowEndComponent>(item) || HasComp<DamageableCorrodingComponent>(item) ||
            HasComp<TimedCorrodingComponent>(item) || TryComp(item, out FlammableComponent? fire) && fire.OnFire)
            return false;

        var children = ItemChildren(item);
        var template = _prototypes.Index<EntityPrototype>(proto);
        var factory = EntityManager.ComponentFactory;
        if (template.TryComp(out SentryComponent? model, factory))
        {
            if (!TryComp(item, out SentryComponent? sentry) || sentry.Mode != SentryMode.Item || sentry.Camera != null ||
                !TryComp(item, out RMCDeployableEquipmentComponent? deploy) || deploy.DeployedState != DeployedState.Undeployed ||
                !_containers.TryGetContainer(item, model.ContainerSlotId, out var slot) || children != slot.Count + 1 ||
                !_containers.TryGetContainer(item, ActionsContainerComponent.ContainerId, out var actions) ||
                actions.ContainedEntities is not [var toggle] || MetaData(toggle).EntityPrototype?.ID != "ActionCombatModeToggle" ||
                !TryComp(item, out CombatModeComponent? combat) || combat.CombatToggleActionEntity != toggle ||
                !TryComp(toggle, out ActionComponent? action) || action.AttachedEntity != item || !SafeRound(toggle))
                return false;

            return slot.Count == 0 || slot.ContainedEntities is [var mag] && model.StartingMagazine is { } magazine &&
                MetaData(mag).EntityPrototype?.ID == magazine.Id && EngineerItem(mag, magazine.Id);
        }

        if (template.TryComp(out BallisticAmmoProviderComponent? load, factory))
        {
            if (!TryComp(item, out BallisticAmmoProviderComponent? feed) || feed.Capacity != load.Capacity ||
                feed.Proto?.Id != load.Proto?.Id || feed.UnspawnedCount < 0 || feed.Count > load.Capacity ||
                !_containers.TryGetContainer(item, "ballistic-ammo", out var rounds) ||
                feed.Entities.Count != rounds.Count || children != rounds.Count)
                return false;

            foreach (var round in feed.Entities)
            {
                if (!rounds.Contains(round) || !SafeRound(round))
                    return false;
                var id = MetaData(round).EntityPrototype?.ID;
                if (proto == "RMCMagazineSentryShotgun")
                {
                    if (ShellType(id) != "RMCShellShotgunBuckshot" || !TryComp(round, out StackComponent? shell) ||
                        shell.Count != 1 || shell.Unlimited || shell.StackTypeId != "RMCShellShotgunBuckshot")
                        return false;
                }
                else if (id != load.Proto?.Id)
                    return false;
            }
            return true;
        }

        if (template.TryComp(out StackComponent? stack, factory))
        {
            if (!TryComp(item, out StackComponent? actual) || actual.StackTypeId != stack.StackTypeId || actual.Unlimited ||
                actual.MaxCountOverride != stack.MaxCountOverride || actual.Count <= 0 || actual.Count > _stacks.GetMaxCount(stack))
                return false;

            // The base sheet prototypes create one inert solution child, including paper on wooden planks.
            var name = proto switch
            {
                "CMSheetMetal" or "CMSheetPlasteel" => "steel",
                "CMSheetGlass" or "CMSheetGlassReinforced" => "glass",
                "RMCPlankWood" => "paper",
                _ => null,
            };
            if (name == null)
                return children == 0;
            return children == 1 && _solutions.TryGetSolution(item, name, out var child, out var solution) &&
                solution.Volume == 0 && Transform(child.Value.Owner).ParentUid == item && SafeRound(child.Value.Owner);
        }

        if (proto is "CMBeltUtility" or "RMCBeltConstruction")
        {
            if (!TryComp(item, out StorageComponent? belt) || belt.Container.Count != children || belt.StoredItems.Count != children)
                return false;
            foreach (var child in belt.Container.ContainedEntities)
            {
                if (!belt.StoredItems.ContainsKey(child) || HasComp<StorageComponent>(child) || !LooseItem(child))
                    return false;
            }
            return true;
        }

        if (!SafeRound(item))
            return false;
        return proto switch
        {
            "RMCExplosiveClaymoreMine" => TryComp(item, out RMCLandmineComponent? mine) && !mine.Armed &&
                mine.ShotStacks == 0 && HasComp<ExplosiveComponent>(item),
            "RMCExplosiveBreachingCharge" or "RMCExplosivePlastic" => HasComp<ExplosiveComponent>(item) &&
                TryComp(item, out StickyComponent? sticky) && sticky.StuckTo == null &&
                (!TryComp(item, out RMCBreachingChargeComponent? charge) || !charge.DirectionSet),
            "CMMultitool" => !TryComp(item, out NetworkConfiguratorComponent? tool) ||
                tool.ActiveDeviceList == null && tool.ActiveDeviceLink == null && tool.DeviceLinkTarget == null && tool.Devices.Count == 0,
            "CMEntrenchingTool" => TryComp(item, out EntrenchingToolComponent? shovel) &&
                shovel.TotalLayers >= 0 && shovel.TotalLayers <= shovel.LayersPerDig,
            "CMScrewdriver" or "CMWrench" or "CMWirecutter" => true,
            _ => false,
        };
    }
}

public sealed partial class PveRaidSystem
{
    private int EngineerValue(EntityUid item, string id, int value)
    {
        var template = _catalog.Index<EntityPrototype>(id);
        var factory = EntityManager.ComponentFactory;
        if (template.TryComp(out StackComponent? stack, factory))
            return value * _stacks.GetCount(item) / stack.Count;

        // The shop price includes the factory load; ResaleValue adds the actual magazine below.
        if (template.TryComp(out SentryComponent? model, factory) && model.StartingMagazine is { } mag)
            return value - Prices[mag.Id] / 2;

        if (TryComp(item, out BallisticAmmoProviderComponent? feed))
        {
            var worth = value * feed.Count / feed.Capacity;
            // Reloaded buckshot is also a separately priced physical child.
            foreach (var round in feed.Entities)
                worth -= ResaleValue(round);
            return worth;
        }
        return value;
    }
}
