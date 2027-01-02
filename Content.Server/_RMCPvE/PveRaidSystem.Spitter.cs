using System.Numerics;
using Content.Server.NPC.Components;
using Content.Shared._RMC14.Xenonids.Projectile.Spit.Standard;
using Content.Shared.Physics;
using Robust.Shared.Map;

namespace Content.Server._RMCPvE;

public sealed partial class PveRaidSystem
{
    private bool Strafe(EntityUid root, EntityUid mob, PveHunterComponent hunter, Vector2 here, Vector2 away)
    {
        var side = new Vector2(-away.Y, away.X) * 2;
        ReadOnlySpan<Vector2> offsets = [side, -side];
        foreach (var offset in offsets)
        {
            var site = new EntityCoordinates(root, here + offset);
            if (!hunter.InTerritory(site.Position) || !MoveAside(mob, hunter, site))
                continue;
            hunter.Detour = site;
            return true;
        }
        return false;
    }

    private bool TrySkirmish(EntityUid root, EntityUid mob, PveHunterComponent hunter,
        Vector2 here, EntityUid seen, Vector2 point, TimeSpan now)
    {
        var distance = Vector2.DistanceSquared(here, point);
        if (distance > 6 * 6 || !_blocker.CanMove(mob) || _actions.GetAction(hunter.Ability) is not { } action)
            return false;

        var away = here == point ? Vector2.UnitX : Vector2.Normalize(here - point);
        if (distance < 2.5f * 2.5f)
        {
            hunter.Detour = null;
            var back = new EntityCoordinates(root, here + away * 3);
            return hunter.InTerritory(back.Position) && MoveAside(mob, hunter, back) ||
                   Strafe(root, mob, hunter, here, away);
        }

        hunter.Aiming = true;
        var screened = false;
        bool IgnoreAlly(EntityUid id)
        {
            if (!IsPackmate(id))
                return false;
            if (TryComp(id, out PveHunterComponent? ally) && ally.Caste == "RMCPvEDefender" && _mobs.IsAlive(id))
                screened = true;
            return true;
        }
        if (!_interaction.InRangeUnobstructed(mob, seen, 6f,
                CollisionGroup.MobMask | CollisionGroup.Opaque | CollisionGroup.BulletImpassable, IgnoreAlly))
        {
            if (Strafe(root, mob, hunter, here, away))
                return true;
        }
        else if (_actions.ValidAction(action) && _actions.GetEvent(action.Owner) is XenoSpitActionEvent spit)
        {
            spit.Target = Transform(seen).Coordinates;
            _actions.PerformAction(mob, action, spit, predicted: false);
            hunter.Detour = null;
            if (spit.Handled && !screened && Strafe(root, mob, hunter, here, away))
                return true;
        }
        else if (!screened && _actions.IsCooldownActive(action.Comp, now) && hunter.Detour is { } goal &&
                 Vector2.DistanceSquared(here, goal.Position) > 0.6f * 0.6f && MoveAside(mob, hunter, goal))
            return true;

        hunter.Detour = null;
        RemComp<NPCMeleeCombatComponent>(mob);
        _steering.Unregister(mob);
        return true;
    }
}
