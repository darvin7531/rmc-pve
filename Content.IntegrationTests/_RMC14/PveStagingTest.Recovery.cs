#nullable enable
using System;
using System.Linq;
using System.Threading.Tasks;
using Content.Server._RMCPvE;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Inventory;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.Stacks;
using Content.Shared.Movement.Pulling.Systems;
using Robust.Shared.ContentPack;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Utility;
using Robust.UnitTesting;

namespace Content.IntegrationTests._RMC14;

public sealed partial class PveStagingTest
{
    private static EntityUid CoverGun(Pair.TestPair pair, EntityUid player)
    {
        var server = pair.Server;
        var em = server.EntMan;
        var hands = server.System<SharedHandsSystem>();
        var raids = server.System<PveRaidSystem>();
        var site = em.GetComponent<TransformComponent>(player).Coordinates;
        var gun = em.SpawnEntity("WeaponSMGM63", site);
        var money = server.System<Content.Server.Stack.StackSystem>().Spawn(1000, "Dollar", site);
        Assert.That(hands.TryPickup(player, gun), Is.True);
        Assert.That(hands.TryPickupAnyHand(player, money), Is.True);
        var token = $"{em.GetNetEntity(gun)}:35";
        Assert.That(raids.Insure(player, "stale"), Is.False);
        Assert.That(raids.Insure(player, token), Is.True);
        Assert.That(raids.Insure(player, token), Is.False);
        Assert.That(server.System<SharedStackSystem>().GetCount(money), Is.EqualTo(965));
        em.DeleteEntity(money);
        return gun;
    }

    private static async Task RecoverCrew(Pair.TestPair pair, ICommonSession rescuer, EntityUid insured,
        Func<string, EntityUid, EntityUid[]> find, Func<(EntityUid, EntityUid)[], Task> land)
    {
        var server = pair.Server;
        var em = server.EntMan;
        var raids = server.System<PveRaidSystem>();
        var files = server.ResolveDependency<IResourceManager>().UserData;
        var hands = server.System<SharedHandsSystem>();
        var xf = server.System<SharedTransformSystem>();
        var owner = pair.Player!;
        var casualty = owner.AttachedEntity!.Value;
        var pilot = rescuer.AttachedEntity!.Value;
        EntityUid map = default, second = default, tag = default, bag = default;
        TransformComponent Pos(EntityUid id) => em.GetComponent<TransformComponent>(id);
        var hub = Pos(pilot).MapUid!.Value;
        await server.WaitAssertion(() =>
        {
            Assert.That(raids.SquadOrder(casualty, ["leave"]), Is.True);
            Assert.That(raids.SquadOrder(pilot, ["leave"]), Is.True);
            foreach (var item in hands.EnumerateHeld(casualty).ToArray())
                Assert.That(hands.TryDrop(casualty, item), Is.True);
            second = CoverGun(pair, casualty);
            Assert.That(hands.TryPickupAnyHand(casualty, insured), Is.True);
            foreach (var item in hands.EnumerateHeld(pilot).ToArray())
                Assert.That(hands.TryDrop(pilot, item), Is.True);
            var deck = Pos(pilot).ParentUid;
            xf.SetCoordinates(casualty, new EntityCoordinates(deck, 24.5f, 23.5f));
            xf.SetCoordinates(pilot, new EntityCoordinates(deck, 24.5f, 24.5f));
            Assert.That(raids.SquadOrder(pilot, ["contract", "lv624"]), Is.True);
            Assert.That(raids.SquadOrder(pilot, ["invite", owner.Name]), Is.True);
            Assert.That(raids.SquadOrder(casualty, ["join", rescuer.Name]), Is.True);
            Assert.That(raids.SquadOrder(casualty, ["ready"]), Is.True);
            Assert.That(raids.SquadOrder(pilot, ["ready"]), Is.True);
            Assert.That(raids.TryDeploy(pilot, out map), Is.True);
        });
        await land([(pilot, map), (casualty, map)]);
        var raid = em.GetComponent<PveRaidMapComponent>(map);
        await server.WaitAssertion(() =>
        {
            xf.SetCoordinates(pilot, Pos(casualty).Coordinates);
            server.System<MobStateSystem>().ChangeMobState(casualty, MobState.Dead);
            var gear = server.System<InventorySystem>();
            Assert.That(gear.TryUnequip(pilot, casualty, "back", out var pack), Is.True);
            bag = pack!.Value;
            if (!hands.IsHolding(pilot, bag))
                Assert.That(hands.TryPickupAnyHand(pilot, bag), Is.True);
            tag = find("PveCasualtyTag", map).Single();
            Assert.That(em.GetComponent<MetaDataComponent>(tag).EntityName, Does.Contain(em.GetComponent<MetaDataComponent>(casualty).EntityName));
            Assert.That(hands.TryPickupAnyHand(pilot, tag), Is.True);
            xf.SetCoordinates(pilot, new EntityCoordinates(map, 8.5f, 14.5f));
            Assert.That(raids.TryCall(pilot), Is.True);
        });
        await pair.RunSeconds(3);
        await server.WaitAssertion(() =>
        {
            var ship = raid.Alamo!.Value;
            xf.SetCoordinates(pilot, new EntityCoordinates(ship, 0.5f, -2.5f));
            xf.SetCoordinates(casualty, new EntityCoordinates(ship, 0.5f, -3.5f));
            xf.SetCoordinates(second, new EntityCoordinates(ship, 1.5f, -3.5f));
            Assert.That(hands.TryDrop(pilot, bag), Is.True);
            var pulls = server.System<PullingSystem>();
            Assert.That(pulls.TryStartPull(pilot, casualty), Is.True);
            Assert.That(raids.TryReturn(pilot), Is.True);
            Assert.That(pulls.IsPulled(casualty), Is.False, "A tow cannot follow the pilot through unloading");
            Assert.That(raids.TryReturn(pilot), Is.False);
        });
        for (var i = 0; i < 20 && em.EntityExists(map); i++)
            await pair.RunSeconds(1);
        await server.WaitAssertion(() =>
        {
            Assert.That(raid.Payout, Is.Zero, "Recovering a body cannot complete a mission");
            Assert.That(em.EntityExists(map), Is.False);
            Assert.That(em.EntityExists(insured), Is.False);
            foreach (var item in new[] { second, tag, bag, casualty })
                Assert.That(Pos(item).MapUid, Is.EqualTo(hub));
            Assert.That(server.System<MobStateSystem>().IsDead(casualty), Is.True);
            Assert.That(owner.AttachedEntity, Is.Null);
            var locker = server.System<PveStashSystem>();
            var key = raid.ReserveId.ToString("N");
            foreach (var session in new[] { owner, rescuer })
            {
                var path = new ResPath($"/pve-stash/{session.UserId.UserId:N}/{key}.yml");
                Assert.That(files.Exists(path), Is.True, session.Name);
                Assert.That(locker.Completed(session.UserId.UserId, "lv624"), Is.False);
                Assert.That(files.ReadAllText(path), Does.Contain(session == owner ? "count: 175" : "count: 200"));
            }
            TestContext.Out.WriteLine("PvE recovery: recovered gear, named tag, dead passenger, compensation and one lost M63");
        });
    }
}
