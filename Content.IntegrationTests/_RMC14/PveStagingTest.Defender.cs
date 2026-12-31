#nullable enable
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Server._RMCPvE;
using Content.Server.NPC.Components;
using Content.Server.NPC.Systems;
using Content.Shared.Actions;
using Content.Shared.Damage;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.UnitTesting;

namespace Content.IntegrationTests._RMC14;

public sealed partial class PveStagingTest
{
    private static async Task CheckDefender(Pair.TestPair pair, EntityUid root, EntityUid marine)
    {
        var server = pair.Server;
        var em = server.EntMan;
        var raid = em.GetComponent<PveRaidMapComponent>(root);
        var xf = server.System<SharedTransformSystem>();
        var steering = server.System<NPCSteeringSystem>();
        var damage = server.System<DamageableSystem>();
        var actions = server.System<SharedActionsSystem>();
        var patrols = raid.Patrols.ToArray();
        PveHunterComponent Brain(EntityUid id) => em.GetComponent<PveHunterComponent>(id);
        EntityCoordinates At(EntityUid id) => em.GetComponent<TransformComponent>(id).Coordinates;
        var defender = patrols.First(p => Brain(p.Mob).Caste == "RMCPvEDefender");
        var spitter = patrols.First(p => Brain(p.Mob).Caste == "RMCPvESpitter");
        var drone = patrols.First(p => Brain(p.Mob).Caste == "RMCPvEDrone");
        var guard = defender.Mob;
        var shooter = spitter.Mob;
        var home = new[] { guard, shooter, drone.Mob, marine }.ToDictionary(id => id, At);
        var spit = actions.GetAction(Brain(shooter).Ability)!.Value;
        var armor = em.GetComponent<DamageableComponent>(guard);
        var initial = new DamageSpecifier(armor.Damage);
        var health = em.GetComponent<DamageableComponent>(marine);
        var before = new DamageSpecifier(health.Damage);
        var lane = new EntityCoordinates(root, 64.5f, 3.5f);
        var post = Brain(guard).Post;
        await server.WaitAssertion(() =>
        {
            Assert.That(actions.ValidAction(spit), Is.True);
            foreach (var (mob, _, _) in patrols)
            {
                em.RemoveComponent<NPCMeleeCombatComponent>(mob);
                steering.Unregister(mob);
            }
            raid.Patrols.Clear();
            raid.Patrols.AddRange([spitter, defender]);
            xf.SetCoordinates(marine, lane.Offset(-3 * Vector2.UnitX));
            xf.SetCoordinates(shooter, lane.Offset(2 * Vector2.UnitX));
            xf.SetCoordinates(guard, lane);
            Brain(guard).Post = lane.Position;
            raid.NextScan = default;
        });
        await pair.RunTicksSync(3);
        await server.WaitAssertion(() => Assert.That(actions.ValidAction(spit), Is.False,
            "A screened spitter must fire without leaving cover"));
        await pair.RunSeconds(1);
        await server.WaitAssertion(() =>
        {
            var heat = health.Damage.DamageDict.GetValueOrDefault("Heat") - before.DamageDict.GetValueOrDefault("Heat");
            Assert.That(heat >= 5, Is.True, $"Spit must reach the marine behind the defender: {heat}");
            Assert.That(armor.TotalDamage, Is.EqualTo(initial.GetTotal()), "The defender must not take friendly fire");
            Assert.That(Vector2.Distance(At(guard).Position, lane.Position), Is.LessThan(0.65f), "Hold the firing screen");
            Assert.That(At(shooter).Position.Y, Is.EqualTo(lane.Position.Y).Within(0.5f), "Do not strafe out of cover");
            TestContext.Out.WriteLine($"PvE screen: native spit through defender, {heat} heat on M3, no friendly damage");
            steering.Unregister(shooter);
            steering.Unregister(guard);
            damage.SetDamage(marine, health, before);
            xf.SetCoordinates(shooter, home[shooter]);
            raid.Patrols.Clear();
            raid.Patrols.AddRange([drone, defender]);
        });

        // The same exposed worker should draw a guard only while the crossing is safe.
        var road = new EntityCoordinates(root, 26.5f, -39.5f);
        var flank = road.Offset(3 * Vector2.UnitY);
        var dronePost = Brain(drone.Mob).Post;
        void Stage()
        {
            steering.Unregister(guard);
            xf.SetCoordinates(guard, flank);
            xf.SetCoordinates(marine, road.Offset(-3 * Vector2.UnitX));
            xf.SetCoordinates(drone.Mob, road.Offset(2 * Vector2.UnitX));
            Brain(guard).Post = flank.Position;
            Brain(drone.Mob).Post = At(drone.Mob).Position;
            raid.NextScan = default;
        }
        await server.WaitPost(Stage);
        await pair.RunTicksSync(3);
        EntityUid napalm = default;
        await server.WaitAssertion(() =>
        {
            Assert.That(em.HasComponent<NPCSteeringComponent>(guard), Is.True, "Move to cover the exposed drone");
            var destination = em.GetComponent<NPCSteeringComponent>(guard).Coordinates.Position;
            Assert.That(destination.Y, Is.EqualTo(road.Position.Y).Within(0.5f));
            Assert.That(destination.X, Is.InRange(road.Position.X - 1, road.Position.X + 1));
            napalm = em.SpawnEntity("RMCTileFireNapalmBase", road.Offset(Vector2.UnitY));
            raid.NextScan = default;
        });
        await pair.RunTicksSync(3);
        await server.WaitAssertion(() =>
        {
            Assert.That(em.HasComponent<NPCSteeringComponent>(guard), Is.False, "Drop a cover route cut by napalm");
            Assert.That(armor.TotalDamage, Is.EqualTo(initial.GetTotal()));
            em.DeleteEntity(napalm);
            Stage();
        });
        await pair.RunTicksSync(3);
        await server.WaitAssertion(() =>
        {
            Assert.That(em.HasComponent<NPCSteeringComponent>(guard), Is.True, "Resume once the route clears");
            damage.TryChangeDamage(guard, new DamageSpecifier { DamageDict = { ["Blunt"] = 5 } }, ignoreResistances: true, origin: marine);
            raid.NextScan = default;
        });
        await pair.RunTicksSync(3);
        await server.WaitAssertion(() =>
        {
            Assert.That(armor.TotalDamage, Is.GreaterThan(initial.GetTotal()), "Cover must not grant immunity");
            Assert.That(em.HasComponent<NPCSteeringComponent>(guard), Is.False, "Break off after taking damage");
            TestContext.Out.WriteLine("PvE screen: exposed worker, napalm cutoff, safe resumption and withdrawal on damage");
            damage.SetDamage(guard, armor, initial);
            em.RemoveComponent<NPCMeleeCombatComponent>(drone.Mob);
            steering.Unregister(drone.Mob);
            Brain(drone.Mob).Post = dronePost;
            Brain(guard).Post = post;
            foreach (var (id, position) in home)
                xf.SetCoordinates(id, position);
            raid.Patrols.Clear();
            raid.Patrols.AddRange(patrols);
            raid.Contact = null;
            raid.NextScan = default;
        });
    }
}
