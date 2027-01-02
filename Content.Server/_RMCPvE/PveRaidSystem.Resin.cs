using System.Numerics;
using Content.Shared.Damage;
using Content.Shared.FixedPoint;
using Robust.Shared.Map;

namespace Content.Server._RMCPvE;

public sealed partial class PveHunterComponent
{
    public TimeSpan NextResinRepair;
}

public sealed partial class PveRaidSystem
{
    private static readonly Vector2[] RepairOffsets = [Vector2.UnitX, -Vector2.UnitX, Vector2.UnitY, -Vector2.UnitY];

    private bool TryRepairResin(EntityUid root, PveRaidMapComponent raid, EntityUid mob, PveHunterComponent hunter,
        Vector2 here, TimeSpan now)
    {
        if (!_blocker.CanMove(mob) || Transform(mob).ParentUid != root)
            return false;

        const float reach = 1.5f;
        var closest = 10f * 10f;
        EntityCoordinates? approach = null;
        foreach (var target in raid.Resin)
        {
            if (!TryComp(target, out DamageableComponent? damage) || damage.TotalDamage <= 0 ||
                TerminatingOrDeleted(target) || EntityManager.IsQueuedForDeletion(target))
                continue;

            var site = Transform(target).Coordinates;
            var distance = Vector2.DistanceSquared(here, site.Position);
            if (site.EntityId != root || distance > closest || !hunter.InTerritory(site.Position) ||
                !_blocker.CanInteract(mob, target))
                continue;

            if (distance <= reach * reach && _interaction.InRangeUnobstructed(mob, target, reach))
            {
                _steering.Unregister(mob);
                if (now < hunter.NextResinRepair)
                    return true;

                hunter.NextResinRepair = now + TimeSpan.FromSeconds(2);
                // Structural damage isn't in a damage group. Share one dose across all actual types.
                var remaining = FixedPoint2.New(20);
                var repair = new DamageSpecifier();
                foreach (var (type, amount) in damage.Damage.DamageDict)
                {
                    if (amount <= 0)
                        continue;
                    var healed = FixedPoint2.Min(remaining, amount);
                    repair.DamageDict[type] = -healed;
                    remaining -= healed;
                    if (remaining == 0)
                        break;
                }
                _hiveDamage.TryChangeDamage(target, repair, ignoreResistances: true, origin: mob);
                return true;
            }

            // Path to an open side, not into the solid wall.
            var nearestSide = float.MaxValue;
            foreach (var offset in RepairOffsets)
            {
                var side = site.Offset(offset);
                var travel = Vector2.DistanceSquared(here, side.Position);
                if (travel >= nearestSide || !ClearTile(side))
                    continue;
                nearestSide = travel;
                closest = distance;
                approach = side;
            }
        }

        if (approach is not { } destination)
            return false;
        _steering.Register(mob, destination).Range = 0.4f;
        return true;
    }
}
