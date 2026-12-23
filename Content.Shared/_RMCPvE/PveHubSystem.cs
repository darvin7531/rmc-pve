using Content.Shared._RMC14.Damage;
using Content.Shared.Actions.Events;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Events;
using Content.Shared.Hands.Components;
using Robust.Shared.GameStates;

namespace Content.Shared._RMCPvE;

[RegisterComponent, NetworkedComponent]
public sealed partial class PveHubMapComponent : Component;

public sealed class PveHubSystem : EntitySystem
{
    public override void Initialize()
    {
        SubscribeLocalEvent<DamageableComponent, DamageModifyAfterResistEvent>(OnDamage);
        SubscribeLocalEvent<StaminaComponent, BeforeStaminaDamageEvent>(OnStaminaDamage);
        SubscribeLocalEvent<HandsComponent, DisarmAttemptEvent>(OnDisarm);
    }

    private bool InHub(EntityUid uid) => HasComp<PveHubMapComponent>(Transform(uid).MapUid);

    private void OnDamage(Entity<DamageableComponent> ent, ref DamageModifyAfterResistEvent args)
    {
        // Mixed effects can heal one type and damage another. Never mutate the caller's specifier.
        if (InHub(ent.Owner) && args.Damage.AnyPositive())
            args.Damage = DamageSpecifier.GetNegative(args.Damage);
    }

    private void OnStaminaDamage(Entity<StaminaComponent> ent, ref BeforeStaminaDamageEvent args)
    {
        if (args.Value > 0 && InHub(ent.Owner))
            args.Cancelled = true;
    }

    private void OnDisarm(Entity<HandsComponent> ent, ref DisarmAttemptEvent args)
    {
        if (InHub(args.TargetUid))
            args.Cancelled = true;
    }
}