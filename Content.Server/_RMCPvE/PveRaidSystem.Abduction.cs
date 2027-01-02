using System.Collections.Generic;
using System.Numerics;
using Content.Server.Movement.Components;
using Content.Server.NPC.Components;
using Content.Shared._RMC14.Fireman;
using Content.Shared._RMC14.Medical.CPR;
using Content.Shared._RMC14.Standing;
using Content.Shared._RMC14.Xenonids.Construction.Nest;
using Content.Shared.Damage;
using Content.Shared.Movement.Pulling.Components;
using Content.Shared.Movement.Pulling.Systems;
using Content.Shared.Physics;

namespace Content.Server._RMCPvE;

public sealed partial class PveHunterComponent
{
    public EntityUid? Captive;
    public EntityUid CaptiveNest;
    public TimeSpan DragAfter;
    public TimeSpan ProgressUntil;
    public float NestDistance;
}

public sealed partial class PveRaidMapComponent
{
    // A second hunter must also respect the team's rescue window.
    public readonly Dictionary<EntityUid, TimeSpan> RescueUntil = new();
}

public sealed partial class PveRaidSystem
{
    [Dependency] private readonly PullingSystem _pulling = default!;
    private const float NestReach = 0.5f;
    private const CollisionGroup GrabMask = CollisionGroup.MobMask | CollisionGroup.InteractImpassable;

    private bool Helpless(EntityUid root, EntityUid marine) =>
        !TerminatingOrDeleted(marine) && !EntityManager.IsQueuedForDeletion(marine) &&
        Transform(marine).ParentUid == root && !_blocker.CanMove(marine) &&
        (_mobs.IsCritical(marine) || _mobs.IsAlive(marine) && _standing.IsDown(marine) &&
            CompOrNull<RMCRestComponent>(marine)?.Resting != true) &&
        !_containers.IsEntityInContainer(marine) && !_buckle.IsBuckled(marine) &&
        !HasComp<ReceivingCPRComponent>(marine) && !HasComp<BeingFiremanCarriedComponent>(marine);

    private bool FreeNest(EntityUid root, EntityUid nest) =>
        !TerminatingOrDeleted(nest) && !EntityManager.IsQueuedForDeletion(nest) &&
        TryComp(nest, out XenoNestComponent? bed) && bed.Nested == null && Transform(nest).ParentUid == root;

    private void ReleaseCaptive(EntityUid mob, PveHunterComponent hunter)
    {
        if (hunter.Captive is not { } marine)
            return;

        hunter.Captive = null;
        // TryRetreat may already have registered a route to cover this scan.
        if (TryComp(mob, out NPCSteeringComponent? steering) &&
            (hunter.Retreat is not { } cover || !steering.Coordinates.Equals(cover)))
            _steering.Unregister(mob, steering);
        if (TryComp(marine, out TransformComponent? xform) && TryComp(xform.ParentUid, out PveRaidMapComponent? raid) &&
            raid.Accounts.ContainsKey(marine))
            raid.RescueUntil[marine] = _timing.CurTime + TimeSpan.FromSeconds(4);
        if (TryComp(marine, out PullableComponent? pullable) && _pulling.GetPuller(marine, pullable) == mob)
            _pulling.TryStopPull(marine, pullable);
    }

    private bool TryAbduct(EntityUid root, PveRaidMapComponent raid, EntityUid mob, PveHunterComponent hunter,
        Vector2 here, TimeSpan now)
    {
        if (Transform(mob).ParentUid != root || EntityManager.IsQueuedForDeletion(mob) ||
            !_blocker.CanMove(mob) || _standing.IsDown(mob) || _pulling.IsPulled(mob) || !_mobs.IsAlive(mob) ||
            _thresholds.TryGetDeadPercentage(mob, Comp<DamageableComponent>(mob).TotalDamage, out var injury) && injury.Value >= 0.7f)
        {
            ReleaseCaptive(mob, hunter);
            return false;
        }

        if (hunter.Captive is { } captive)
        {
            var nest = hunter.CaptiveNest;
            if (!raid.Accounts.ContainsKey(captive) || !Helpless(root, captive) || _pulling.GetPuller(captive) != mob ||
                !FreeNest(root, nest) || !_blocker.CanInteract(mob, captive) ||
                !_interaction.InRangeUnobstructed(mob, captive, 1.6f, GrabMask, e => e == nest))
            {
                ReleaseCaptive(mob, hunter);
                return false;
            }

            var destination = Transform(nest).Coordinates;
            var remaining = Vector2.Distance(Transform(captive).LocalPosition, destination.Position);
            if (remaining <= NestReach || now >= hunter.ProgressUntil)
            {
                ReleaseCaptive(mob, hunter);
                return false;
            }

            hunter.Maneuvering = true;
            if (now < hunter.DragAfter)
                return true;
            if (remaining < hunter.NestDistance - 0.3f)
            {
                hunter.NestDistance = remaining;
                hunter.ProgressUntil = now + TimeSpan.FromSeconds(3);
            }
            if (Vector2.DistanceSquared(here, destination.Position) > 0.4f * 0.4f)
                _steering.Register(mob, destination).Range = 0.2f;
            else
            {
                _steering.Unregister(mob);
                // The native joint leaves a metre of slack. Pull the last step onto the nest by impulse.
                if (_interaction.InRangeUnobstructed(captive, nest, 1.6f, GrabMask))
                    EnsureComp<PullMovingComponent>(captive).MovingTo = destination;
            }
            return true;
        }

        if (_pulling.IsPulling(mob))
            return false;

        EntityUid? prey = null;
        var closest = float.MaxValue;
        foreach (var marine in raid.Accounts.Keys)
        {
            if (!Helpless(root, marine) || _pulling.IsPulled(marine) || raid.RescueUntil.GetValueOrDefault(marine) > now)
                continue;
            var distance = Vector2.DistanceSquared(here, Transform(marine).LocalPosition);
            if (distance >= closest || !CanSpot(mob, marine, distance) || !_pulling.CanPull(mob, marine) ||
                !_interaction.InRangeUnobstructed(mob, marine, 8f, GrabMask))
                continue;
            prey = marine;
            closest = distance;
        }
        if (prey is not { } victim)
            return false;

        var position = Transform(victim).Coordinates;
        EntityUid? goal = null;
        var nearest = float.MaxValue;
        foreach (var nest in raid.Nests)
        {
            if (!FreeNest(root, nest))
                continue;
            var distance = Vector2.Distance(position.Position, Transform(nest).LocalPosition);
            if (distance >= nearest)
                continue;
            goal = nest;
            nearest = distance;
        }
        if (goal is not { } target || nearest <= NestReach)
            return false;

        RemComp<NPCMeleeCombatComponent>(mob);
        hunter.Maneuvering = true;
        hunter.Trail = null;
        hunter.Ambush = null;
        if (closest > 1.1f * 1.1f)
        {
            _steering.Register(mob, position).Range = 0.8f;
            return true;
        }

        _steering.Unregister(mob);
        // TryStartPull itself neither checks range nor preserves an existing puller.
        if (_pulling.IsPulled(victim) || !_pulling.TryStartPull(mob, victim) || _pulling.GetPuller(victim) != mob)
            return true;

        hunter.Captive = victim;
        hunter.CaptiveNest = target;
        hunter.NestDistance = nearest;
        hunter.DragAfter = now + TimeSpan.FromSeconds(1);
        hunter.ProgressUntil = hunter.DragAfter + TimeSpan.FromSeconds(3);
        Notify(raid.Accounts.Keys, Loc.GetString("pve-abduction", ("name", Name(victim))));
        return true;
    }
}
