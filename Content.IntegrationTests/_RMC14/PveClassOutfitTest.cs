using System.Linq;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server._RMCPvE;
using Content.Shared._RMC14.Armor.Firewalk;
using Content.Shared._RMC14.Armor.ThermalCloak;
using Content.Shared._RMC14.Weapons.Ranged.Flamer;
using Content.Shared.Foldable;
using Content.Shared._RMC14.Stealth;
using Content.Shared._RMC14.Weapons.Ranged.Whitelist;
using Content.Shared._RMCPvE;
using Content.Shared.Inventory;
using Content.Shared.Storage.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.UnitTesting;

namespace Content.IntegrationTests._RMC14;

public sealed class PveClassOutfitTest : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    [Test]
    public async Task EachSpecialistSeesTheirCaseAndNoOtherSpecialty()
    {
        var prototypes = Server.ResolveDependency<IPrototypeManager>();
        var shop = Server.System<PveRaidSystem>();
        await Server.WaitAssertion(() =>
        {
            var role = SEntMan.EnsureComponent<PveClassComponent>(SPlayer);
            (PveSpecialization Specialty, EntProtoId Case)[] cases =
            [
                (PveSpecialization.Sniper, "CMSniperEquipmentCase"),
                (PveSpecialization.Sniper, "RMCAntiMaterielEquipmentCase"),
                (PveSpecialization.Scout, "RMCScoutSpecEquipmentCase"),
                (PveSpecialization.Grenadier, "RMCGrenadeSpecEquipmentCase"),
                (PveSpecialization.Demolitionist, "RMCDemoSpecEquipmentCase"),
                (PveSpecialization.Pyro, "RMCPyroSpecEquipmentCase"),
            ];
            var cash = SEntMan.SpawnEntity("RMCSpaceCash1000", SEntMan.GetCoordinates(PlayerCoords));
            Assert.That(HandSys.TryPickup(SPlayer, cash), Is.True);
            foreach (var (specialty, kit) in cases)
            {
                role.Training = new(PveClass.Specialist, specialty);
                SEntMan.Dirty(SPlayer, role);
                var offers = shop.VisibleStock(SPlayer, PveService.Arms).ToDictionary(row => row.Id);
                foreach (var section in new[] { "Оружие/", "Боеприпасы/", "Снаряжение/" })
                {
                    var first = offers.Values.First(row => row.Category.StartsWith(section));
                    Assert.That(PveClassEquipment.RequiredTraining(first.Id), Is.EqualTo(role.Training), section);
                }
                Assert.That(offers.ContainsKey("CMArmorM3Light"), Is.True);
                Assert.That(offers.ContainsKey("RMCWeaponFlamer"), Is.True);
                foreach (var id in offers.Keys)
                {
                    if (PveClassEquipment.RequiredTraining(id) is { } requirement && id != "RMCExplosivePlastic")
                        Assert.That(requirement, Is.EqualTo(role.Training), id);
                }
                Assert.That(prototypes.Index(kit).TryGetComponent<StorageFillComponent>("StorageFill", out var fill), Is.True);
                foreach (var entry in fill!.Contents)
                {
                    var id = entry.PrototypeId!.Value.Id;
                    Assert.That(offers.ContainsKey(id), Is.True, $"{specialty}: missing {id}");
                }
                var forbidden = specialty == PveSpecialization.Scout ? "CMArmorM45" : "RMCArmorM3Scout";
                Assert.That(offers.ContainsKey(forbidden), Is.False);
                Assert.That(shop.Buy(SPlayer, PveService.Arms, forbidden), Is.False);
            }
            Assert.That(Server.System<PveStashSystem>().Cash(SPlayer).Sum(c => c.Comp.Count), Is.EqualTo(1000));
        });
    }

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
                    var wearer = SEntMan.EnsureComponent<PveClassComponent>(SPlayer);
                    wearer.Training = required ?? default;
                    SEntMan.Dirty(SPlayer, wearer);
                    Assert.That(HandSys.TryPickup(SPlayer, item), Is.True, id);
                    Assert.That(stash.Supported(item), Is.True, Describe(item));
                    SEntMan.DeleteEntity(item);
                }
            });
        });
    }

    [Test]
    public async Task PyroCanActivateProtectionAndSwitchTanks()
    {
        var inventory = Server.System<InventorySystem>();
        await Server.WaitAssertion(() =>
        {
            var role = SEntMan.EnsureComponent<PveClassComponent>(SPlayer);
            var position = SEntMan.GetCoordinates(PlayerCoords);
            var armor = SEntMan.SpawnEntity("CMArmorM35", position);
            var pack = SEntMan.SpawnEntity("RMCBackpackBroiler", position);
            role.Training = new(PveClass.Specialist, PveSpecialization.Grenadier);
            Assert.That(inventory.TryEquip(SPlayer, armor, "outerClothing"), Is.False);
            Assert.That(inventory.TryEquip(SPlayer, pack, "back"), Is.False);
            role.Training = new(PveClass.Specialist, PveSpecialization.Pyro);
            SEntMan.EnsureComponent<PyroWhitelistComponent>(SPlayer);
            SEntMan.Dirty(SPlayer, role);
            Assert.That(inventory.TryEquip(SPlayer, armor, "outerClothing"), Is.True);
            Assert.That(inventory.TryEquip(SPlayer, pack, "back"), Is.True);
            SEntMan.EventBus.RaiseLocalEvent(armor, new FirewalkActivateActionEvent { Performer = SPlayer });
            Assert.That(SEntMan.HasComponent<ActiveFirewalkerComponent>(SPlayer), Is.True);
            foreach (var tank in new[] { 1, 2, 0 })
            {
                SEntMan.EventBus.RaiseLocalEvent(pack, new RMCBroilerActionEvent { Performer = SPlayer });
                Assert.That(SEntMan.GetComponent<RMCBroilerComponent>(pack).ActiveTank, Is.EqualTo(tank));
            }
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
            var tarp = SEntMan.SpawnEntity("RMCThermalTarpFolded", position);
            var fold = Server.System<FoldableSystem>();
            var folded = SEntMan.GetComponent<FoldableComponent>(tarp);
            Assert.That(fold.CanToggleFold(tarp, folded), Is.True);
            SEntMan.EnsureComponent<PveHubMapComponent>(MapData.MapUid);
            Assert.That(fold.CanToggleFold(tarp, folded), Is.False);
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
            Assert.That(Server.System<PveStashSystem>().Supported(cloak), Is.True);
        });
    }
}
