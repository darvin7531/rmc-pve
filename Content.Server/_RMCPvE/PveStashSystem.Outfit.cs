using System.Collections.Generic;
using System.Linq;
using Content.Shared._RMCPvE;
using Content.Shared.Actions.Components;
using Content.Shared.Storage;
using Robust.Shared.Containers;

namespace Content.Server._RMCPvE;

public sealed partial class PveStashSystem
{
    private static readonly HashSet<string> OutfitIds = PveClassEquipment.OutfitStock.Select(row => row.Id).ToHashSet();

    private bool OutfitItem(EntityUid item, string proto)
    {
        if (EntityManager.IsQueuedForDeletion(item))
            return false;
        var remaining = ItemChildren(item);
        if (remaining == 0)
            return true;
        if (!TryComp(item, out ContainerManagerComponent? manager))
            return false;

        // Only the factory assistant kits can contain other storage gear.
        var kit = proto is "RMCKitLoader" or "RMCKitSpotter";
        TryComp(item, out StorageComponent? storage);
        foreach (var slot in _containers.GetAllContainers(item, manager))
        {
            foreach (var child in slot.ContainedEntities)
            {
                remaining--;
                if (slot.ID == "solution@food")
                {
                    if (!_solutions.TryGetSolution(item, "food", out var source, out var fabric) ||
                        source.Value.Owner != child || ItemChildren(child) != 0 || fabric.MaxVolume != 10 ||
                        fabric.GetTotalPrototypeQuantity("Fiber") != fabric.Volume)
                        return false;
                    continue;
                }
                if (MetaData(child).EntityPrototype?.ID is not { } id)
                    return false;
                if (slot.ID == "rmc_visor_one" && id == "RMCVisorSquadIntegrated" && ItemChildren(child) == 0 ||
                    proto == "RMCArmorHelmetM3Scout" && slot.ID == "rmc_rotary_phone_telephone" &&
                    id == "RMCTelephoneScout" && ItemChildren(child) == 0)
                    continue;
                if (slot.ID == ActionsContainerComponent.ContainerId)
                {
                    if (ItemChildren(child) != 0 || !HasComp<ActionComponent>(child) ||
                        id is not ("ActionToggleLight" or "RMCActionGhilliePreparePosition" or "RMCActionFireShield" or
                            "RMCActionToggleCloak" or "CMActionToggleScoutVision" or "RMCActionTelephoneScout" or
                            "RMCActionSpotTarget" or "RMCActionBroiler" or "CMActionToggleScope" or "RMCActionCycleVisor"))
                        return false;
                    continue;
                }
                if (proto == "RMCBackpackBroiler")
                {
                    if (slot.ID == "item" ? id != "RMCWeaponFlamerSpec" :
                        slot.ID is not ("Tank1" or "Tank2" or "Tank3") ||
                        id is not ("RMCTankFlamer" or "RMCTankFlamerLarge" or "RMCTankFlamerLargeB" or "RMCTankFlamerLargeX"))
                        return false;
                }
                else if (proto is "RMCScoutShoes" or "CMBeltKnifeFilled" or "RMCPouchBayonetFill")
                {
                    if (id is not ("RMCM5Bayonet" or "CMM11Knife") || ItemChildren(child) != 0)
                        return false;
                    continue;
                }
                else if (storage != null && slot == storage.Container)
                {
                    if (!storage.StoredItems.ContainsKey(child) || storage.StoredItems.Count != slot.Count)
                        return false;
                }
                else if (proto is not ("RMCScabbardShotgun" or "RMCBeltHolsterSMG" or "RMCPouchPistol"))
                    return false;

                if (OutfitIds.Contains(id) && HasComp<StorageComponent>(child) &&
                    (!kit || id is not ("CMBackpackSniper" or "RMCSatchelDemoSpec" or "CMArmorM45" or
                        "RMCArmorM3TDemo" or "CMArmorHelmetM45" or "RMCArmorHelmetM3TDemo")))
                    return false;
                if (!LooseItem(child))
                    return false;
            }
        }
        return remaining == 0;
    }
}
