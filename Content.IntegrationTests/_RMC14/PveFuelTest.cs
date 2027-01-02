using System;
using System.Linq;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server._RMCPvE;
using Content.Server.Power.Components;
using Content.Server.PowerCell;
using Content.Shared._RMC14.Attachable.Components;
using Content.Shared._RMC14.Attachable.Systems;
using Content.Shared._RMC14.Weapons.Common;
using Content.Shared._RMCPvE;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.FixedPoint;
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

public sealed class PveFuelTest : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    private EntityUid SpawnItem(string id) => SEntMan.SpawnEntity(id, SEntMan.GetCoordinates(TargetCoords));

    private int Ammo(EntityUid item)
    {
        var ammo = new GetAmmoCountEvent();
        SEntMan.EventBus.RaiseLocalEvent(item, ref ammo);
        return ammo.Count;
    }

    [Test]
    public async Task FieldSuppliesTransferOnlyWhatFits()
    {
        var shop = Server.System<PveRaidSystem>();
        var stash = Server.System<PveStashSystem>();
        var solutions = Server.System<SharedSolutionContainerSystem>();
        var cells = Server.System<PowerCellSystem>();
        await Server.WaitAssertion(() =>
        {
            var role = SEntMan.EnsureComponent<PveClassComponent>(SPlayer);
            role.Training = new(PveClass.Engineer);
            SEntMan.Dirty(SPlayer, role);
            var can = SpawnItem("PveWeldingFuel");
            var welder = SpawnItem("RMCWelderIndustrialHighCapacity");
            Assert.That(solutions.TryGetSolution(welder, "Welder", out var source, out var contents), Is.True);
            solutions.SplitSolution(source!.Value, FixedPoint2.New(30));
            Assert.That(HandSys.TryPickup(SPlayer, welder), Is.True);
            InteractSys.UserInteraction(SPlayer, SEntMan.GetCoordinates(TargetCoords), can);
            Assert.That(contents!.Volume, Is.EqualTo(FixedPoint2.New(80)));
            Assert.That(shop.ResaleValue(can), Is.EqualTo(20));
            Assert.That(stash.Supported(can), Is.True);
            Assert.That(HandSys.TryDrop(SPlayer, welder), Is.True);

            var mini = SpawnItem("RMCAttachmentMiniFlamethrower");
            Assert.That(HandSys.TryPickup(SPlayer, mini), Is.True);
            Assert.That(solutions.TryGetSolution(mini, "rmc_flamer_tank", out var fuel, out _), Is.True);
            solutions.SplitSolution(fuel!.Value, FixedPoint2.New(20));
            InteractSys.UserInteraction(SPlayer, SEntMan.GetCoordinates(TargetCoords), can);
            Assert.That(Ammo(mini), Is.EqualTo(20), "Do not mix napalm with welding fuel");
            solutions.SplitSolution(fuel!.Value, FixedPoint2.New(20));
            InteractSys.UserInteraction(SPlayer, SEntMan.GetCoordinates(TargetCoords), can);
            Assert.That(Ammo(mini), Is.EqualTo(40));
            Assert.That(shop.ResaleValue(can), Is.EqualTo(4));
            Assert.That(stash.Supported(mini), Is.True);
            Assert.That(HandSys.TryDrop(SPlayer, mini), Is.True);

            var defib = SpawnItem("CMDefibrillator");
            var pack = SpawnItem("PveDefibPack");
            Assert.That(HandSys.TryPickup(SPlayer, pack), Is.True);
            Assert.That(cells.TryUseCharge(defib, 660), Is.True);
            InteractSys.UserInteraction(SPlayer, SEntMan.GetCoordinates(TargetCoords), defib);
            Assert.That(shop.ResaleValue(pack), Is.EqualTo(50));
            role.Training = new(PveClass.Corpsman);
            SEntMan.Dirty(SPlayer, role);
            InteractSys.UserInteraction(SPlayer, SEntMan.GetCoordinates(TargetCoords), defib);
            InteractSys.UserInteraction(SPlayer, SEntMan.GetCoordinates(TargetCoords), defib);
            Assert.That(cells.TryGetBatteryFromSlot(defib, out var cell), Is.True);
            Assert.That(cell!.CurrentCharge, Is.EqualTo(1000));
            Assert.That(SEntMan.GetComponent<BatteryComponent>(pack).CurrentCharge, Is.EqualTo(340));
            Assert.That(shop.ResaleValue(pack), Is.EqualTo(17));
            Assert.That(stash.Supported(pack), Is.True);
        });
    }

    [Test]
    public async Task RiflemanBuysLoadedM34AndRefuelsMountedMiniFromItsTank()
    {
        var shop = Server.System<PveRaidSystem>();
        var stash = Server.System<PveStashSystem>();
        var slots = Server.System<ItemSlotsSystem>();
        var guns = Server.System<SharedGunSystem>();
        var wield = Server.System<SharedWieldableSystem>();
        var attachments = Server.System<AttachableHolderSystem>();
        var toggles = Server.System<AttachableToggleableSystem>();
        var containers = Server.System<SharedContainerSystem>();
        var solutions = Server.System<SharedSolutionContainerSystem>();
        var files = Server.ResolveDependency<IResourceManager>().UserData;
        var directory = new ResPath($"/pve-stash/{ServerSession.UserId.UserId:N}");
        Assert.That(files.IsDir(directory), Is.False);
        try
        {
            await Server.WaitAssertion(() =>
            {
                SEntMan.EnsureComponent<PveClassComponent>(SPlayer);
                SEntMan.EnsureComponent<PveHubMapComponent>(MapData.MapUid);
                var money = SpawnItem("RMCSpaceCash1000");
                Assert.That(HandSys.TryPickup(SPlayer, money), Is.True);
                Assert.That(shop.Buy(SPlayer, PveService.Arms, "RMCWeaponFlamerSpec"), Is.False);
                Assert.That(shop.Buy(SPlayer, PveService.Arms, "RMCWeaponFlamer"), Is.True);
                Assert.That(stash.Cash(SPlayer).Sum(c => c.Comp.Count), Is.EqualTo(400));
                var flamer = HandSys.EnumerateHeld(SPlayer).Single(item => item != money);
                Assert.That(HandSys.TryDrop(SPlayer, money), Is.True);
                Assert.That(HandSys.TryDrop(SPlayer, flamer), Is.True);
                Assert.That(HandSys.TryPickup(SPlayer, flamer), Is.True);
                Assert.That(Ammo(flamer), Is.EqualTo(100));
                Assert.That(shop.ResaleValue(flamer), Is.EqualTo(300));
                var grip = SEntMan.GetComponent<WieldableComponent>(flamer);
                Assert.That(wield.TryWield(flamer, grip, SPlayer), Is.True);
                SEntMan.EventBus.RaiseLocalEvent(flamer, new UniqueActionEvent(SPlayer));
                var gun = SEntMan.GetComponent<GunComponent>(flamer);
                guns.AttemptShoot((flamer, gun), SPlayer, SEntMan.GetCoordinates(TargetCoords));
                Assert.That(Ammo(flamer), Is.EqualTo(100));
                SEntMan.RemoveComponent<PveHubMapComponent>(MapData.MapUid);
                guns.AttemptShoot((flamer, gun), SPlayer, SEntMan.GetCoordinates(TargetCoords));
                var remaining = Ammo(flamer);
                Assert.That(remaining, Is.InRange(40, 99));
                Assert.That(wield.TryUnwield(flamer, grip, SPlayer), Is.True);
                Assert.That(slots.TryEject(flamer, "gun_magazine", null, out var ejected), Is.True);
                var tank = ejected!.Value;
                Assert.That(HandSys.TryDrop(SPlayer, flamer), Is.True);
                Assert.That(shop.ResaleValue(flamer), Is.EqualTo(260));
                Transform.SetCoordinates(tank, SEntMan.GetCoordinates(TargetCoords));

                SEntMan.EnsureComponent<PveHubMapComponent>(MapData.MapUid);
                var rifle = SpawnItem("RMCWeaponRifleM54CStripped");
                var mini = SpawnItem("RMCAttachmentMiniFlamethrower");
                Assert.That(attachments.Attach((rifle, SEntMan.GetComponent<AttachableHolderComponent>(rifle)), mini, SPlayer), Is.True);
                Assert.That(HandSys.TryPickup(SPlayer, rifle), Is.True);
                var toggle = SEntMan.GetComponent<AttachableToggleableComponent>(mini);
                toggles.Toggle((mini, toggle), SPlayer);
                Assert.That(guns.TryGetGun(SPlayer, out var selected, out var miniGun), Is.True);
                Assert.That(selected, Is.EqualTo(mini));
                var shot = new ShotAttemptedEvent { User = SPlayer, Used = (selected, miniGun!) };
                SEntMan.EventBus.RaiseLocalEvent(selected, ref shot);
                Assert.That(shot.Cancelled, Is.True);
                Assert.That(solutions.TryGetSolution(mini, "rmc_flamer_tank", out var source, out _), Is.True);
                solutions.SplitSolution(source!.Value, FixedPoint2.New(25));
                Assert.That(Ammo(mini), Is.EqualTo(15));
                var before = shop.ResaleValue(rifle) + shop.ResaleValue(tank);
                InteractSys.UserInteraction(SPlayer, SEntMan.GetCoordinates(TargetCoords), tank);
                InteractSys.UserInteraction(SPlayer, SEntMan.GetCoordinates(TargetCoords), tank);
                Assert.That(Ammo(mini), Is.EqualTo(40));
                Assert.That(shop.ResaleValue(rifle) + shop.ResaleValue(tank), Is.EqualTo(before));
                toggles.Toggle((mini, toggle), SPlayer);
                Assert.That(HandSys.TryDrop(SPlayer, rifle), Is.True);
                Assert.That(slots.TryInsert(flamer, "gun_magazine", tank, null), Is.True);
                Assert.That(Ammo(flamer), Is.EqualTo(remaining - 25));
                Assert.That(HandSys.TryPickup(SPlayer, flamer), Is.True);
                Assert.That(stash.Execute(SPlayer, ["put"], ServerSession, _ => { }), Is.True);
                Assert.That(SEntMan.EntityExists(tank), Is.False);
                var token = files.DirectoryEntries(directory).Single(f => f.EndsWith(".yml", StringComparison.Ordinal)).Split('.')[0];
                Assert.That(stash.Execute(SPlayer, ["take", token], ServerSession, _ => { }), Is.True);
                var restored = HandSys.GetActiveItem(SPlayer)!.Value;
                Assert.That(Ammo(restored), Is.EqualTo(remaining - 25));
                Assert.That(containers.GetContainer(restored, "gun_magazine").Count, Is.EqualTo(1));
                Assert.That(HandSys.TryDrop(SPlayer, restored), Is.True);
                Assert.That(stash.Execute(SPlayer, ["take", token], ServerSession, _ => { }), Is.False);
            });
        }
        finally
        {
            if (files.IsDir(directory))
                files.Delete(directory);
        }
    }
}
