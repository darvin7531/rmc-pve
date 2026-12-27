using System;
using System.Collections.Generic;
using System.Linq;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server._RMCPvE;
using Content.Server.Explosion.EntitySystems;
using Content.Shared._RMC14.Weapons.Ranged.Whitelist;
using Content.Shared._RMCPvE;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Explosion.Components;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Weapons.Ranged.Systems;
using Content.Shared.Wieldable;
using Content.Shared.Wieldable.Components;
using Robust.Shared.Containers;
using Robust.Shared.ContentPack;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Utility;
using Robust.UnitTesting;

namespace Content.IntegrationTests._RMC14;

public sealed class PveClassOrdnanceTest : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    private EntityUid SpawnItem(string id) => SEntMan.SpawnEntity(id, SEntMan.GetCoordinates(PlayerCoords));
    private string Id(EntityUid item) => SEntMan.GetComponent<MetaDataComponent>(item).EntityPrototype!.ID;

    private void Train(PveSpecialization spec)
    {
        var role = SEntMan.EnsureComponent<PveClassComponent>(SPlayer);
        role.Training = spec == PveSpecialization.None ? new(PveClass.Rifleman) : new(PveClass.Specialist, spec);
        SEntMan.Dirty(SPlayer, role);
    }

    [TestCase("RMCMK80", "CMMagazinePistolMK80", "RCMBulletPistol9mmSquashHead", 18, PveSpecialization.None)]
    [TestCase("RMCXM43E1AntiMaterielRifle", "RMCMagazineSniperXM43E1AntiMateriel", "RMCBulletSniper10x99mmAntiMateriel", 8, PveSpecialization.Sniper)]
    public async Task SidearmAndAntiMaterielRifleFire(string weapon, string magazine, string projectile, int capacity, PveSpecialization spec)
    {
        var guns = Server.System<SharedGunSystem>();
        var wield = Server.System<SharedWieldableSystem>();
        var containers = Server.System<SharedContainerSystem>();
        EntityUid gun = default;
        BallisticAmmoProviderComponent Feed() => SEntMan.GetComponent<BallisticAmmoProviderComponent>(
            containers.GetContainer(gun, SharedGunSystem.MagazineSlot).ContainedEntities.Single());
        List<EntityUid> Fire() => guns.AttemptShoot((gun, SEntMan.GetComponent<GunComponent>(gun)), SPlayer,
            SEntMan.GetCoordinates(TargetCoords)) ?? [];
        await Server.WaitAssertion(() =>
        {
            Train(PveSpecialization.None);
            SEntMan.EnsureComponent<PveHubMapComponent>(MapData.MapUid);
            gun = SpawnItem(weapon);
            var mag = containers.GetContainer(gun, SharedGunSystem.MagazineSlot).ContainedEntities.Single();
            Assert.That(Id(mag), Is.EqualTo(magazine));
            Assert.That(Feed().Count, Is.EqualTo(capacity));
            Assert.That(HandSys.TryPickup(SPlayer, gun), Is.True);
            if (spec == PveSpecialization.Sniper)
                Assert.That(wield.TryWield(gun, SEntMan.GetComponent<WieldableComponent>(gun), SPlayer), Is.False);
        });
        if (spec == PveSpecialization.Sniper)
        {
            // TryWield starts UseDelay even when WieldAttemptEvent denies the first user.
            await Pair.RunSeconds(2);
            await Server.WaitAssertion(() =>
            {
                Train(spec);
                SEntMan.EnsureComponent<SniperWhitelistComponent>(SPlayer);
                Assert.That(wield.TryWield(gun, SEntMan.GetComponent<WieldableComponent>(gun), SPlayer), Is.True);
            });
            await Pair.RunSeconds(2); // XM43E1 takes 1.2 seconds to shoulder.
            await Server.WaitAssertion(() =>
            {
                Assert.That(Fire(), Is.Empty);
                Assert.That(Feed().Count, Is.EqualTo(capacity));
                SEntMan.RemoveComponent<PveHubMapComponent>(MapData.MapUid);
            });
        }
        await Server.WaitAssertion(() =>
        {
            var feed = Feed();
            var bullet = Fire().Single();
            Assert.That(Id(bullet), Is.EqualTo(projectile));
            Assert.That(feed.Count, Is.EqualTo(capacity - 1));
            SEntMan.DeleteEntity(bullet);
        });
    }

    [Test]
    public async Task RemovingMagazineDoesNotBypassHubSafety()
    {
        var guns = Server.System<SharedGunSystem>();
        var slots = Server.System<ItemSlotsSystem>();
        var containers = Server.System<SharedContainerSystem>();
        await Server.WaitAssertion(() =>
        {
            Train(PveSpecialization.None);
            SEntMan.EnsureComponent<PveHubMapComponent>(MapData.MapUid);
            var rifle = SpawnItem("RMCWeaponRifleM54C");
            var incendiary = SpawnItem("RMCMagazineRifleM54CIncendiary");
            Assert.That(slots.TryInsert(rifle, SharedGunSystem.MagazineSlot, incendiary, null), Is.True);
            Assert.That(HandSys.TryPickup(SPlayer, rifle), Is.True);
            var gun = SEntMan.GetComponent<GunComponent>(rifle);
            var target = SEntMan.GetCoordinates(TargetCoords);
            Assert.That(guns.AttemptShoot((rifle, gun), SPlayer, target), Is.Null);
            Assert.That(slots.TryEject(rifle, SharedGunSystem.MagazineSlot, null, out _), Is.True);
            var chamber = containers.GetContainer(rifle, "rmc_gun_chamber");
            Assert.That(guns.AttemptShoot((rifle, gun), SPlayer, target), Is.Null);
            Assert.That(Id(chamber.ContainedEntities.Single()), Is.EqualTo("RMCCartridgeRifle10x24mmIncendiary"));
            SEntMan.RemoveComponent<PveHubMapComponent>(MapData.MapUid);
            var shot = guns.AttemptShoot((rifle, gun), SPlayer, target)!.Single();
            Assert.That(Id(shot), Is.EqualTo("RMCBulletRifle10x24mmIncendiary"));
            Assert.That(chamber.Count, Is.Zero);
            SEntMan.DeleteEntity(shot);
        });
    }

    [Test]
    public async Task LoadedUnderbarrelChecksTheShooter()
    {
        var guns = Server.System<SharedGunSystem>();
        var containers = Server.System<SharedContainerSystem>();
        await Server.WaitAssertion(() =>
        {
            Train(PveSpecialization.Grenadier);
            SEntMan.EnsureComponent<PveHubMapComponent>(MapData.MapUid);
            var rifle = SpawnItem("RMCWeaponRifleM54C");
            var launcher = containers.GetContainer(rifle, "rmc-aslot-underbarrel").ContainedEntities.Single();
            var feed = SEntMan.GetComponent<BallisticAmmoProviderComponent>(launcher);
            var gun = SEntMan.GetComponent<GunComponent>(launcher);
            Assert.That(guns.TryAmmoInsert(launcher, feed, SpawnItem("RMC40MMGrenadeM74AGMI"), SPlayer, rifle, 0), Is.True);
            bool Denied()
            {
                var shot = new ShotAttemptedEvent { User = SPlayer, Used = (launcher, gun) };
                SEntMan.EventBus.RaiseLocalEvent(launcher, ref shot);
                return shot.Cancelled;
            }
            Assert.That(Denied(), Is.True);
            SEntMan.RemoveComponent<PveHubMapComponent>(MapData.MapUid);
            Assert.That(Denied(), Is.False);
            Train(PveSpecialization.None);
            Assert.That(Denied(), Is.True);
            Assert.That(feed.Count, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task LockerPreservesSpecialistFeedsAndResale()
    {
        var stash = Server.System<PveStashSystem>();
        var shop = Server.System<PveRaidSystem>();
        var guns = Server.System<SharedGunSystem>();
        var slots = Server.System<ItemSlotsSystem>();
        var containers = Server.System<SharedContainerSystem>();
        var files = Server.ResolveDependency<IResourceManager>().UserData;
        var directory = new ResPath($"/pve-stash/{ServerSession.UserId.UserId:N}");
        Assert.That(files.IsDir(directory), Is.False);
        try
        {
            await Server.WaitAssertion(() =>
            {
                SEntMan.EnsureComponent<PveHubMapComponent>(MapData.MapUid);
                EntityUid Withdraw(EntityUid item)
                {
                    var id = Id(item);
                    var value = shop.ResaleValue(item);
                    Assert.That(HandSys.TryPickup(SPlayer, item), Is.True, id);
                    Assert.That(stash.Execute(SPlayer, ["put"], ServerSession, _ => { }), Is.True, id);
                    var entries = new List<Guid>();
                    Assert.That(stash.Execute(SPlayer, ["list"], ServerSession, _ => { }, (key, _, _) => entries.Add(key)), Is.True);
                    Assert.That(stash.Execute(SPlayer, ["take", entries.Single().ToString("N")], ServerSession, _ => { }), Is.True, id);
                    var loaded = HandSys.GetActiveItem(SPlayer)!.Value;
                    Assert.That(Id(loaded), Is.EqualTo(id));
                    Assert.That(shop.ResaleValue(loaded), Is.EqualTo(value), id);
                    return loaded;
                }

                foreach (var (service, _, id, price, required) in PveClassEquipment.OrdnanceStock)
                {
                    Assert.That(PveClassEquipment.RequiredTraining(id), Is.EqualTo(required), id);
                    Assert.That(PveRaidSystem.Supplies[service].Single(s => s.Id == id).Price, Is.EqualTo(price));
                    if (service != PveService.Ammo)
                        continue;
                    var spec = required?.Specialization ?? PveSpecialization.None;
                    Train(spec);
                    var ammo = SpawnItem(id);
                    Assert.That(stash.Supported(ammo), Is.True, id);
                    Assert.That(shop.ResaleValue(ammo), Is.EqualTo(price / 2), id);
                    if (SEntMan.TryGetComponent<BallisticAmmoProviderComponent>(ammo, out var feed))
                    {
                        var weapon = spec switch
                        {
                            PveSpecialization.None => "RMCMK80",
                            PveSpecialization.Scout => "WeaponRifleM4SPRCustom",
                            _ when id == "RMCMagazineSniperXM43E1AntiMateriel" => "RMCXM43E1AntiMaterielRifle",
                            _ => "CMM96SSniperRifle",
                        };
                        var gun = SpawnItem(weapon);
                        Assert.That(slots.TryEject(gun, SharedGunSystem.MagazineSlot, null, out var original), Is.True, id);
                        SEntMan.DeleteEntity(original!.Value);
                        var empty = shop.ResaleValue(gun);
                        guns.SetBallisticUnspawned((ammo, feed), 3);
                        var expected = feed.Proto!.Value.Id;
                        var cartridge = SpawnItem(expected);
                        Assert.That(stash.Supported(cartridge), Is.True, id);
                        Assert.That(guns.TryAmmoInsert(ammo, feed, cartridge, SPlayer, ammo, 0), Is.True, id);
                        Assert.That(slots.TryInsert(gun, SharedGunSystem.MagazineSlot, ammo, null), Is.True, id);
                        Assert.That(shop.ResaleValue(gun), Is.EqualTo(empty + price / 2 * 4 / feed.Capacity), id);
                        var restored = Withdraw(gun);
                        var mag = containers.GetContainer(restored, SharedGunSystem.MagazineSlot).ContainedEntities.Single();
                        Assert.That(Id(mag), Is.EqualTo(id));
                        var saved = SEntMan.GetComponent<BallisticAmmoProviderComponent>(mag);
                        Assert.That(saved.Count, Is.EqualTo(4), id);
                        Assert.That(Id(containers.GetContainer(mag, "ballistic-ammo").ContainedEntities.Single()), Is.EqualTo(expected));
                        SEntMan.DeleteEntity(restored);
                        continue;
                    }

                    var launcher = SpawnItem(spec == PveSpecialization.Grenadier ? "WeaponLauncherM83" : "RMCWeaponLauncherM5ATL");
                    var tube = SEntMan.GetComponent<BallisticAmmoProviderComponent>(launcher);
                    guns.SetBallisticUnspawned((launcher, tube), 0);
                    var before = shop.ResaleValue(launcher);
                    Assert.That(guns.TryAmmoInsert(launcher, tube, ammo, SPlayer, launcher, 0), Is.True, id);
                    Assert.That(shop.ResaleValue(launcher), Is.EqualTo(before + price / 2), id);
                    var loaded = Withdraw(launcher);
                    var take = new TakeAmmoEvent(1, [], SEntMan.GetCoordinates(PlayerCoords), null);
                    SEntMan.EventBus.RaiseLocalEvent(loaded, take);
                    var round = take.Ammo.Single().Entity!.Value;
                    Assert.That(Id(round), Is.EqualTo(id));
                    Assert.That(shop.ResaleValue(loaded), Is.EqualTo(before), id);
                    SEntMan.DeleteEntity(round);
                    SEntMan.DeleteEntity(loaded);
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
    public async Task HandGrenadesCannotBePrimedAtWaypoint()
    {
        var stash = Server.System<PveStashSystem>();
        var triggers = Server.System<TriggerSystem>();
        await Server.WaitAssertion(() =>
        {
            Train(PveSpecialization.Grenadier);
            foreach (var id in new[] { "CMGrenadeFrag", "CMGrenadeHighExplosive", "CMGrenadeSmoke", "RMCGrenadeIncendiary",
                         "RMCGrenadeWhitePhosphorus", "RMCGrenadeWhitePhosphorusCompound" })
            {
                SEntMan.EnsureComponent<PveHubMapComponent>(MapData.MapUid);
                var grenade = SpawnItem(id);
                Assert.That(HandSys.TryPickup(SPlayer, grenade), Is.True, id);
                InteractSys.UseInHandInteraction(SPlayer, grenade);
                Assert.That(SEntMan.HasComponent<ActiveTimerTriggerComponent>(grenade), Is.False, id);
                Assert.That(stash.Supported(grenade), Is.True, id);
                SEntMan.RemoveComponent<PveHubMapComponent>(MapData.MapUid);
                InteractSys.UseInHandInteraction(SPlayer, grenade);
                Assert.That(SEntMan.HasComponent<ActiveTimerTriggerComponent>(grenade), Is.True, id);
                Assert.That(stash.Supported(grenade), Is.False, id);
                SEntMan.EnsureComponent<PveHubMapComponent>(MapData.MapUid);
                Assert.That(triggers.Trigger(grenade, SPlayer), Is.False, id);
                SEntMan.DeleteEntity(grenade);
            }
        });
    }
}
