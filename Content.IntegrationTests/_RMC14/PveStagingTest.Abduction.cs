#nullable enable
using System.Linq;
using System.Numerics;
using Content.Server._RMCPvE;
using Content.Server.NPC.Components;
using Content.Server.NPC.Systems;
using Content.Shared.Damage;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Pulling.Components;
using Content.Shared.Movement.Pulling.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.UnitTesting;

namespace Content.IntegrationTests._RMC14;

public sealed partial class PveStagingTest
{
    private static async Task CheckAbduction(Pair.TestPair pair, EntityUid root, EntityUid[] team)
    {
        var server = pair.Server;
        var em = server.EntMan;
        var raid = em.GetComponent<PveRaidMapComponent>(root);
        var xf = server.System<SharedTransformSystem>();
        var steering = server.System<NPCSteeringSystem>();
        var pulls = server.System<PullingSystem>();
        var damage = server.System<DamageableSystem>();
        var states = server.System<MobStateSystem>();
        EntityCoordinates At(EntityUid id) => em.GetComponent<TransformComponent>(id).Coordinates;
        var patrols = raid.Patrols.ToArray();
        var hunters = patrols.Where(p => em.GetComponent<MetaDataComponent>(p.Mob).EntityPrototype?.ID == "RMCPvEHunter").ToArray();
        var hunter = hunters[0].Mob;
        var patient = team[2];
        var rescuer = team[3];
        var home = new[] { hunter, hunters[1].Mob, patient, rescuer }.ToDictionary(id => id, At);
        var health = em.GetComponent<DamageableComponent>(patient);
        var original = new DamageSpecifier(health.Damage);
        var nest = new EntityCoordinates(root, 63.5f, -6.5f);
        var start = new EntityCoordinates(root, 68.5f, -6.5f);
        float Distance() => Vector2.Distance(At(patient).Position, nest.Position);

        void Stage(int index)
        {
            raid.Patrols.Clear();
            raid.Patrols.Add(hunters[index]);
            xf.SetCoordinates(hunters[index].Mob, start.Offset(-Vector2.UnitX));
            xf.SetCoordinates(patient, start);
            raid.NextScan = default;
        }

        await server.WaitPost(() =>
        {
            foreach (var (mob, _, _) in patrols)
            {
                em.RemoveComponent<NPCMeleeCombatComponent>(mob);
                steering.Unregister(mob);
            }
            Stage(0);
            // Keep the patient critical across periodic damage updates without creating bleeding wounds.
            var critical = new DamageSpecifier(original);
            var threshold = server.System<MobThresholdSystem>().GetThresholdForState(patient, MobState.Critical);
            critical.DamageDict["Blunt"] += threshold + 5 - health.TotalDamage;
            damage.SetDamage(patient, health, critical);
            xf.SetCoordinates(rescuer, start.Offset(Vector2.UnitX * 1.4f));
        });
        await server.WaitAssertion(() => Assert.That(pulls.TryStartPull(rescuer, patient), Is.True));
        await pair.RunTicksSync(3);
        await server.WaitAssertion(() =>
        {
            Assert.That(pulls.GetPuller(patient), Is.EqualTo(rescuer), "Do not steal an active rescue");
            Assert.That(pulls.TryStopPull(patient, em.GetComponent<PullableComponent>(patient), rescuer), Is.True);
            xf.SetCoordinates(rescuer, home[rescuer]);
            Stage(0);
        });
        await pair.RunTicksSync(3);
        await server.WaitAssertion(() =>
        {
            Assert.That(states.IsCritical(patient), Is.True);
            Assert.That(raid.Nests.Any(id => At(id).Equals(nest)), Is.True);
            Assert.That(pulls.GetPuller(patient), Is.EqualTo(hunter));
            Assert.That(pulls.GetPulling(hunter), Is.EqualTo(patient));
            Assert.That(em.HasComponent<NPCMeleeCombatComponent>(hunter), Is.False);
            Assert.That(Distance(), Is.GreaterThan(4.5f), "Grabbing must not teleport the patient");
        });
        for (var i = 0; i < 40 && Distance() > 4.25f; i++)
            await pair.RunTicksSync(5);
        await server.WaitAssertion(() =>
        {
            Assert.That(At(patient).EntityId, Is.EqualTo(root));
            Assert.That(Distance(), Is.InRange(1.5f, 4.25f), "The patient must travel through the corridor");
            Assert.That(pulls.GetPuller(patient), Is.EqualTo(hunter));
            xf.SetCoordinates(rescuer, At(patient).Offset(Vector2.UnitX));
            Assert.That(pulls.TryStartPull(rescuer, patient), Is.True);
            raid.NextScan = default;
        });
        await pair.RunTicksSync(3);
        await server.WaitAssertion(() =>
        {
            Assert.That(pulls.GetPulling(hunter), Is.Null);
            Assert.That(pulls.GetPuller(patient), Is.EqualTo(rescuer), "Hunter cleanup must not break the rescue pull");
            Assert.That(pulls.TryStopPull(patient, em.GetComponent<PullableComponent>(patient), rescuer), Is.True);
            xf.SetCoordinates(rescuer, home[rescuer]);
            em.RemoveComponent<NPCMeleeCombatComponent>(hunter);
            steering.Unregister(hunter);
            xf.SetCoordinates(hunter, home[hunter]);
            Stage(1);
        });
        await pair.RunTicksSync(3);
        await server.WaitAssertion(() =>
        {
            Assert.That(pulls.IsPulled(patient), Is.False, "Even the second hunter must allow time to treat the patient");
            raid.Patrols.Clear();
            steering.Unregister(hunters[1].Mob);
        });
        await pair.RunSeconds(4);
        await server.WaitPost(() => Stage(1));
        await pair.RunTicksSync(3);
        await server.WaitAssertion(() => Assert.That(pulls.GetPuller(patient), Is.EqualTo(hunters[1].Mob)));
        for (var i = 0; i < 7 && pulls.IsPulled(patient); i++)
            await pair.RunSeconds(1);
        await server.WaitAssertion(() =>
        {
            Assert.That(states.IsCritical(patient), Is.True);
            Assert.That(At(patient).EntityId, Is.EqualTo(root));
            Assert.That(Distance(), Is.LessThan(0.75f), "Deliver the patient to the real nest");
            Assert.That(pulls.IsPulled(patient), Is.False);
            Assert.That(pulls.GetPulling(hunters[1].Mob), Is.Null);
            damage.SetDamage(patient, health, original);
            Assert.That(states.IsAlive(patient), Is.True);
            steering.Unregister(hunters[1].Mob);
            foreach (var (id, position) in home)
                xf.SetCoordinates(id, position);
            raid.Patrols.Clear();
            raid.Patrols.AddRange(patrols);
            raid.NextScan = default;
        });
    }
}
