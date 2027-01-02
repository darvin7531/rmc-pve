#nullable enable
using System.Linq;
using System.Numerics;
using Content.Server._RMC14.Atmos;
using Content.Server._RMCPvE;
using Content.Server.NPC.Components;
using Content.Server.NPC.Systems;
using Content.Shared._RMC14.OnCollide;
using Content.Shared._RMC14.Xenonids.Leap;
using Content.Shared.Damage;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Pulling.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.UnitTesting;

namespace Content.IntegrationTests._RMC14;

public sealed partial class PveStagingTest
{
    private static async Task CheckFireRescue(Pair.TestPair pair, EntityUid root, EntityUid[] team)
    {
        var server = pair.Server;
        var em = server.EntMan;
        var raid = em.GetComponent<PveRaidMapComponent>(root);
        var xf = server.System<SharedTransformSystem>();
        var steering = server.System<NPCSteeringSystem>();
        var pulls = server.System<PullingSystem>();
        var fire = server.System<RMCFlammableSystem>();
        var damage = server.System<DamageableSystem>();
        var states = server.System<MobStateSystem>();
        var patrols = raid.Patrols.ToArray();
        var runner = patrols.Last(p => em.GetComponent<PveHunterComponent>(p.Mob).Caste == "RMCPvERunner");
        var hunter = patrols.First(p => em.GetComponent<PveHunterComponent>(p.Mob).Caste == "RMCPvEHunter");
        var cover = patrols.Last(p => em.GetComponent<PveHunterComponent>(p.Mob).Caste == "RMCPvEHunter");
        var guard = patrols.Last(p => em.GetComponent<PveHunterComponent>(p.Mob).Caste == "RMCPvEDefender");
        var shield = patrols.First(p => em.GetComponent<PveHunterComponent>(p.Mob).Caste == "RMCPvEDefender");
        var shieldBrain = em.GetComponent<PveHunterComponent>(shield.Mob);
        var post = shieldBrain.Post;
        var shieldHealth = em.GetComponent<DamageableComponent>(shield.Mob);
        var shieldBefore = shieldHealth.TotalDamage;
        var patient = guard.Mob;
        var marine = team[3];
        var health = em.GetComponent<DamageableComponent>(patient);
        var original = new DamageSpecifier(health.Damage);
        var runnerHealth = em.GetComponent<DamageableComponent>(runner.Mob);
        var before = runnerHealth.TotalDamage;
        EntityCoordinates At(EntityUid id) => em.GetComponent<TransformComponent>(id).Coordinates;
        EntityCoordinates Road(int x) => new(root, x + 0.5f, -39.5f);
        float Distance() => Vector2.Distance(At(patient).Position, At(marine).Position);
        var home = new[] { runner.Mob, hunter.Mob, cover.Mob, shield.Mob, patient, marine }.ToDictionary(id => id, At);
        EntityUid napalm = default;
        await server.WaitPost(() =>
        {
            foreach (var (mob, _, _) in patrols)
            {
                em.RemoveComponent<NPCMeleeCombatComponent>(mob);
                steering.Unregister(mob);
            }
            raid.Patrols.Clear();
            // Process the farther hunter first: patrol order must not decide who helps.
            raid.Patrols.AddRange([runner, cover, hunter, guard]);
            xf.SetCoordinates(runner.Mob, Road(20));
            napalm = em.SpawnEntity("RMCTileFireNapalmBase", Road(22));
            xf.SetCoordinates(marine, Road(24));
            xf.SetCoordinates(patient, Road(26));
            xf.SetCoordinates(cover.Mob, Road(28));
            xf.SetCoordinates(hunter.Mob, Road(30));
            var critical = new DamageSpecifier(original);
            var threshold = server.System<MobThresholdSystem>().GetThresholdForState(patient, MobState.Critical);
            critical.DamageDict["Blunt"] += threshold + 1 - health.TotalDamage;
            damage.SetDamage(patient, health, critical);
            fire.Ignite(patient, 1, 20, 20);
            raid.NextScan = default;
        });
        await pair.RunTicksSync(3);
        await server.WaitAssertion(() =>
        {
            Assert.That(pulls.IsPulled(patient), Is.False);
            Assert.That(em.GetComponent<NPCSteeringComponent>(cover.Mob).Coordinates.Position.X,
                Is.InRange(27f, 28f), "The nearest hunter approaches the casualty");
            var escort = em.GetComponent<PveHunterComponent>(hunter.Mob);
            var responder = em.GetComponent<PveHunterComponent>(cover.Mob);
            Assert.That(responder.RespondTo, Is.EqualTo(patient));
            Assert.That(escort.Responding, Is.False);
            Assert.That(em.HasComponent<NPCMeleeCombatComponent>(hunter.Mob), Is.True,
                "The covering hunter must keep sight of the marine past its own pack");
            Assert.That(em.GetComponent<NPCMeleeCombatComponent>(hunter.Mob).Target, Is.EqualTo(marine));
            // Cut off the rescuer before it reaches the casualty. The covering hunter takes over.
            xf.SetCoordinates(cover.Mob, home[cover.Mob]);
            xf.SetCoordinates(hunter.Mob, Road(27));
            raid.NextScan = default;
        });
        await pair.RunTicksSync(3);
        await server.WaitAssertion(() => Assert.Multiple(() =>
        {
            Assert.That(em.HasComponent<XenoLeapingComponent>(runner.Mob), Is.False, "Do not leap through napalm");
            Assert.That(em.HasComponent<NPCMeleeCombatComponent>(runner.Mob), Is.False, "Do not charge through napalm");
            Assert.That(states.IsCritical(patient), Is.True, "Damage must put a living PvE defender into critical state");
            Assert.That(em.HasComponent<NPCMeleeCombatComponent>(patient), Is.False);
            Assert.That(em.HasComponent<NPCSteeringComponent>(patient), Is.False, "A critical guard cannot return to its post");
            Assert.That(pulls.GetPuller(patient), Is.EqualTo(hunter.Mob), "Pull the casualty before fighting the marine");
            Assert.That(Distance(), Is.LessThan(2.5f), "Grabbing must not teleport the casualty");
            Assert.That(fire.IsOnFire(patient), Is.True, "Do not extinguish beside the marine");
        }));
        for (var i = 0; i < 40 && Distance() < 3; i++)
            await pair.RunTicksSync(5);
        await server.WaitAssertion(() =>
        {
            Assert.That(Distance(), Is.InRange(3f, 4.5f), "Drag the casualty away along the road");
            Assert.That(pulls.GetPuller(patient), Is.EqualTo(hunter.Mob));
            Assert.That(fire.IsOnFire(patient), Is.True, "Stay on the move until clear of the marine");
            // Reinforce the tow from a nearby post, not by stealing the pull.
            var flank = Road(26).Offset(2 * Vector2.UnitY);
            shieldBrain.Post = flank.Position;
            xf.SetCoordinates(shield.Mob, flank);
            raid.Patrols.Add(shield);
            raid.NextScan = default;
        });
        await pair.RunTicksSync(3);
        await server.WaitAssertion(() =>
        {
            Assert.That(pulls.GetPuller(patient), Is.EqualTo(hunter.Mob));
            Assert.That(em.HasComponent<NPCSteeringComponent>(shield.Mob), Is.True, "Guard must screen the tow");
            var goal = em.GetComponent<NPCSteeringComponent>(shield.Mob).Coordinates.Position;
            Assert.That(goal.X, Is.InRange(At(marine).Position.X + 1, At(patient).Position.X - 0.5f));
            Assert.That(goal.Y, Is.EqualTo(At(marine).Position.Y).Within(0.65f));
        });
        for (var i = 0; i < 60 && fire.IsOnFire(patient); i++)
            await pair.RunTicksSync(5);
        await server.WaitAssertion(() =>
        {
            Assert.That(At(patient).EntityId, Is.EqualTo(root));
            Assert.That(Distance(), Is.GreaterThanOrEqualTo(5f));
            Assert.That(fire.IsOnFire(patient), Is.False, "Extinguish in safety");
            Assert.That(pulls.IsPulled(patient), Is.False);
            Assert.That(states.IsCritical(patient), Is.True, "Extinguishing must not heal or kill the casualty");
            Assert.That(runnerHealth.TotalDamage, Is.EqualTo(before), "The runner must avoid the burning tile");
            raid.NextScan = default;
        });
        await pair.RunTicksSync(3);
        await server.WaitAssertion(() =>
        {
            Assert.That(pulls.IsPulled(patient), Is.False, "Leave the rescued casualty in cover");
            TestContext.Out.WriteLine($"PvE rescue: single rescuer, cover and handoff, avoided napalm, towed and extinguished a critical ally {Distance():F1} tiles from the marine");
            Assert.That(shieldHealth.TotalDamage, Is.EqualTo(shieldBefore));
            Assert.That(At(shield.Mob).Position.Y, Is.LessThan(-38f), "The guard must actually move to cover the tow");
            steering.Unregister(shield.Mob);
            shieldBrain.Post = post;
            em.DeleteEntity(napalm);
            damage.SetDamage(patient, health, original);
            foreach (var (id, position) in home)
                xf.SetCoordinates(id, position);
            raid.Patrols.Clear();
            raid.Patrols.AddRange(patrols);
            raid.NextScan = default;
        });

        // A fire and its shared hit chain can outlive a destroyed target. Serialize both after deletion.
        EntityUid target = default;
        EntityUid chain = default;
        await server.WaitAssertion(() =>
        {
            var collide = server.System<SharedOnCollideSystem>();
            target = em.SpawnEntity("RMCPvEDrone", Road(19));
            server.System<Content.Server.NPC.HTN.HTNSystem>().SetHTNEnabled((target,
                em.GetComponent<Content.Server.NPC.HTN.HTNComponent>(target)), false);
            napalm = em.SpawnEntity("RMCTileFireNapalmBase", Road(19));
            chain = collide.SpawnChain().Owner;
            collide.SetChain((napalm, em.GetComponent<DamageOnCollideComponent>(napalm)), chain);
        });
        await pair.RunTicksSync(3);
        await server.WaitAssertion(() =>
        {
            Assert.That(em.GetComponent<DamageableComponent>(target).TotalDamage > 0, Is.True);
            em.DeleteEntity(target);
            foreach (var component in new IComponent[]
                     { em.GetComponent<DamageOnCollideComponent>(napalm), em.GetComponent<CollideChainComponent>(chain) })
                Assert.That(em.GetComponentState(em.EventBus, component, null, default), Is.Not.Null);
            em.DeleteEntity(napalm);
            Assert.That(em.EntityExists(chain), Is.False);
        });
    }
}
