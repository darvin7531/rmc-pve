#nullable enable
using System;
using System.Linq;
using Content.Server._RMCPvE;
using Content.Server.NPC.Components;
using Content.Shared.Damage;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.UnitTesting;

namespace Content.IntegrationTests._RMC14;

public sealed partial class PveStagingTest
{
    private static async Task CheckTactics(Pair.TestPair pair, EntityUid root, EntityUid[] team)
    {
        var server = pair.Server;
        var em = server.EntMan;
        var raid = em.GetComponent<PveRaidMapComponent>(root);
        var xf = server.System<SharedTransformSystem>();
        var damage = server.System<DamageableSystem>();
        EntityCoordinates At(EntityUid id) => em.GetComponent<TransformComponent>(id).Coordinates;
        void Move(EntityUid id, int x, int y) => xf.SetCoordinates(id, new EntityCoordinates(root, x + 0.5f, y + 0.5f));
        EntityCoordinates Route(EntityUid id) => em.GetComponent<NPCSteeringComponent>(id).Coordinates;
        bool Fighting(EntityUid id) => em.HasComponent<NPCMeleeCombatComponent>(id);
        EntityUid Caste(string name) => raid.Patrols.First(p => em.GetComponent<MetaDataComponent>(p.Mob).EntityPrototype!.ID == name).Mob;
        var home = team.Select(At).ToArray();
        var left = raid.Patrols[0].Mob;
        var right = raid.Patrols[1].Mob;
        await server.WaitPost(() =>
        {
            // The southern road also has its own roaming pack. Keep this encounter to two runners.
            foreach (var (mob, _, _) in raid.Patrols.Skip(2))
            {
                if (em.GetComponent<MetaDataComponent>(mob).EntityPrototype!.ID == "RMCPvERunner" &&
                    (At(mob).Position - new System.Numerics.Vector2(22, -40)).LengthSquared() < 15 * 15)
                    Move(mob, 6, -40);
            }
            server.System<Content.Server.NPC.Systems.NPCSteeringSystem>().Unregister(left);
            server.System<Content.Server.NPC.Systems.NPCSteeringSystem>().Unregister(right);
            Move(left, 17, -41);
            Move(right, 17, -39);
            Move(team[2], 24, -40);
            Move(team[3], 25, -40); // just outside both runners' eight-tile sight radius
            raid.NextScan = server.Timing.CurTime + TimeSpan.FromSeconds(1);
        });
        await pair.RunTicksSync(2);
        await server.WaitPost(() =>
        {
            Move(left, 17, -41);
            Move(right, 17, -39);
            raid.NextScan = default;
        });
        await pair.RunTicksSync(3);
        await server.WaitAssertion(() =>
        {
            foreach (var id in new[] { left, right })
            {
                var brain = em.GetComponent<PveHunterComponent>(id);
                TestContext.Out.WriteLine($"PvE tactics: {id} at {At(id)}, target {At(team[2])}, report {raid.Contact}, detour {brain.Detour}, steering {Route(id)}");
            }
            Assert.That(Fighting(left) || Fighting(right), Is.False, "A pair must split before charging the squad");
            Assert.That(Route(left).Position.Y, Is.LessThan(-41));
            Assert.That(Route(right).Position.Y, Is.GreaterThan(-38));
        });
        // Steering first cancels the patrol velocity, then accelerates down each lane.
        for (var i = 0; i < 10 && (At(left).Position.Y >= -40.8f || At(right).Position.Y <= -38.2f); i++)
            await pair.RunTicksSync(4);
        await server.WaitAssertion(() =>
        {
            Assert.That(At(left).Position.Y, Is.LessThan(-40.5f));
            Assert.That(At(right).Position.Y, Is.GreaterThan(-38.5f));
            xf.SetCoordinates(team[2], home[2]);
            xf.SetCoordinates(team[3], home[3]);
        });
        var stalker = Caste("RMCPvEHunter");
        var guard = Caste("RMCPvEDefender");
        var stalkerHome = At(stalker);
        await server.WaitPost(() =>
        {
            Move(stalker, 36, -40);
            Move(team[1], 33, -40);
            Move(team[2], 33, -41);
            Move(team[3], 42, -40);
            Move(guard, 67, 0);
            Move(team[0], 67, -3);
            Move(left, 29, -41);
            Move(right, 17, -39);
            damage.TryChangeDamage(left, new DamageSpecifier { DamageDict = { ["Blunt"] = 35 } }, ignoreResistances: true);
            raid.NextScan = default;
        });
        await pair.RunTicksSync(3);
        await server.WaitAssertion(() =>
        {
            Assert.That(em.GetComponent<NPCMeleeCombatComponent>(stalker).Target, Is.EqualTo(team[3]), "Prefer the isolated marine");
            Assert.That(Fighting(guard), Is.False, "A guard cannot be baited out of its choke");
            Assert.That(At(guard).Position.Y, Is.EqualTo(0.5f).Within(0.5f));
            Assert.That(Fighting(left), Is.False, "A wounded runner should break contact");
            Assert.That(Route(left).EntityId, Is.EqualTo(root));
            Assert.That(Route(left).Position.X, Is.LessThan(29.5f));
            Move(team[3], 36, -33); // behind the jungle wall
            Move(team[0], 67, -1);
            raid.NextScan = default;
        });
        await pair.RunTicksSync(3);
        await server.WaitAssertion(() =>
        {
            Assert.That(em.GetComponent<NPCMeleeCombatComponent>(stalker).Target, Is.Not.EqualTo(team[3]));
            Assert.That(em.GetComponent<NPCMeleeCombatComponent>(guard).Target, Is.EqualTo(team[0]));
            xf.SetCoordinates(stalker, stalkerHome);
            for (var i = 0; i < team.Length; i++)
                xf.SetCoordinates(team[i], home[i]);
        });
        TestContext.Out.WriteLine("PvE tactics: split flank, guard post, isolated target, lost sight and retreat");
    }
}
