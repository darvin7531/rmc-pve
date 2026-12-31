using System;
using System.Linq;
using Content.Client.Inventory;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server._RMCPvE;
using Content.Shared._RMC14.Armor.Firewalk;
using Content.Shared._RMC14.Armor.ThermalCloak;
using Content.Shared._RMC14.Weapons.Ranged.Flamer;
using Content.Shared.Foldable;
using Content.Shared._RMC14.Stealth;
using Content.Shared._RMC14.Weapons.Ranged.Whitelist;
using Content.Shared._RMCPvE;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.FixedPoint;
using Content.Shared.Inventory;
using Content.Shared.Storage.Components;
using Content.Shared.Weapons.Ranged.Events;
using Robust.Shared.Prototypes;
using Robust.Shared.Containers;
using Robust.Shared.ContentPack;
using Robust.Shared.GameObjects;
using Robust.Shared.Utility;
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

    [TestCase(true, false)]
    [TestCase(true, true)]
    [TestCase(false, true)]
    public async Task PyroCanReinsertBroilerTanks(bool worn, bool fromLocker)
    {
        var inventory = Server.System<InventorySystem>();
        var clientInventory = Client.System<ClientInventorySystem>();
        var slots = Server.System<ItemSlotsSystem>();
        var containers = Server.System<SharedContainerSystem>();
        var solutions = Server.System<SharedSolutionContainerSystem>();
        var stash = Server.System<PveStashSystem>();
        var files = Server.ResolveDependency<IResourceManager>().UserData;
        var directory = new ResPath($"/pve-stash/{ServerSession.UserId.UserId:N}");
        Assert.That(files.IsDir(directory), Is.False);
        EntityUid pack = default;
        EntityUid[] tanks = [];
        string[] names = ["Tank1", "Tank2", "Tank3"];
        EntityUid Tank(string name) => containers.GetContainer(pack, name).ContainedEntities.Single();
        var count = 0;
        try
        {
            await Server.WaitAssertion(() =>
            {
                SEntMan.EnsureComponent<PveHubMapComponent>(MapData.MapUid);
                var role = SEntMan.EnsureComponent<PveClassComponent>(SPlayer);
                role.Training = new(PveClass.Specialist, PveSpecialization.Pyro);
                SEntMan.EnsureComponent<PyroWhitelistComponent>(SPlayer);
                SEntMan.Dirty(SPlayer, role);
                pack = SEntMan.SpawnEntity("RMCBackpackBroiler", SEntMan.GetCoordinates(PlayerCoords));
                count = SEntMan.Count<RMCFlamerTankComponent>();
                var blue = Tank("Tank2");
                Assert.That(solutions.TryGetSolution(blue, "rmc_flamer_tank", out var fuel, out _), Is.True);
                solutions.SplitSolution(fuel!.Value, FixedPoint2.New(125));
                if (fromLocker)
                {
                    // Leave a vacancy before saving so the first click tests insertion, not ejection.
                    Assert.That(slots.TryEject(pack, "Tank2", SPlayer, out var removed), Is.True);
                    Assert.That(removed, Is.EqualTo(blue));
                    Assert.That(HandSys.TryPickup(SPlayer, pack), Is.True);
                    Assert.That(stash.Execute(SPlayer, ["put"], ServerSession, _ => { }), Is.True);
                    var key = Guid.Empty;
                    Assert.That(stash.Execute(SPlayer, ["list"], ServerSession, _ => { },
                        (entry, _, _) => key = entry), Is.True);
                    Assert.That(stash.Execute(SPlayer, ["take", key.ToString("N")], ServerSession, _ => { }), Is.True);
                    pack = HandSys.GetActiveItem(SPlayer)!.Value;
                }
                Assert.That(inventory.TryEquip(SPlayer, pack, "back"), Is.True);
                if (!worn)
                {
                    Assert.That(inventory.TryUnequip(SPlayer, "back"), Is.True);
                    Assert.That(containers.IsEntityInContainer(pack), Is.False);
                }
                tanks = [Tank("Tank1"), blue, Tank("Tank3")];
                Assert.That(tanks.Select(t => SEntMan.GetComponent<MetaDataComponent>(t).EntityPrototype!.ID),
                    Is.EqualTo(new[] { "RMCTankFlamerLarge", "RMCTankFlamerLargeB", "RMCTankFlamerLargeX" }));
                if (fromLocker)
                    Assert.That(HandSys.TryPickup(SPlayer, blue), Is.True);
            });

            async Task UsePack()
            {
                if (worn)
                {
                    await RunTicks(3);
                    await Client.WaitPost(() => clientInventory.UIInventoryActivate("back"));
                    await RunTicks(3);
                }
                else
                    await Server.WaitPost(() => InteractSys.UserInteraction(SPlayer,
                        SEntMan.GetComponent<TransformComponent>(pack).Coordinates, pack));
            }

            foreach (var index in new[] { 1, 0, 2 })
            {
                var name = names[index];
                await Server.WaitAssertion(() =>
                {
                    if (!fromLocker || index != 1)
                    {
                        Assert.That(slots.TryGetSlot(pack, name, out var slot), Is.True, name);
                        Assert.That(slots.TryEjectToHands(pack, slot!, SPlayer), Is.True, name);
                    }
                    Assert.That(HandSys.GetActiveItem(SPlayer), Is.EqualTo(tanks[index]), name);
                    Assert.That(containers.TryGetContainer(pack, name, out var before) && before.Count > 0, Is.False, name);
                });
                await UsePack();
                await Server.WaitAssertion(() =>
                {
                    Assert.That(containers.TryGetContainer(pack, name, out var after) && after.ContainedEntities is [var item] && item == tanks[index],
                        Is.True, $"{name}: registered={slots.TryGetSlot(pack, name, out _)}, held={HandSys.GetActiveItem(SPlayer)}");
                    Assert.That(names.Select(Tank), Is.EqualTo(tanks));
                    Assert.That(HandSys.EnumerateHeld(SPlayer), Is.Empty);
                    Assert.That(SEntMan.Count<RMCFlamerTankComponent>(), Is.EqualTo(count));
                });
            }

            var spare = await PlaceInHands("RMCTankFlamerLarge");
            await UsePack();
            await Server.WaitAssertion(() =>
            {
                Assert.That(HandSys.GetActiveItem(SPlayer), Is.EqualTo(SEntMan.GetEntity(spare)));
                Assert.That(names.Select(Tank), Is.EqualTo(tanks));
                Assert.That(HandSys.TryDrop(SPlayer), Is.True);
                if (!worn)
                    Assert.That(inventory.TryEquip(SPlayer, pack, "back"), Is.True);
                var gun = SEntMan.SpawnEntity("RMCWeaponFlamerSpec", SEntMan.GetCoordinates(PlayerCoords));
                Assert.That(HandSys.TryPickup(SPlayer, gun), Is.True);
                foreach (var expected in new[] { 125, 250, 250 })
                {
                    SEntMan.EventBus.RaiseLocalEvent(pack, new RMCBroilerActionEvent { Performer = SPlayer });
                    var ammo = new GetAmmoCountEvent();
                    SEntMan.EventBus.RaiseLocalEvent(gun, ref ammo);
                    Assert.That(ammo.Count, Is.EqualTo(expected));
                }
            });
        }
        finally
        {
            if (files.IsDir(directory))
                files.Delete(directory);
        }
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
