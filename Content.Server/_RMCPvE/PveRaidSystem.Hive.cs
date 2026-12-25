using System.Numerics;
using Content.Server.Interaction;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Server.NPC.Systems;
using Content.Shared.Physics;
using Robust.Shared.Map;

namespace Content.Server._RMCPvE;

public sealed partial class PveRaidSystem
{
    [Dependency] private readonly InteractionSystem _interaction = default!;
    [Dependency] private readonly NPCSteeringSystem _steering = default!;
    [Dependency] private readonly HTNSystem _htn = default!;

    private void StartPatrols(EntityUid root, PveRaidMapComponent raid, bool ambush = false)
    {
        // Lab, service road, archive, perimeter, infirmary and north road.
        (int X, int Y, int EndX, int EndY)[] routes = ambush ?
        [
            (2, 3, 13, 12), (13, 3, 2, 12), (2, 12, 13, 3), (13, 12, 2, 3),
        ] :
        [
            (22, 3, 22, -9), (22, -26, 22, -16), (45, -29, 30, -29),
            (45, -17, 45, 3), (5, -15, 5, -5), (41, 3, 25, 3),
        ];
        foreach (var (x, y, endX, endY) in routes.AsSpan(0, raid.Accounts.Count + (ambush ? 0 : 2)))
        {
            var start = new Vector2(x + 0.5f, y + 0.5f);
            var runner = Spawn("RMCPvERunner", new EntityCoordinates(root, start));
            // Only these runners take orders from the hive instead of the generic idle planner.
            _htn.SetHTNEnabled((runner, Comp<HTNComponent>(runner)), false);
            raid.Patrols.Add((runner, start, new Vector2(endX + 0.5f, endY + 0.5f)));
        }
    }

    private void StopPatrols(PveRaidMapComponent raid)
    {
        raid.AmbushAt = null;
        raid.Contact = null;
        foreach (var (runner, _, _) in raid.Patrols)
        {
            if (Exists(runner))
                Del(runner); // Includes pursuers that boarded the departing ship.
        }
        raid.Patrols.Clear();
    }

    private void UpdatePatrols(EntityUid root, PveRaidMapComponent raid)
    {
        var now = _timing.CurTime;
        raid.NextScan = now + TimeSpan.FromMilliseconds(400);
        if (now >= raid.ForgetAt)
            raid.Contact = null;

        // Only the spotter may track a live target. The hive receives a fixed grid position.
        var closest = float.MaxValue;
        for (var i = raid.Patrols.Count - 1; i >= 0; i--)
        {
            var runner = raid.Patrols[i].Runner;
            if (!Exists(runner) || Transform(runner).MapUid != root || !_mobs.IsAlive(runner))
            {
                if (Exists(runner))
                {
                    RemComp<NPCMeleeCombatComponent>(runner);
                    _steering.Unregister(runner);
                }
                raid.Patrols.RemoveAt(i);
                continue;
            }

            // Patrol waypoints are map-local, even when a runner boards the Alamo.
            var here = _transform.GetWorldPosition(runner);
            EntityUid? target = null;
            var distance = 8f * 8f;
            foreach (var marine in raid.Accounts.Keys)
            {
                if (!Exists(marine) || !_mobs.IsAlive(marine) || Transform(marine).ParentUid != root)
                    continue;
                var d = Vector2.DistanceSquared(here, Transform(marine).LocalPosition);
                if (d >= distance || !_interaction.InRangeUnobstructed(runner, marine, 8f, CollisionGroup.Opaque))
                    continue;
                distance = d;
                target = marine;
            }

            if (TryComp(runner, out NPCSteeringComponent? steering) && steering.Status == SteeringStatus.NoPath)
                _steering.Unregister(runner, steering);
            if (target is not { } seen)
            {
                RemComp<NPCMeleeCombatComponent>(runner);
                continue;
            }

            EnsureComp<NPCMeleeCombatComponent>(runner).Target = seen;
            if (distance >= closest)
                continue;
            closest = distance;
            if (raid.Contact == null)
                Notify(raid.Homes.Keys, Loc.GetString("cmd-pveraid-hive"));
            raid.Contact = Transform(seen).Coordinates;
            raid.ForgetAt = now + TimeSpan.FromSeconds(8);
        }

        for (var i = 0; i < raid.Patrols.Count; i++)
        {
            var (runner, start, end) = raid.Patrols[i];
            if (HasComp<NPCMeleeCombatComponent>(runner))
                continue;
            var here = _transform.GetWorldPosition(runner);
            // Distant guards stay on their route, so drawing a patrol doesn't empty the archive.
            if (raid.Contact is { } report && Vector2.DistanceSquared(here, report.Position) <= 26 * 26)
            {
                _steering.Register(runner, report).Range = 1.2f;
                continue;
            }
            if (Vector2.DistanceSquared(here, end) < 1)
            {
                (start, end) = (end, start);
                raid.Patrols[i] = (runner, start, end);
            }
            _steering.Register(runner, new EntityCoordinates(root, end)).Range = 0.6f;
        }
    }
}
