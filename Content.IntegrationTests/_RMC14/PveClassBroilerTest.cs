using System;
using System.Collections.Generic;
using System.Linq;
using Content.Client._RMCPvE;
using Content.Client.Actions;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server._RMCPvE;
using Content.Shared._RMC14.Weapons.Ranged.Flamer;
using Content.Shared._RMC14.Weapons.Ranged.Whitelist;
using Content.Shared._RMCPvE;
using Content.Shared.Actions;
using Content.Shared.Actions.Components;
using Content.Shared.Actions.Events;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.FixedPoint;
using Content.Shared.Inventory;
using Content.Shared.UserInterface;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.Containers;
using Robust.Shared.ContentPack;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Utility;
using Robust.UnitTesting;

namespace Content.IntegrationTests._RMC14;

public sealed class PveClassBroilerTest : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    public async Task LockerReturnsWornBroilerWithUsableSlots(int holsters)
    {
        var stash = Server.System<PveStashSystem>();
        var shop = Server.System<PveRaidSystem>();
        var inventory = Server.System<InventorySystem>();
        var slots = Server.System<ItemSlotsSystem>();
        var containers = Server.System<SharedContainerSystem>();
        var solutions = Server.System<SharedSolutionContainerSystem>();
        var files = Server.ResolveDependency<IResourceManager>().UserData;
        var directory = new ResPath($"/pve-stash/{ServerSession.UserId.UserId:N}");
        Assert.That(files.IsDir(directory), Is.False);
        EntityUid Child(EntityUid holder, string slot) => containers.GetContainer(holder, slot).ContainedEntities.Single();
        string Id(EntityUid uid) => SEntMan.GetComponent<MetaDataComponent>(uid).EntityPrototype!.ID;
        var tanks = new Dictionary<string, EntityUid>();
        EntityUid pack = default, gun = default;
        var tankCount = 0;
        var value = 0;
        try
        {
            await AddAtmosphere();
            await SpawnTarget("PveLocker");
            await Server.WaitAssertion(() =>
            {
                SEntMan.EnsureComponent<PveHubMapComponent>(MapData.MapUid);
                var role = SEntMan.EnsureComponent<PveClassComponent>(SPlayer);
                role.Training = new(PveClass.Specialist, PveSpecialization.Pyro);
                SEntMan.EnsureComponent<PyroWhitelistComponent>(SPlayer);
                SEntMan.Dirty(SPlayer, role);
                Assert.That(Server.System<ActivatableUISystem>().InteractUI(SPlayer, STarget!.Value), Is.True);
            });
            await RunTicks(15);
            await Client.WaitAssertion(() => Assert.That(GetWindow<PveTerminalWindow>().Loaded, Is.True));
            await Server.WaitAssertion(() =>
            {
                var coords = SEntMan.GetCoordinates(PlayerCoords);
                pack = SEntMan.SpawnEntity("RMCBackpackBroiler", coords);
                Assert.That(inventory.TryEquip(SPlayer, pack, "back"), Is.True);
                SEntMan.EventBus.RaiseLocalEvent(pack, new RMCBroilerActionEvent { Performer = SPlayer });
                foreach (var slot in new[] { "Tank1", "Tank2", "Tank3" })
                {
                    tanks.Add(slot, Child(pack, slot));
                    Assert.That(slots.TryEject(pack, slot, SPlayer, out var tank), Is.True, slot);
                    Assert.That(tank, Is.EqualTo(tanks[slot]));
                }
                Assert.That(solutions.TryGetSolution(tanks["Tank2"], "rmc_flamer_tank", out var blue, out _), Is.True);
                solutions.SplitSolution(blue!.Value, FixedPoint2.New(125));
                if (holsters > 0)
                {
                    gun = SEntMan.SpawnEntity("RMCWeaponFlamerSpec", coords);
                    Assert.That(slots.TryInsert(gun, "gun_magazine", tanks["Tank2"], SPlayer), Is.True);
                    Assert.That(slots.TryGetSlot(pack, "item", out var holster), Is.True);
                    var module = Child(gun, "rmc-aslot-underbarrel");
                    // Legacy holstered weapons kept the action but lost the module's reference to it.
                    if (holsters == 1)
                        Assert.That(Server.System<ActionContainerSystem>().AddAction(module, "CMActionToggleAttachable"), Is.Not.Null);
                    Assert.That(HandSys.TryPickup(SPlayer, gun), Is.True);
                    var toggle = Child(module, ActionsContainerComponent.ContainerId);
                    var action = SEntMan.GetComponent<ActionComponent>(toggle);
                    for (var i = 0; i < holsters; i++)
                    {
                        if (i > 0)
                            Assert.That(slots.TryEjectToHands(pack, holster!, SPlayer), Is.True);
                        Assert.That(HandSys.GetActiveItem(SPlayer), Is.EqualTo(gun));
                        Assert.That(Child(module, ActionsContainerComponent.ContainerId), Is.EqualTo(toggle));
                        Assert.That(action.AttachedEntity, Is.EqualTo(SPlayer));
                        Assert.That(slots.TryInsertFromHand(pack, holster!, SPlayer), Is.True);
                        Assert.That(Child(pack, "item"), Is.EqualTo(gun));
                        Assert.That(action.AttachedEntity, Is.Null);
                    }
                    Assert.That(solutions.TryAddReagent(blue.Value, "Water", FixedPoint2.New(1)), Is.True);
                    Assert.That(stash.Supported(pack), Is.False, "Reject foreign reagent inside the holstered M34-T");
                    Assert.That(solutions.RemoveReagent(blue.Value, "Water", FixedPoint2.New(1)), Is.True);
                }
                Assert.That(inventory.TryUnequip(SPlayer, "back"), Is.True);
                Assert.That(HandSys.TryPickup(SPlayer, pack), Is.True);
                tankCount = SEntMan.Count<RMCFlamerTankComponent>();
                value = shop.ResaleValue(pack);
            });
            await SendBui(PveTerminalKey.Main, new PveSelect("put"));
            var entries = new List<Guid>();
            await Server.WaitAssertion(() =>
            {
                Assert.That(SEntMan.EntityExists(pack), Is.False, "Locker put must consume the held Broiler-T");
                Assert.That(stash.Execute(SPlayer, ["list"], ServerSession, _ => { },
                    (key, _, _) => entries.Add(key)), Is.True);
                Assert.That(entries, Has.Count.EqualTo(1));
                if (holsters > 0)
                {
                    Assert.That(SEntMan.EntityExists(gun), Is.False);
                    Assert.That(SEntMan.EntityExists(tanks["Tank2"]), Is.False);
                }
                Assert.That(HandSys.TryPickup(SPlayer, tanks["Tank1"]), Is.True);
            });
            var token = entries.Single().ToString("N");
            await SendBui(PveTerminalKey.Main, new PveSelect("take", token));
            await Server.WaitAssertion(() =>
            {
                Assert.That(HandSys.EnumerateHeld(SPlayer), Is.EquivalentTo(new[] { tanks["Tank1"] }));
                Assert.That(HandSys.TrySetActiveHand(SPlayer, HandSys.EnumerateHands(SPlayer).Last()), Is.True);
            });
            await SendBui(PveTerminalKey.Main, new PveSelect("take", token));
            await Server.WaitAssertion(() =>
            {
                Assert.That(HandSys.GetActiveItem(SPlayer), Is.Not.Null, "Retry with a free active hand");
                var restored = HandSys.GetActiveItem(SPlayer)!.Value;
                Assert.That(Id(restored), Is.EqualTo("RMCBackpackBroiler"));
                Assert.That(SEntMan.Count<RMCFlamerTankComponent>(), Is.EqualTo(tankCount));
                Assert.That(shop.ResaleValue(restored), Is.EqualTo(value));
                Assert.That(SEntMan.GetComponent<RMCBroilerComponent>(restored).ActiveTank, Is.EqualTo(1));
                Assert.That(HandSys.TryDrop(SPlayer, restored), Is.True);
                Assert.That(stash.Execute(SPlayer, ["take", token], ServerSession, _ => { }), Is.False);
                Assert.That(HandSys.TryDrop(SPlayer, tanks["Tank1"]), Is.True);
                if (holsters > 0)
                {
                    gun = Child(restored, "item");
                    Assert.That(Id(gun), Is.EqualTo("RMCWeaponFlamerSpec"));
                    Assert.That(slots.TryEject(gun, "gun_magazine", SPlayer, out var tank), Is.True);
                    tanks["Tank2"] = tank!.Value;
                }
                Assert.That(Id(tanks["Tank2"]), Is.EqualTo("RMCTankFlamerLargeB"));
                Assert.That(solutions.TryGetSolution(tanks["Tank2"], "rmc_flamer_tank", out _, out var fuel), Is.True);
                Assert.That(fuel!.Volume, Is.EqualTo(FixedPoint2.New(125)));
                foreach (var (slot, tank) in tanks)
                {
                    Assert.That(slots.TryGetSlot(restored, slot, out var target), Is.True, $"Missing {slot} after withdrawal");
                    Assert.That(target!.Item, Is.Null, slot);
                    Assert.That(HandSys.TryPickup(SPlayer, tank), Is.True);
                    Assert.That(slots.TryInsertFromHand(restored, target, SPlayer), Is.True, slot);
                    Assert.That(Child(restored, slot), Is.EqualTo(tank), slot);
                }
                var role = SEntMan.GetComponent<PveClassComponent>(SPlayer);
                role.Training = new(PveClass.Specialist, PveSpecialization.Grenadier);
                SEntMan.Dirty(SPlayer, role);
                Assert.That(inventory.TryEquip(SPlayer, restored, "back"), Is.False);
                role.Training = new(PveClass.Specialist, PveSpecialization.Pyro);
                SEntMan.Dirty(SPlayer, role);
                Assert.That(inventory.TryEquip(SPlayer, restored, "back"), Is.True);
                if (holsters > 0)
                {
                    Assert.That(slots.TryGetSlot(restored, "item", out var holster), Is.True);
                    Assert.That(slots.TryEjectToHands(restored, holster!, SPlayer), Is.True);
                    Assert.That(HandSys.GetActiveItem(SPlayer), Is.EqualTo(gun));
                    Assert.That(stash.Supported(gun), Is.True);
                }
            });
            await CloseBui(PveTerminalKey.Main);
            if (holsters == 0)
                return;

            await Client.WaitAssertion(() =>
            {
                var clientActions = Client.System<ActionsSystem>();
                var toggle = clientActions.GetActions(CPlayer).Single(a => clientActions.GetEvent(a.Owner) is AttachableToggleActionEvent);
                clientActions.TriggerAction(toggle);
            });
            await RunTicks(6);
            await Server.WaitAssertion(() =>
            {
                Assert.That(Server.System<SharedGunSystem>().TryGetGun(SPlayer, out var selected, out _), Is.True);
                Assert.That(selected, Is.EqualTo(Child(gun, "rmc-aslot-underbarrel")));
            });
        }
        finally
        {
            if (files.IsDir(directory))
                files.Delete(directory);
        }
    }
}
