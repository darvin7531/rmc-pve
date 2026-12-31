using Content.Shared._RMC14.Xenonids.Leap;
using Content.Shared.Damage;
using Robust.Shared.GameStates;
using Robust.Shared.Physics.Events;

namespace Content.Shared._RMCPvE;

[RegisterComponent, NetworkedComponent]
public sealed partial class PveXenoComponent : Component;

[RegisterComponent, NetworkedComponent]
public sealed partial class PveAcidComponent : Component;

public sealed class PveXenoSystem : EntitySystem
{
    public override void Initialize()
    {
        SubscribeLocalEvent<PveXenoComponent, BeforeDamageChangedEvent>(OnDamage);
        SubscribeLocalEvent<PveXenoComponent, XenoLeapHitAttempt>(OnLeap);
        SubscribeLocalEvent<PveAcidComponent, PreventCollideEvent>(OnAcid);
    }

    private void OnDamage(Entity<PveXenoComponent> target, ref BeforeDamageChangedEvent args)
    {
        if (args.Origin is { } attacker && attacker != target.Owner && HasComp<PveXenoComponent>(attacker) &&
            args.Damage.AnyPositive())
            args.Cancelled = true;
    }

    private void OnLeap(Entity<PveXenoComponent> target, ref XenoLeapHitAttempt args)
    {
        if (HasComp<PveXenoComponent>(args.Leaper))
            args.Cancelled = true;
    }

    // Cancelling impact damage alone would still consume the projectile on the first ally.
    private void OnAcid(Entity<PveAcidComponent> acid, ref PreventCollideEvent args)
    {
        if (HasComp<PveXenoComponent>(args.OtherEntity))
            args.Cancelled = true;
    }
}
