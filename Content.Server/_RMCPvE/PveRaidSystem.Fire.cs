using System.Numerics;
using Content.Server._RMC14.Atmos;
using Content.Server.NPC.Components;
using Content.Server.NPC.Events;
using Content.Server.NPC.Systems;
using Content.Shared._RMC14.Atmos;
using Content.Shared._RMC14.Xenonids.Leap;
using Content.Shared.Damage;
using Content.Shared.Movement.Pulling.Components;
using Robust.Shared.Map;

namespace Content.Server._RMCPvE;

public sealed partial class PveHunterComponent
{
    public EntityUid? Casualty;
    public EntityUid? RespondTo;
    public EntityCoordinates? Approach;
    public bool Responding => RespondTo != null || Casualty != null;
    public Vector2 GrabPosition;
    public TimeSpan RescueDeadline;
    public bool Rescued;
}

public sealed partial class PveRaidSystem
{
    [Dependency] private readonly RMCFlammableSystem _fire = default!;
    [Dependency] private readonly EntityLookupSystem _lookup = default!;
    private readonly HashSet<Entity<TileFireComponent>> _fires = new();
    private const float SafeDistance = 5f;
    private const float GrabReach = 1.4f;

    private void NearbyFires(EntityUid mob, float range)
    {
        _fires.Clear();
        if (Count<TileFireComponent>() != 0)
            _lookup.GetEntitiesInRange(Transform(mob).Coordinates, range, _fires, LookupFlags.Static | LookupFlags.Sensors);
    }

    private static bool CrossesFlame(Vector2 relative, Vector2 travel)
    {
        var along = Vector2.Dot(relative, travel);
        if (along <= 0)
            return false;
        var closest = travel * MathF.Min(1, along / travel.LengthSquared());
        return Vector2.DistanceSquared(relative, closest) < 0.9f * 0.9f;
    }

    private bool FireAcross(EntityUid mob, Vector2 here, Vector2 destination)
    {
        var travel = destination - here;
        NearbyFires(mob, travel.Length() + 1);
        foreach (var flame in _fires)
        {
            if (CrossesFlame(_transform.GetWorldPosition(flame.Owner) - here, travel))
                return true;
        }
        return false;
    }

    // Steering also covers moving melee targets, bends in the patrol path and newly lit tiles between scans.
    private void AvoidFire(Entity<PveHunterComponent> hunter, ref NPCSteeringEvent args)
    {
        NearbyFires(hunter.Owner, 2f);
        foreach (var flame in _fires)
        {
            var relative = args.OffsetRotation.RotateVec(_transform.GetWorldPosition(flame.Owner) - args.WorldPosition);
            for (var i = 0; i < NPCSteeringSystem.Directions.Length; i++)
            {
                if (!CrossesFlame(relative, NPCSteeringSystem.Directions[i] * 0.45f))
                    continue;
                args.Steering.Interest[i] = 0;
                args.Steering.Danger[i] = 1;
            }
        }
    }

    private Vector2? DangerNear(PveRaidMapComponent raid, EntityUid rescuer, EntityUid patient)
    {
        var coords = Transform(patient).Coordinates;
        NearbyFires(patient, 1f);
        foreach (var flame in _fires)
            return _transform.GetWorldPosition(flame.Owner);

        Vector2? threat = null;
        var closest = SafeDistance * SafeDistance;
        var here = Transform(rescuer).LocalPosition;
        foreach (var marine in raid.Accounts.Keys)
        {
            if (!_mobs.IsAlive(marine) || Transform(marine).MapUid != coords.EntityId)
                continue;
            var point = _transform.GetWorldPosition(marine);
            var distance = Vector2.DistanceSquared(coords.Position, point);
            if (distance >= closest)
                continue;
            closest = distance;
            // A hidden marine can prevent treatment, but cannot reveal a direction to flee in.
            threat = CanSpot(rescuer, marine, Vector2.DistanceSquared(here, point)) ? point : coords.Position;
        }
        return threat;
    }

    private void ReleaseCasualty(EntityUid mob, PveHunterComponent hunter)
    {
        if (hunter.Casualty is not { } patient)
            return;
        hunter.Casualty = null;
        _steering.Unregister(mob);
        if (TryComp(patient, out PullableComponent? pullable) && _pulling.GetPuller(patient, pullable) == mob)
            _pulling.TryStopPull(patient, pullable);
    }

    private bool CanCarry(EntityUid root, EntityUid mob) =>
        Transform(mob).ParentUid == root && _blocker.CanMove(mob) && !_standing.IsDown(mob) &&
        !_pulling.IsPulled(mob) && !HasComp<XenoLeapingComponent>(mob);

    // Choose one responder before anyone moves. Reassess until the physical pull takes over.
    private void AssignRescuers(EntityUid root, PveRaidMapComponent raid, TimeSpan now)
    {
        foreach (var (mob, _, _) in raid.Patrols)
        {
            if (TryComp(mob, out PveHunterComponent? hunter))
                hunter.RespondTo = null;
        }

        foreach (var (patient, _, _) in raid.Patrols)
        {
            if (TerminatingOrDeleted(patient) || !_mobs.IsCritical(patient) || EntityManager.IsQueuedForDeletion(patient) ||
                Transform(patient).ParentUid != root || _buckle.IsBuckled(patient) || _pulling.IsPulled(patient) ||
                Comp<PveHunterComponent>(patient).Rescued && !_fire.IsOnFire(patient))
                continue;

            var point = Transform(patient).LocalPosition;
            EntityUid? nearest = null;
            EntityCoordinates? approach = null;
            var closest = 8f * 8f;
            foreach (var (mob, _, _) in raid.Patrols)
            {
                if (TerminatingOrDeleted(mob) || EntityManager.IsQueuedForDeletion(mob) || !_mobs.IsAlive(mob))
                    continue;
                var here = Transform(mob).LocalPosition;
                var distance = Vector2.DistanceSquared(here, point);
                if (distance >= closest)
                    continue;
                var hunter = Comp<PveHunterComponent>(mob);
                if (hunter.Captive != null || hunter.Responding || now < hunter.RetreatUntil ||
                    !hunter.InTerritory(point) || !CanCarry(root, mob) || _pulling.IsPulling(mob) ||
                    _thresholds.TryGetDeadPercentage(mob, Comp<DamageableComponent>(mob).TotalDamage, out var injury) && injury.Value >= 0.7f ||
                    !CanSpot(mob, patient, distance) || !_interaction.InRangeUnobstructed(mob, patient, 8f, GrabMask) ||
                    !_pulling.CanPull(mob, patient))
                    continue;

                EntityCoordinates? edge = null;
                if (distance > GrabReach * GrabReach)
                {
                    var stop = point + Vector2.Normalize(here - point) * (GrabReach - 0.25f);
                    if (FireAcross(mob, here, stop))
                        continue;
                    edge = new EntityCoordinates(root, stop);
                }
                nearest = mob;
                closest = distance;
                approach = edge;
            }
            if (nearest is not { } rescuer)
                continue;
            var helper = Comp<PveHunterComponent>(rescuer);
            helper.RespondTo = patient;
            helper.Approach = approach;
        }
    }

    private bool CarryToSafety(EntityUid root, PveRaidMapComponent raid, EntityUid mob, PveHunterComponent hunter,
        Vector2 here, TimeSpan now)
    {
        if (hunter.Casualty is not { } patient || TerminatingOrDeleted(patient) || EntityManager.IsQueuedForDeletion(patient) ||
            !_mobs.IsCritical(patient) || Transform(patient).ParentUid != root || _buckle.IsBuckled(patient) ||
            !CanCarry(root, mob) || _pulling.GetPuller(patient) != mob || !_blocker.CanInteract(mob, patient) ||
            !_interaction.InRangeUnobstructed(mob, patient, 1.6f, GrabMask) || now >= hunter.RescueDeadline)
        {
            ReleaseCasualty(mob, hunter);
            return false;
        }

        var danger = DangerNear(raid, mob, patient);
        var position = Transform(patient).LocalPosition;
        hunter.Maneuvering = true;
        if (danger == null && Vector2.DistanceSquared(position, hunter.GrabPosition) >= 2 * 2 &&
            !HasComp<SteppingOnFireComponent>(patient) && !HasComp<SteppingOnFireComponent>(mob))
        {
            Comp<PveHunterComponent>(patient).Rescued = true;
            if (_fire.IsOnFire(patient))
                _fire.Extinguish(patient);
            ReleaseCasualty(mob, hunter);
        }
        else if (MoveAway(root, mob, hunter, here, danger ?? hunter.GrabPosition) is null)
            ReleaseCasualty(mob, hunter);
        return true;
    }

    private void StartRescue(EntityUid mob, PveHunterComponent hunter, EntityUid target, TimeSpan now)
    {
        RemComp<NPCMeleeCombatComponent>(mob);
        hunter.Maneuvering = true;
        hunter.Trail = null;
        hunter.Ambush = null;
        if (hunter.Approach is { } approach)
        {
            _steering.Register(mob, approach).Range = 0.2f;
            return;
        }

        _steering.Unregister(mob);
        if (!_pulling.IsPulled(target) && _pulling.TryStartPull(mob, target) && _pulling.GetPuller(target) == mob)
        {
            hunter.Casualty = target;
            hunter.GrabPosition = Transform(target).LocalPosition;
            hunter.RescueDeadline = now + TimeSpan.FromSeconds(6);
        }
    }
}
