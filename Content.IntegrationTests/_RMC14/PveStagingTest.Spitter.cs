#nullable enable
using System;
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
    private static async Task CheckSpitter(Pair.TestPair pair, EntityUid root, EntityUid[] team)
    {
        var server = pair.Server;
        var em = server.EntMan;
        var raid = em.GetComponent<PveRaidMapComponent>(root);
        var xf = server.System<SharedTransformSystem>();
        var steering = server.System<NPCSteeringSystem>();
        var actions = server.System<SharedActionsSystem>();
        var patrols = raid.Patrols.ToArray();
        var spitter = patrols.First(p => em.GetComponent<PveHunterComponent>(p.Mob).Caste == "RMCPvESpitter");
        var drone = patrols.First(p => em.GetComponent<PveHunterComponent>(p.Mob).Caste == "RMCPvEDrone");
        var droneHealth = em.GetComponent<DamageableComponent>(drone.Mob);
        var droneBefore = droneHealth.TotalDamage;
        var mob = spitter.Mob;
        var hunter = em.GetComponent<PveHunterComponent>(mob);
        var spit = actions.GetAction(hunter.Ability)!.Value;
        var marine = team[1];
        var health = em.GetComponent<DamageableComponent>(marine);
        var before = new DamageSpecifier(health.Damage);
        EntityCoordinates At(EntityUid id) => em.GetComponent<TransformComponent>(id).Coordinates;
        var home = new[] { mob, drone.Mob, marine }.ToDictionary(id => id, At);
        var start = new EntityCoordinates(root, 66.5f, 3.5f);
        EntityUid napalm = default;
        await server.WaitAssertion(() => Assert.That(actions.ValidAction(spit), Is.True, "Spit must be ready before contact"));
        await server.WaitPost(() =>
        {
            raid.Patrols.Clear();
            raid.Patrols.AddRange([spitter, drone]);
            steering.Unregister(mob);
            steering.Unregister(drone.Mob);
            xf.SetCoordinates(mob, start);
            xf.SetCoordinates(drone.Mob, start.Offset(-2 * Vector2.UnitX));
            xf.SetCoordinates(marine, start.Offset(-4 * Vector2.UnitX));
            napalm = em.SpawnEntity("RMCTileFireNapalmBase", start.Offset(2 * Vector2.UnitY));
            raid.NextScan = default;
        });
        await pair.RunTicksSync(3);
        await server.WaitAssertion(() =>
        {
            Assert.That(actions.ValidAction(spit), Is.False, "Fire past the friendly drone");
            var lane = em.GetComponent<NPCSteeringComponent>(mob).Coordinates;
            Assert.That(lane.EntityId, Is.EqualTo(root));
            Assert.That(lane.Position.Y, Is.LessThan(start.Position.Y - 0.5f), "Find a firing lane away from napalm");
            Assert.That(hunter.InTerritory(lane.Position), Is.True);
            em.DeleteEntity(napalm);
            raid.Patrols.Remove(drone);
            em.RemoveComponent<NPCMeleeCombatComponent>(drone.Mob);
            steering.Unregister(drone.Mob);
        });
        await pair.RunSeconds(1);
        await server.WaitAssertion(() =>
        {
            Assert.That(actions.ValidAction(spit), Is.False);
            var burn = health.Damage.DamageDict.GetValueOrDefault("Heat") - before.DamageDict.GetValueOrDefault("Heat");
            Assert.That(burn >= 5, Is.True, $"Spit through drone vs heavy M3: {burn} heat");
            Assert.That(droneHealth.TotalDamage, Is.EqualTo(droneBefore));
            xf.SetCoordinates(drone.Mob, home[drone.Mob]);
            Assert.That(hunter.Aiming, Is.True);
            Assert.That(MathF.Abs(At(mob).Position.Y - start.Position.Y), Is.GreaterThan(0.5f), "Strafe during the native cooldown");
            xf.SetCoordinates(marine, At(mob).Offset(-1.5f * Vector2.UnitX));
            raid.NextScan = default;
        });
        await pair.RunTicksSync(3);
        await server.WaitAssertion(() => Assert.That(em.HasComponent<NPCMeleeCombatComponent>(mob), Is.False,
            "Break contact instead of clawing the approaching marine"));
        await pair.RunSeconds(1);
        await server.WaitAssertion(() =>
        {
            var distance = Vector2.Distance(At(mob).Position, At(marine).Position);
            Assert.That(distance, Is.GreaterThan(2.5f));
            Assert.That(hunter.InTerritory(At(mob).Position), Is.True);
            TestContext.Out.WriteLine($"PvE tactics: spitter avoided napalm, fired, strafed and reopened a {distance:F1}-tile gap");
            steering.Unregister(mob);
            server.System<DamageableSystem>().SetDamage(marine, health, before);
            foreach (var (id, position) in home)
                xf.SetCoordinates(id, position);
            raid.Patrols.Clear();
            raid.Patrols.AddRange(patrols);
            raid.Contact = null;
            raid.NextScan = default;
        });
    }
}
