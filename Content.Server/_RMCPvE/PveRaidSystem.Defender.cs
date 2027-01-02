using System.Numerics;
using Content.Shared._RMC14.Atmos;
using Content.Shared._RMC14.Explosion;
using Content.Shared.Damage;
using Robust.Shared.Map;

namespace Content.Server._RMCPvE;

public sealed partial class PveHunterComponent
{
    public TimeSpan CoverAfter;
    public bool Screening;
}

public sealed partial class PveRaidSystem
{
    private void OnGuardHit(Entity<PveHunterComponent> guard, ref DamageChangedEvent args)
    {
        if (guard.Comp.Caste != "RMCPvEDefender" || !args.DamageIncreased)
            return;

        guard.Comp.CoverAfter = _timing.CurTime + TimeSpan.FromSeconds(4);
        if (guard.Comp.Screening)
        {
            guard.Comp.Screening = false;
            _steering.Unregister(guard.Owner);
        }
    }

    private void TryScreen(EntityUid root, PveRaidMapComponent raid, EntityUid mob, PveHunterComponent guard,
        Vector2 here, Vector2 enemy, TimeSpan now)
    {
        if (now < guard.CoverAfter || !CanCarry(root, mob) || _pulling.IsPulling(mob) ||
            _fire.IsOnFire(mob) || HasComp<SteppingOnFireComponent>(mob) ||
            _thresholds.TryGetDeadPercentage(mob, Comp<DamageableComponent>(mob).TotalDamage, out var injury) && injury.Value >= 0.7f)
            return;

        Vector2? destination = null;
        var best = float.MaxValue;
        var coveringTow = false;
        foreach (var (ally, _, _) in raid.Patrols)
        {
            if (ally == mob || TerminatingOrDeleted(ally) || EntityManager.IsQueuedForDeletion(ally) ||
                Transform(ally).ParentUid != root || !TryComp(ally, out PveHunterComponent? other))
                continue;

            // Cover the trailing body, not the rescuer's destination. Never step between the two.
            var towing = _mobs.IsCritical(ally) && _pulling.GetPuller(ally) is { } carrier &&
                         TryComp(carrier, out PveHunterComponent? helper) && helper.Casualty == ally;
            if (!towing && (coveringTow || !_mobs.IsAlive(ally) || other.Responding ||
                other.Caste is not ("RMCPvEDrone" or "RMCPvESpitter" or "RMCPvERunner") && now >= other.RetreatUntil))
                continue;

            var position = Transform(ally).LocalPosition;
            var gap = Vector2.DistanceSquared(here, position);
            var line = enemy - position;
            var length = line.Length();
            if (gap > 6 * 6 || length < 2.5f || length > 8 || !guard.InTerritory(position) ||
                !CanSpot(mob, ally, gap) || !_interaction.InRangeUnobstructed(ally, new EntityCoordinates(root, enemy), 8f, GrabMask))
                continue;

            var front = position + line / length * MathF.Min(2f, length / 2);
            if (towing && _pulling.GetPuller(ally) is { } puller &&
                Vector2.DistanceSquared(front, Transform(puller).LocalPosition) < 1)
                continue;
            var travel = Vector2.DistanceSquared(here, front);
            if (travel > 5 * 5 || towing == coveringTow && travel >= best || Vector2.DistanceSquared(front, guard.Post!.Value) > 4 * 4 ||
                !ClearTile(new EntityCoordinates(root, front)) || GuardDanger(mob, here, front))
                continue;
            best = travel;
            coveringTow = towing;
            destination = front;
        }

        if (destination is not { } site)
            return;
        if (Vector2.DistanceSquared(here, site) <= 0.5f * 0.5f)
        {
            _steering.Unregister(mob);
            guard.Maneuvering = true;
        }
        else if (!MoveAside(mob, guard, new EntityCoordinates(root, site)))
            return;
        guard.Screening = true;
    }

    private bool GuardDanger(EntityUid mob, Vector2 here, Vector2 site)
    {
        var travel = site - here;
        foreach (var id in _lookup.GetEntitiesInRange(Transform(mob).Coordinates, travel.Length() + 2,
                     LookupFlags.Static | LookupFlags.StaticSundries | LookupFlags.Sensors))
        {
            if (HasComp<RMCIgniteOnCollideComponent>(id) || HasComp<TileFireComponent>(id))
            {
                var fire = _transform.GetWorldPosition(id);
                if (Vector2.DistanceSquared(site, fire) < 1 || CrossesFlame(fire - here, travel))
                    return true;
            }
            else if (TryComp(id, out RMCLandmineComponent? mine) && mine.Armed)
            {
                // The M20 trigger extends 1.5 tiles forward from its base.
                var tip = _transform.GetWorldRotation(id).RotateVec(new Vector2(0, -1.5f));
                var origin = _transform.GetWorldPosition(id) - here;
                if (CrossesFlame(origin, travel) || CrossesFlame(origin + tip / 2, travel) || CrossesFlame(origin + tip, travel))
                    return true;
            }
        }
        return false;
    }
}
