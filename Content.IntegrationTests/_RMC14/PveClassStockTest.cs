using System;
using System.Collections.Generic;
using System.Linq;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server._RMC14.Trigger;
using Content.Server._RMCPvE;
using Content.Server.Power.Components;
using Content.Server.Power.EntitySystems;
using Content.Shared._RMCPvE;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Explosion.Components;
using Content.Shared.FixedPoint;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.Containers;
using Robust.Shared.ContentPack;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Utility;
using Robust.UnitTesting;

namespace Content.IntegrationTests._RMC14;

public sealed class PveClassStockTest : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    [Test]
    public async Task PurchaseUsesAssignedClassBeforeCharging()
    {
        var stash = Server.System<PveStashSystem>();
        var shop = Server.System<PveRaidSystem>();
        await Server.WaitAssertion(() =>
        {
            const string rifle = "WeaponRifleM4SPRCustom";
            var cash = SEntMan.SpawnEntity("RMCSpaceCash1000", SEntMan.GetCoordinates(PlayerCoords));
            Assert.That(HandSys.TryPickup(SPlayer, cash), Is.True);
            int Balance() => stash.Cash(SPlayer).Sum(c => c.Comp.Count);
            Assert.That(shop.Buy(SPlayer, PveService.Arms, rifle), Is.False);
            var role = SEntMan.EnsureComponent<PveClassComponent>(SPlayer);
            role.Training = new(PveClass.Rifleman);
            SEntMan.Dirty(SPlayer, role);
            Assert.That(shop.Buy(SPlayer, PveService.Arms, rifle), Is.False);
            role.Training = new(PveClass.Specialist, PveSpecialization.Sniper);
            SEntMan.Dirty(SPlayer, role);
            Assert.That(shop.Buy(SPlayer, PveService.Arms, rifle), Is.False);
            Assert.That(Balance(), Is.EqualTo(1000));
            Assert.That(HandSys.EnumerateHeld(SPlayer), Is.EquivalentTo(new[] { cash }));
            role.Training = new(PveClass.Specialist, PveSpecialization.Scout);
            SEntMan.Dirty(SPlayer, role);
            Assert.That(shop.Buy(SPlayer, PveService.Ammo, rifle), Is.False);
            Assert.That(shop.Buy(SPlayer, PveService.Arms, rifle), Is.True);
            Assert.That(Balance(), Is.EqualTo(250));
            var issued = HandSys.EnumerateHeld(SPlayer).Single(item => item != cash);
            Assert.That(SEntMan.GetComponent<MetaDataComponent>(issued).EntityPrototype?.ID, Is.EqualTo(rifle));
        });
    }

    [Test]
    public async Task ClassStockSurvivesLockerWithoutRefills()
    {
        var stash = Server.System<PveStashSystem>();
        var shop = Server.System<PveRaidSystem>();
        var guns = Server.System<SharedGunSystem>();
        var slots = Server.System<ItemSlotsSystem>();
        var containers = Server.System<SharedContainerSystem>();
        var solutions = Server.System<SharedSolutionContainerSystem>();
        var batteries = Server.System<BatterySystem>();
        var files = Server.ResolveDependency<IResourceManager>().UserData;
        var directory = new ResPath($"/pve-stash/{ServerSession.UserId.UserId:N}");
        Assert.That(files.IsDir(directory), Is.False);
        try
        {
            await Server.WaitAssertion(() =>
            {
                SEntMan.EnsureComponent<PveHubMapComponent>(MapData.MapUid);
                var role = SEntMan.EnsureComponent<PveClassComponent>(SPlayer);
                var position = SEntMan.GetCoordinates(PlayerCoords);
                EntityUid SpawnItem(string id) => SEntMan.SpawnEntity(id, position);
                EntityUid Child(EntityUid holder, string slot) => containers.GetContainer(holder, slot).ContainedEntities.Single();
                string Id(EntityUid uid) => SEntMan.GetComponent<MetaDataComponent>(uid).EntityPrototype!.ID;
                int Ammo(EntityUid uid)
                {
                    var ammo = new GetAmmoCountEvent();
                    SEntMan.EventBus.RaiseLocalEvent(uid, ref ammo);
                    return ammo.Count;
                }
                bool Locker(params string[] args) => stash.Execute(SPlayer, args, ServerSession, _ => { });
                var covered = new HashSet<PveTraining>();
                Assert.That(PveClassEquipment.RequiredTraining("RMCWeaponRifleM54CStripped"), Is.Null);
                foreach (var (_, id, price) in PveRaidSystem.Supplies.Values.SelectMany(list => list))
                {
                    var required = PveClassEquipment.RequiredTraining(id);
                    if (required == null && id is not ("RMCWeaponRifleM54CE2" or "CMMagazineRifleM54CE2") &&
                        !PveClassEquipment.AdditionalStock.Any(row => row.Id == id))
                        continue;
                    covered.Add(required ?? default);
                    role.Training = required ?? default;
                    SEntMan.Dirty(SPlayer, role);
                    var item = SpawnItem(id);
                    Assert.That(stash.Supported(item), Is.True, id);
                    var full = shop.ResaleValue(item);
                    Assert.That(full, Is.InRange(1, price - 1), id);
                    switch (id)
                    {
                        case "CMM96SSniperRifle" or "WeaponRifleM4SPRCustom" or "RMCWeaponRifleM54CE2":
                            var magazine = Child(item, "gun_magazine");
                            Assert.That(PveClassEquipment.RequiredTraining(Id(magazine)), Is.EqualTo(required));
                            guns.SetBallisticUnspawned((magazine, SEntMan.GetComponent<BallisticAmmoProviderComponent>(magazine)), 4);
                            break;
                        case "WeaponLauncherM83" or "RMCWeaponLauncherM5ATL":
                            var provider = SEntMan.GetComponent<BallisticAmmoProviderComponent>(item);
                            var grenade = id == "WeaponLauncherM83";
                            Assert.That(Ammo(item), Is.EqualTo(grenade ? 6 : 1));
                            guns.SetBallisticUnspawned((item, provider), grenade ? 2 : 0);
                            var round = SpawnItem(grenade ? "CMGrenadeHighExplosive" : "RMCRocket84mm");
                            var before = shop.ResaleValue(item);
                            Assert.That(guns.TryAmmoInsert(item, provider, round, SPlayer, item, 0), Is.True);
                            Assert.That(shop.ResaleValue(item), Is.EqualTo(before + shop.ResaleValue(round)));
                            break;
                        case "RMCWeaponFlamerSpec":
                            var tank = SpawnItem("RMCTankFlamerLarge");
                            Assert.That(solutions.TryGetSolution(tank, "rmc_flamer_tank", out var source, out _), Is.True);
                            solutions.SplitSolution(source!.Value, FixedPoint2.New(125));
                            Assert.That(slots.TryInsert(item, "gun_magazine", tank, null), Is.True);
                            Assert.That(shop.ResaleValue(item), Is.EqualTo(full + 50));
                            break;
                        case "RMCBackpackBroiler":
                            var blueTank = Child(item, "Tank2");
                            Assert.That(Id(blueTank), Is.EqualTo("RMCTankFlamerLargeB"));
                            Assert.That(solutions.TryGetSolution(blueTank, "rmc_flamer_tank", out var blue, out _), Is.True);
                            solutions.SplitSolution(blue!.Value, FixedPoint2.New(125));
                            Assert.That(shop.ResaleValue(item), Is.EqualTo(full - 60));
                            break;
                        case "CMDefibrillator":
                            batteries.SetCharge(Child(item, "cell_slot"), 330);
                            break;
                    }
                    var worth = shop.ResaleValue(item);
                    Assert.That(HandSys.TryPickup(SPlayer, item), Is.True, id);
                    Assert.That(Locker("put"), Is.True, id);
                    Assert.That(SEntMan.EntityExists(item), Is.False, id);
                    var entries = new List<Guid>();
                    Assert.That(stash.Execute(SPlayer, ["list"], ServerSession, _ => { },
                        (key, _, _) => entries.Add(key)), Is.True);
                    var token = entries.Single().ToString("N");
                    Assert.That(Locker("take", token), Is.True, id);
                    var restored = HandSys.GetActiveItem(SPlayer)!.Value;
                    Assert.That(Id(restored), Is.EqualTo(id));
                    Assert.That(shop.ResaleValue(restored), Is.EqualTo(worth), id);
                    switch (id)
                    {
                        case "CMM96SSniperRifle" or "WeaponRifleM4SPRCustom" or "RMCWeaponRifleM54CE2":
                            Assert.That(Ammo(Child(restored, "gun_magazine")), Is.EqualTo(4), id);
                            break;
                        case "WeaponLauncherM83" or "RMCWeaponLauncherM5ATL":
                            Assert.That(Ammo(restored), Is.EqualTo(id == "WeaponLauncherM83" ? 3 : 1), id);
                            var loaded = Child(restored, "ballistic-ammo");
                            Assert.That(PveClassEquipment.RequiredTraining(Id(loaded)), Is.EqualTo(required));
                            SEntMan.EnsureComponent<ActiveTimerTriggerComponent>(loaded);
                            Assert.That(stash.Supported(restored), Is.False, id);
                            break;
                        case "RMCWeaponFlamerSpec":
                            Assert.That(Ammo(restored), Is.EqualTo(125));
                            break;
                        case "RMCBackpackBroiler":
                            Assert.That(solutions.TryGetSolution(Child(restored, "Tank2"), "rmc_flamer_tank", out _, out var remaining), Is.True);
                            Assert.That(remaining!.Volume.Int(), Is.EqualTo(125));
                            break;
                        case "CMDefibrillator":
                            Assert.That(SEntMan.GetComponent<BatteryComponent>(Child(restored, "cell_slot")).CurrentCharge, Is.EqualTo(330));
                            break;
                        case "CMGrenadeHighExplosive":
                            SEntMan.EnsureComponent<TriggerOnThrowEndComponent>(restored);
                            Assert.That(Locker("put"), Is.False);
                            Assert.That(HandSys.GetActiveItem(SPlayer), Is.EqualTo(restored));
                            break;
                    }
                    SEntMan.DeleteEntity(restored);
                    Assert.That(Locker("take", token), Is.False, id);
                }
                Assert.That(covered.Select(t => t.Class).Distinct(), Is.EquivalentTo(Enum.GetValues<PveClass>()));
                Assert.That(covered.Select(t => t.Specialization).Distinct(), Is.EquivalentTo(Enum.GetValues<PveSpecialization>()));
            });
        }
        finally
        {
            if (files.IsDir(directory))
                files.Delete(directory);
        }
    }
}
