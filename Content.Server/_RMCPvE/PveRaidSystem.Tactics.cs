using System.Numerics;
using Content.Server.NPC.Components;
using Content.Shared._RMC14.Stealth;
using Content.Shared._RMC14.Xenonids.Leap;
using Content.Shared.Damage;
using Content.Shared.Mobs.Systems;
using Content.Shared.Physics;
using Robust.Shared.Map;

namespace Content.Server._RMCPvE;

public sealed partial class PveHunterComponent
{
    public string Caste = default!;
    public EntityCoordinates? Retreat;
    public TimeSpan RetreatUntil;
    public EntityCoordinates? Detour;
    public TimeSpan DetourUntil;
    public TimeSpan NextFlank;
    public TimeSpan NextRetreat;
    public bool Maneuvering;
    public EntityCoordinates? Trail;
    public TimeSpan TrailUntil;
}

public sealed partial class PveRaidSystem
{
    [Dependency] private readonly DamageableSystem _hiveDamage = default!;
    [Dependency] private readonly MobThresholdSystem _thresholds = default!;

    private bool CanSpot(EntityUid mob, EntityUid marine, float distanceSquared) =>
        distanceSquared < 8 * 8 &&
        (distanceSquared <= 4 || !TryComp(marine, out EntityActiveInvisibleComponent? cloak) || cloak.Opacity >= 0.15f) &&
        // Packmates block shots, not sight. Walls and all other opaque obstacles still count.
        _interaction.InRangeUnobstructed(mob, marine, 8f, CollisionGroup.Opaque, e => HasComp<PveHunterComponent>(e));

    private EntityUid? PickPrey(EntityUid root, PveRaidMapComponent raid, EntityUid mob, PveHunterComponent hunter,
        Vector2 here, out float distance)
    {
        distance = float.MaxValue;
        var visible = 0;
        EntityUid? nearest = null;
        // Score isolation only against squadmates this hunter can actually see.
        Span<EntityUid> candidates = stackalloc EntityUid[raid.Accounts.Count];
        foreach (var marine in raid.Accounts.Keys)
        {
            if (!Exists(marine) || !_mobs.IsAlive(marine) || Transform(marine).ParentUid != root)
                continue;
            var point = Transform(marine).LocalPosition;
            var d = Vector2.DistanceSquared(here, point);
            if (!hunter.InTerritory(point) || !CanSpot(mob, marine, d))
                continue;
            candidates[visible++] = marine;
            if (d < distance)
            {
                distance = d;
                nearest = marine;
            }
        }
        if (hunter.Caste != "RMCPvEHunter" || visible < 2 || distance <= 1.5f * 1.5f)
            return nearest;

        var separation = 4f * 4f;
        var bestDistance = float.MaxValue;
        foreach (var candidate in candidates[..visible])
        {
            var point = Transform(candidate).LocalPosition;
            var support = float.MaxValue;
            foreach (var other in candidates[..visible])
            {
                if (other != candidate)
                    support = MathF.Min(support, Vector2.DistanceSquared(point, Transform(other).LocalPosition));
            }
            var d = Vector2.DistanceSquared(here, point);
            if (support < separation || support == separation && d >= bestDistance)
                continue;
            separation = support;
            nearest = candidate;
            distance = bestDistance = d;
        }
        return nearest;
    }

    private bool MoveAside(EntityUid mob, PveHunterComponent hunter, EntityCoordinates site)
    {
        if (!ClearTile(site) || !_interaction.InRangeUnobstructed(mob, site, 10f, CollisionGroup.MobMask) ||
            FireAcross(mob, _transform.GetWorldPosition(mob), site.Position))
            return false;
        RemComp<NPCMeleeCombatComponent>(mob);
        _steering.Register(mob, site).Range = 0.6f;
        hunter.Maneuvering = true;
        return true;
    }

    private bool TryRetreat(EntityUid root, EntityUid mob, PveHunterComponent hunter, Vector2 here,
        Vector2? threat, TimeSpan now)
    {
        if (hunter.NextRetreat > now)
        {
            if (hunter.Retreat is not { } cover || now >= hunter.RetreatUntil ||
                Vector2.DistanceSquared(cover.Position, here) < 1)
                return false;
            return MoveAside(mob, hunter, cover);
        }
        if (threat is not { } enemy || !_blocker.CanMove(mob) ||
            !_thresholds.TryGetDeadPercentage(mob, Comp<DamageableComponent>(mob).TotalDamage, out var injury) ||
            injury.Value < 0.7f)
            return false;

        if (MoveAway(root, mob, hunter, here, enemy) is not { } site)
            return false;
        hunter.Retreat = site;
        hunter.RetreatUntil = now + TimeSpan.FromSeconds(2.5);
        hunter.Detour = null;
        hunter.NextRetreat = now + TimeSpan.FromSeconds(9);
        hunter.NextFlank = hunter.NextRetreat;
        hunter.Trail = null;
        return true;
    }

    private EntityCoordinates? MoveAway(EntityUid root, EntityUid mob, PveHunterComponent hunter,
        Vector2 here, Vector2 enemy)
    {
        var away = here == enemy ? Vector2.UnitX : Vector2.Normalize(here - enemy);
        var side = new Vector2(-away.Y, away.X);
        ReadOnlySpan<Vector2> directions = [away, Vector2.Normalize(away + side), Vector2.Normalize(away - side), side, -side];
        for (var length = 6; length >= 3; length -= 3)
        foreach (var direction in directions)
        {
            var site = new EntityCoordinates(root, here + direction * length);
            if (MoveAside(mob, hunter, site))
                return site;
        }
        return null;
    }

    private bool ReadyToFlank(EntityUid mob, PveHunterComponent hunter, TimeSpan now) =>
        !hunter.Responding && now >= hunter.RetreatUntil && !_pulling.IsPulling(mob) &&
        (!_thresholds.TryGetDeadPercentage(mob, Comp<DamageableComponent>(mob).TotalDamage, out var injury) ||
         injury.Value < 0.7f);

    private bool TryFlank(EntityUid root, PveRaidMapComponent raid, EntityUid mob, PveHunterComponent hunter,
        Vector2 here, EntityUid seen, TimeSpan now)
    {
        var prey = Transform(seen).LocalPosition;
        var distance = Vector2.DistanceSquared(here, prey);
        if (distance < 2.5f * 2.5f || Transform(mob).ParentUid != root || !_blocker.CanMove(mob) ||
            !ReadyToFlank(mob, hunter, now))
            return false;
        if (now < hunter.NextFlank)
            return now < hunter.DetourUntil && hunter.Detour is { } goal &&
                   Vector2.DistanceSquared(here, goal.Position) > 1 && MoveAside(mob, hunter, goal);

        Span<(float Distance, EntityUid Mob)> pack = stackalloc (float, EntityUid)[raid.Patrols.Count];
        pack[0] = (distance, mob);
        var count = 1;
        Vector2? occupied = null;
        foreach (var (ally, _, _) in raid.Patrols)
        {
            if (ally == mob || !TryComp(ally, out PveHunterComponent? partner) || partner.Caste != "RMCPvERunner" ||
                !_mobs.IsAlive(ally) || Transform(ally).ParentUid != root || EntityManager.IsQueuedForDeletion(ally))
                continue;
            var other = Transform(ally).LocalPosition;
            var gap = Vector2.DistanceSquared(here, other);
            if (gap > 6 * 6 || Vector2.DistanceSquared(prey, other) >= 8 * 8 ||
                !ReadyToFlank(ally, partner, now) || (!_blocker.CanMove(ally) && !HasComp<XenoLeapingComponent>(ally)) ||
                !CanSpot(mob, ally, gap) ||
                PickPrey(root, raid, ally, partner, other, out var range) != seen)
                continue;
            // Distances can change while the previous flankers are still moving.
            if (now < partner.DetourUntil && partner.Detour is { } lane)
            {
                if (occupied != null)
                    return false;
                occupied = lane.Position;
            }
            pack[count++] = (range, ally);
        }
        if (count < 2)
            return false;

        // A pair splits. In a larger pack the nearest keeps its normal attack and the next two split.
        pack = pack[..count];
        pack.Sort(static (a, b) => a.Distance == b.Distance ? a.Mob.CompareTo(b.Mob) : a.Distance.CompareTo(b.Distance));
        var wings = count == 2 ? pack : pack[1..3];
        if (mob != wings[0].Mob && mob != wings[1].Mob)
            return false;

        var mate = mob == wings[0].Mob ? wings[1].Mob : wings[0].Mob;
        var position = Transform(mate).LocalPosition;
        var direction = prey - (here + position) / 2;
        if (direction.LengthSquared() < 1)
            return false;
        var side = Vector2.Normalize(new Vector2(-direction.Y, direction.X));
        var offset = Vector2.Dot(here - position, side);
        if (offset < 0 || offset == 0 && mob.CompareTo(mate) < 0)
            side = -side;
        var site = new EntityCoordinates(root, prey + side * 3);
        if (occupied is { } taken && Vector2.DistanceSquared(site.Position, taken) < 3 * 3)
            return false;
        if (!MoveAside(mob, hunter, site))
            return false;
        hunter.Detour = site;
        hunter.DetourUntil = now + TimeSpan.FromSeconds(1.7);
        hunter.NextFlank = now + TimeSpan.FromSeconds(6);
        return true;
    }
}
