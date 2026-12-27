using System.Linq;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server._RMCPvE;
using Content.Shared._RMC14.Armor.ThermalCloak;
using Content.Shared._RMC14.Stealth;
using Content.Shared._RMC14.Weapons.Ranged.Whitelist;
using Content.Shared._RMCPvE;
using Content.Shared.Inventory;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.UnitTesting;

namespace Content.IntegrationTests._RMC14;

public sealed class PveClassOutfitTest : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    [Test]
    public async Task OutfitterSellsCompleteAndStorableGear()
    {
        await Server.WaitAssertion(() =>
        {
            var stash = Server.System<PveStashSystem>();
            var shop = Server.System<PveRaidSystem>();
            var containers = Server.System<SharedContainerSystem>();
            var coords = SEntMan.GetCoordinates(PlayerCoords);
            string Describe(EntityUid uid)
            {
                var id = SEntMan.GetComponent<MetaDataComponent>(uid).EntityPrototype?.ID;
                if (!SEntMan.HasComponent<ContainerManagerComponent>(uid))
                    return id ?? "?";
                return id + "(" + string.Join(", ", containers.GetAllContainers(uid).Where(c => c.Count > 0)
                    .SelectMany(c => c.ContainedEntities.Select(child => $"{c.ID}:{Describe(child)}"))) + ")";
            }
            Assert.Multiple(() =>
            {
                foreach (var (service, _, id, price, required) in PveClassEquipment.AdditionalStock)
                {
                    Assert.That(PveRaidSystem.Supplies[service].Single(s => s.Id == id).Price, Is.EqualTo(price), id);
                    Assert.That(PveClassEquipment.RequiredTraining(id), Is.EqualTo(required), id);
                    var item = SEntMan.SpawnEntity(id, coords);
                    Assert.That(stash.Supported(item), Is.True, Describe(item));
                    Assert.That(shop.ResaleValue(item), Is.InRange(1, price - 1), id);
                    SEntMan.DeleteEntity(item);
                }
            });
        });
    }

    [Test]
    public async Task ScoutMantleRequiresTrainingAndMatchingArmor()
    {
        await Server.WaitAssertion(() =>
        {
            var inventory = Server.System<InventorySystem>();
            var user = SPlayer;
            var role = SEntMan.EnsureComponent<PveClassComponent>(user);
            var position = SEntMan.GetCoordinates(PlayerCoords);
            var armor = SEntMan.SpawnEntity("RMCArmorM3Scout", position);
            var cloak = SEntMan.SpawnEntity("RMCBackpackScout", position);
            var helmet = SEntMan.SpawnEntity("RMCArmorHelmetM3Scout", position);
            role.Training = new(PveClass.Specialist, PveSpecialization.Sniper);
            Assert.That(inventory.TryEquip(user, armor, "outerClothing"), Is.False);
            Assert.That(inventory.TryEquip(user, helmet, "head"), Is.False);
            role.Training = new(PveClass.Specialist, PveSpecialization.Scout);
            SEntMan.EnsureComponent<ScoutWhitelistComponent>(user);
            SEntMan.Dirty(user, role);
            Assert.That(inventory.TryEquip(user, cloak, "back"), Is.False);
            Assert.That(inventory.TryEquip(user, armor, "outerClothing"), Is.True);
            Assert.That(inventory.TryEquip(user, helmet, "head"), Is.True);
            Assert.That(inventory.TryEquip(user, cloak, "back"), Is.True);
            var activate = new ThermalCloakTurnInvisibleActionEvent { Performer = user };
            SEntMan.EventBus.RaiseLocalEvent(cloak, activate);
            Assert.That(SEntMan.HasComponent<EntityActiveInvisibleComponent>(user), Is.True);
            Assert.That(inventory.TryUnequip(user, "back"), Is.True);
        });
    }
}
