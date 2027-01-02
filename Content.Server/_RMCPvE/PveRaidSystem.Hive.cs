using System.Linq;
using System.Numerics;
using Content.Server.Interaction;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Server.NPC.Systems;
using Content.Shared._RMC14.Xenonids.Leap;
using Content.Shared._RMC14.Xenonids.Projectile.Spit.Standard;
using Content.Shared.Actions;
using Content.Shared.Movement.Components;
using Content.Shared.Physics;
using Content.Shared.Standing;
using Robust.Shared.Audio.Components;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;

namespace Content.Server._RMCPvE;

[RegisterComponent]
public sealed partial class PveHunterComponent : Component
{
    public EntityUid? Ability;
    public Vector2? Post;
    public bool Aiming;
    public TimeSpan PatrolUntil;

    public bool InTerritory(Vector2 point) => Post is not { } home || Vector2.DistanceSquared(home, point) <= 8 * 8;
    public EntityCoordinates? Ambush;
    public TimeSpan ListenUntil;
}

public sealed partial class PveFootstepSystem : EntitySystem
{
    [Dependency] private readonly PveRaidSystem _raids = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<AudioComponent, EntParentChangedMessage>(OnSound);
    }

    private void OnSound(Entity<AudioComponent> sound, ref EntParentChangedMessage args)
    {
        // PlayPredicted attaches the resolved step to the walker. Silent boots have zero range.
        var file = sound.Comp.FileName;
        if (sound.Comp.Params.MaxDistance <= 0 || !file.StartsWith("/Audio/Effects/Footsteps/", StringComparison.Ordinal))
            return;

        var marine = Transform(sound).ParentUid;
        if (!HasComp<ActorComponent>(marine) || !TryComp(marine, out InputMoverComponent? mover) || mover.WishDir == Vector2.Zero)
            return;

        _raids.HearStep(marine, mover, sound.Comp.Params.MaxDistance);
    }
}

public sealed partial class PveRaidSystem
{
    [Dependency] private readonly InteractionSystem _interaction = default!;
    [Dependency] private readonly NPCSteeringSystem _steering = default!;
    [Dependency] private readonly HTNSystem _htn = default!;
    [Dependency] private readonly SharedActionsSystem _actions = default!;
    [Dependency] private readonly StandingStateSystem _standing = default!;
    private static readonly EntProtoId LeapAction = "ActionXenoLeap";
    private static readonly EntProtoId SpitAction = "ActionXenoSpit";

    internal void HearStep(EntityUid marine, InputMoverComponent mover, float maxDistance)
    {
        var step = Transform(marine).Coordinates;
        if (!TryComp(step.EntityId, out PveRaidMapComponent? raid) || raid.Closed || raid.Patrols.Count == 0 ||
            !raid.Accounts.ContainsKey(marine) || !_mobs.IsAlive(marine))
            return;

        var ambush = step.Offset(Vector2.Normalize(mover.WishDir) * 2);
        if (!ClearTile(ambush) || !_interaction.InRangeUnobstructed(marine, ambush, 2.1f, CollisionGroup.MobMask))
            ambush = step;

        var radius = MathF.Min(maxDistance, mover.Sprinting ? 12f : 5f);
        foreach (var (mob, _, _) in raid.Patrols)
        {
            if (!TryComp(mob, out PveHunterComponent? hunter) || !_mobs.IsAlive(mob) || Transform(mob).MapUid != step.EntityId ||
                !hunter.InTerritory(ambush.Position) ||
                Vector2.DistanceSquared(_transform.GetWorldPosition(mob), step.Position) > radius * radius)
                continue;

            hunter.Ambush = ambush;
            hunter.ListenUntil = _timing.CurTime + TimeSpan.FromSeconds(3);
        }
    }

    private static IEnumerable<(string Caste, int X, int Y, int EndX, int EndY)> PatrolRoutes(PveScenario scenario, int size)
    {
        if (scenario == PveScenario.Training)
            yield break;
        var ambush = scenario == PveScenario.Ambush;
        // Lab, service road, archive, perimeter, infirmary and north road.
        (int X, int Y, int EndX, int EndY)[] routes = ambush ?
        [
            (2, 3, 13, 12), (13, 3, 2, 12), (2, 12, 13, 3), (13, 12, 2, 3),
        ] :
        [
            (22, 3, 22, -9), (22, -26, 22, -16), (45, -29, 30, -29),
            (45, -17, 45, 3), (5, -15, 5, -5), (41, 3, 25, 3),
        ];
        for (var i = 0; i < size + (ambush ? 0 : 2); i++)
        {
            var (x, y, endX, endY) = routes[i];
            yield return ("RMCPvERunner", x, y, endX, endY);
        }
        if (ambush)
            yield break;
        yield return ("RMCPvEDrone", 62, -6, 62, -3);
        yield return ("RMCPvESpitter", 66, 3, 72, 3);
        // Patrol starts for defenders are the doorways in the colony grid.
        yield return ("RMCPvEDefender", 67, 0, 67, 0);
        yield return ("RMCPvEHunter", 60, -15, 72, -15);
        if (size >= 3)
            yield return ("RMCPvEHunter", 61, -7, 61, -1);
        if (size >= 2)
            yield return ("RMCPvEDrone", 67, -15, 60, -15);
        if (size >= 3)
            yield return ("RMCPvESpitter", 71, -15, 67, -15);
        if (size >= 4)
            yield return ("RMCPvEDefender", 67, -13, 67, -13);

        // Outer routes cover the new districts even for a solo sortie.
        yield return ("RMCPvERunner", -56, 3, -23, 3);
        yield return ("RMCPvERunner", -40, 21, -40, -18);
        yield return ("RMCPvERunner", -38, -40, -12, -40);
        yield return ("RMCPvERunner", 6, -40, 32, -40);
        yield return ("RMCPvERunner", 60, -40, 85, -40);
        yield return ("RMCPvERunner", 82, -29, 82, -4);
        yield return ("RMCPvERunner", 82, 16, 82, 2);
        yield return ("RMCPvERunner", 66, 17, 28, 17);
        yield return ("RMCPvEDrone", -57, -22, -46, -22);
        yield return ("RMCPvEDefender", 96, 10, 96, 10);
        yield return ("RMCPvESpitter", 96, -33, 96, -24);
        yield return ("RMCPvEDrone", 46, -46, 46, -55);
        if (size >= 2)
        {
            yield return ("RMCPvERunner", -22, -10, -22, -35);
            yield return ("RMCPvERunner", -58, -41, -43, -41);
            yield return ("RMCPvERunner", -14, 25, -36, 25);
        }
        if (size >= 3)
        {
            yield return ("RMCPvERunner", -7, -48, -7, -58);
            yield return ("RMCPvEDrone", 96, 13, 96, 19);
            yield return ("RMCPvESpitter", -45, -48, -45, -56);
        }
        if (size >= 4)
        {
            yield return ("RMCPvEDefender", -51, 0, -51, 0);
            yield return ("RMCPvEDefender", 66, -48, 66, -48);
        }
    }

    private bool StartPatrols(EntityUid root, PveRaidMapComponent raid, long? budgetStart = null)
    {
        foreach (var (caste, x, y, endX, endY) in PatrolRoutes(raid.Quest.Scenario, raid.Accounts.Count).Skip(raid.Patrols.Count))
        {
            if (budgetStart is { } timer && !WithinBudget(timer))
                return false;
            var start = new Vector2(x + 0.5f, y + 0.5f);
            var mob = SpawnHunter(root, raid, caste, start, new Vector2(endX + 0.5f, endY + 0.5f));
            BindTarget(raid, mob, caste, PveObjectiveKind.Eliminate);
            if (BindTarget(raid, mob, caste, PveObjectiveKind.Sample))
                AddComp<PveFieldTargetComponent>(mob);
        }
        return true;
    }

    private EntityUid SpawnHunter(EntityUid root, PveRaidMapComponent raid, string caste, Vector2 start, Vector2 end)
    {
        var mob = Spawn(caste, new EntityCoordinates(root, start));
        _htn.SetHTNEnabled((mob, Comp<HTNComponent>(mob)), false);
        var hunter = AddComp<PveHunterComponent>(mob);
        if (HasComp<XenoLeapComponent>(mob))
            hunter.Ability = _actions.AddAction(mob, LeapAction);
        else if (HasComp<XenoSpitComponent>(mob))
            hunter.Ability = _actions.AddAction(mob, SpitAction);
        hunter.Caste = caste;
        if (caste is not ("RMCPvERunner" or "RMCPvEHunter"))
            hunter.Post = start;
        raid.Patrols.Add((mob, start, end));
        return mob;
    }

    private void StopHunter(EntityUid mob, PveHunterComponent hunter)
    {
        ReleaseCaptive(mob, hunter);
        ReleaseCasualty(mob, hunter);
        RemComp<NPCMeleeCombatComponent>(mob);
        RemCompDeferred<XenoLeapingComponent>(mob);
        _steering.Unregister(mob);
    }

    private void StopPatrols(PveRaidMapComponent raid)
    {
        raid.AmbushAt = null;
        raid.Contact = null;
        foreach (var (mob, _, _) in raid.Patrols)
        {
            if (Exists(mob))
            {
                StopHunter(mob, Comp<PveHunterComponent>(mob));
                Del(mob); // Includes pursuers that boarded the departing ship.
            }
        }
        raid.Patrols.Clear();
    }

    private bool NearCrew(EntityUid root, PveRaidMapComponent raid, Vector2 here)
    {
        foreach (var member in raid.Accounts.Keys)
        {
            if (TryComp(member, out TransformComponent? xf) && xf.MapUid == root && !_mobs.IsDead(member) &&
                Vector2.DistanceSquared(here, _transform.GetWorldPosition(member)) <= 24 * 24)
                return true;
        }
        return false;
    }

    private void UpdatePatrols(EntityUid root, PveRaidMapComponent raid)
    {
        var now = _timing.CurTime;
        raid.NextScan = now + TimeSpan.FromMilliseconds(400);
        if (now >= raid.ForgetAt)
            raid.Contact = null;

        AssignRescuers(root, raid, now);

        // Only the spotter may track a live target. The hive receives a fixed grid position.
        var closest = float.MaxValue;
        for (var i = raid.Patrols.Count - 1; i >= 0; i--)
        {
            var mob = raid.Patrols[i].Mob;
            if (TerminatingOrDeleted(mob) || EntityManager.IsQueuedForDeletion(mob) ||
                Transform(mob).MapUid != root || _mobs.IsDead(mob))
            {
                if (!TerminatingOrDeleted(mob))
                    StopHunter(mob, Comp<PveHunterComponent>(mob));
                raid.Patrols.RemoveAt(i);
                continue;
            }
            // Critical patrol members remain available for rescue, never for combat or patrol orders.
            if (!_mobs.IsAlive(mob))
                continue;

            // Patrol waypoints are map-local, even when a hunter boards the Alamo.
            var here = _transform.GetWorldPosition(mob);
            var hunter = Comp<PveHunterComponent>(mob);
            hunter.Aiming = false;
            hunter.Maneuvering = false;
            hunter.Screening = false;
            var target = PickPrey(root, raid, mob, hunter, here, out var distance);
            if (TryComp(mob, out NPCSteeringComponent? steering) && steering.Status == SteeringStatus.NoPath)
                _steering.Unregister(mob, steering);

            if (target is { } spotted && distance < closest)
            {
                closest = distance;
                if (raid.Contact == null)
                    Notify(raid.Homes.Keys, Loc.GetString("cmd-pveraid-hive"));
                raid.Contact = Transform(spotted).Coordinates;
                raid.ForgetAt = now + TimeSpan.FromSeconds(8);
            }
            Vector2? threat = target is { } enemy ? Transform(enemy).LocalPosition : null;
            if (hunter.Casualty == null && raid.Quest.Scenario == PveScenario.Colony &&
                TryRetreat(root, mob, hunter, here, threat, now))
            {
                ReleaseCaptive(mob, hunter);
                continue;
            }
            if (hunter.Casualty != null && CarryToSafety(root, raid, mob, hunter, here, now))
                continue;
            if (hunter.RespondTo is { } rescue)
            {
                StartRescue(mob, hunter, rescue, now);
                continue;
            }
            if (hunter.Caste == "RMCPvEHunter" && TryAbduct(root, raid, mob, hunter, here, now))
                continue;

            if (target is not { } seen)
            {
                RemComp<NPCMeleeCombatComponent>(mob);
                hunter.Detour = null;
                continue;
            }

            hunter.Ambush = null;
            var point = Transform(seen).LocalPosition;
            if (hunter.Caste == "RMCPvEDefender" &&
                (distance > 2 * 2 || Vector2.DistanceSquared(hunter.Post!.Value, point) > 2 * 2))
            {
                RemComp<NPCMeleeCombatComponent>(mob);
                TryScreen(root, raid, mob, hunter, here, point, now);
                continue;
            }
            if (hunter.Caste == "RMCPvERunner" && raid.Quest.Scenario == PveScenario.Colony &&
                TryFlank(root, raid, mob, hunter, here, seen, now))
                continue;
            if (hunter.Caste == "RMCPvEHunter")
            {
                hunter.Trail = Transform(seen).Coordinates;
                hunter.TrailUntil = now + TimeSpan.FromSeconds(5);
            }
            if (hunter.Caste == "RMCPvESpitter" && TrySkirmish(root, mob, hunter, here, seen, point, now))
                continue;

            var blocked = FireAcross(mob, here, point);
            if (!blocked && hunter.Ability is { } ability && distance >= 2.5f * 2.5f && distance <= 6 * 6 &&
                _blocker.CanMove(mob) && _interaction.InRangeUnobstructed(mob, seen, 6f, CollisionGroup.MobMask) &&
                _actions.GetAction(ability) is { } action && _actions.GetEvent(action.Owner) is XenoLeapActionEvent leap &&
                _actions.ValidAction(action) && !_standing.IsDown(seen) && !HasComp<LeapIncapacitatedComponent>(seen))
            {
                leap.Target = Transform(seen).Coordinates;
                _actions.PerformAction(mob, action, leap, predicted: false);
            }
            if (blocked)
            {
                if (_blocker.CanMove(mob) && MoveAway(root, mob, hunter, here, point) != null)
                    continue;
                RemComp<NPCMeleeCombatComponent>(mob);
                _steering.Unregister(mob);
                hunter.Maneuvering = true;
                continue;
            }
            EnsureComp<NPCMeleeCombatComponent>(mob).Target = seen;
        }

        for (var i = 0; i < raid.Patrols.Count; i++)
        {
            var (mob, start, end) = raid.Patrols[i];
            var hunter = Comp<PveHunterComponent>(mob);
            if (!_mobs.IsAlive(mob) || hunter.Aiming || hunter.Maneuvering || HasComp<NPCMeleeCombatComponent>(mob))
                continue;
            var here = _transform.GetWorldPosition(mob);
            if (hunter.Caste == "RMCPvEDefender")
            {
                var post = hunter.Post!.Value;
                if (Vector2.DistanceSquared(here, post) > 0.6f * 0.6f && !GuardDanger(mob, here, post))
                    _steering.Register(mob, new EntityCoordinates(root, post)).Range = 0.4f;
                else
                    _steering.Unregister(mob);
                continue;
            }
            if (hunter.Ambush is { } ambush && now < hunter.ListenUntil)
            {
                _steering.Register(mob, ambush).Range = 0.6f;
                continue;
            }
            hunter.Ambush = null;
            if (hunter.Trail is { } trail && now < hunter.TrailUntil && Vector2.DistanceSquared(here, trail.Position) > 1)
            {
                _steering.Register(mob, trail).Range = 0.6f;
                continue;
            }
            hunter.Trail = null;
            // Distant guards stay on their route, so drawing a patrol doesn't empty the archive.
            if (raid.Contact is { } report && hunter.InTerritory(report.Position) &&
                Vector2.DistanceSquared(here, report.Position) <= 26 * 26)
            {
                // Only responders linger after losing contact, not every patrol on the map.
                hunter.PatrolUntil = now + TimeSpan.FromSeconds(5);
                _steering.Register(mob, report).Range = 1.2f;
                continue;
            }
            if (hunter.Caste == "RMCPvEDrone" && TryRepairResin(root, raid, mob, hunter, here, now))
                continue;
            // Only idle patrol movement sleeps. Contact, sound, rescues and repairs take precedence.
            if (raid.Quest.Scenario == PveScenario.Colony && now >= hunter.PatrolUntil && !NearCrew(root, raid, here))
            {
                _steering.Unregister(mob);
                continue;
            }
            if (Vector2.DistanceSquared(here, end) < 1)
            {
                (start, end) = (end, start);
                raid.Patrols[i] = (mob, start, end);
            }
            _steering.Register(mob, new EntityCoordinates(root, end)).Range = 0.6f;
        }
    }
}
