#nullable enable
using System.Linq;
using Content.Server._RMCPvE;
using Content.Server.NPC.Components;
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
    private static async Task CheckTactics(Pair.TestPair pair, EntityUid root, EntityUid[] team)
    {
        var server = pair.Server;
        var em = server.EntMan;
        var raid = em.GetComponent<PveRaidMapComponent>(root);
        var xf = server.System<SharedTransformSystem>();
        var damage = server.System<DamageableSystem>();
        var pulls = server.System<PullingSystem>();
        var states = server.System<MobStateSystem>();
        EntityCoordinates At(EntityUid id) => em.GetComponent<TransformComponent>(id).Coordinates;
        void Move(EntityUid id, int x, int y) => xf.SetCoordinates(id, new EntityCoordinates(root, x + 0.5f, y + 0.5f));
        EntityCoordinates Route(EntityUid id) => em.GetComponent<NPCSteeringComponent>(id).Coordinates;
        bool Fighting(EntityUid id) => em.HasComponent<NPCMeleeCombatComponent>(id);
        var home = team.Select(At).ToArray();
        var left = raid.Patrols[0].Mob;
        var right = raid.Patrols[1].Mob;
        await server.WaitPost(() =>
        {
            Move(left, 31, -41);
            Move(right, 31, -39);
            Move(team[2], 38, -40);
            Move(team[3], 39, -40);
            raid.NextScan = default;
        });
        await pair.RunTicksSync(3);
        await server.WaitAssertion(() =>
        {
            Assert.That(Fighting(left) || Fighting(right), Is.False, "A pair must split before charging the squad");
            Assert.That(Route(left).Position.Y, Is.LessThan(-41));
            Assert.That(Route(right).Position.Y, Is.GreaterThan(-38));
        });
        await pair.RunTicksSync(10);
        await server.WaitAssertion(() =>
        {
            Assert.That(At(left).Position.Y, Is.LessThan(-40.5f));
            Assert.That(At(right).Position.Y, Is.GreaterThan(-38.5f));
            xf.SetCoordinates(team[2], home[2]);
            xf.SetCoordinates(team[3], home[3]);
        });
    }
}
