using Content.Shared._RMC14.Damage;
using Content.Shared.Actions.Events;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Events;
using Content.Shared.Hands.Components;
using Content.Shared.Inventory.Events;
using Content.Shared.Mobs.Components;
using Content.Shared.Pulling.Events;
using Content.Shared.Strip.Components;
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
        SubscribeLocalEvent<MobStateComponent, BeingPulledAttemptEvent>(OnPull);
        SubscribeLocalEvent<StrippableComponent, IsEquippingTargetAttemptEvent>(OnEquip);
        SubscribeLocalEvent<StrippableComponent, IsUnequippingTargetAttemptEvent>(OnUnequip);
    }

    private bool InHub(EntityUid uid) => HasComp<PveHubMapComponent>(Transform(uid).MapUid);

    public bool ProtectsGear(EntityUid user, EntityUid target) => user != target && InHub(target);

    private void OnPull(Entity<MobStateComponent> ent, ref BeingPulledAttemptEvent args)
    {
        if (InHub(ent.Owner))
            args.Cancel();
    }

    private void OnEquip(Entity<StrippableComponent> ent, ref IsEquippingTargetAttemptEvent args)
    {
        if (!ProtectsGear(args.Equipee, ent.Owner))
            return;

        args.Reason = "rmc-pve-hub-personal-gear";
        args.Cancel();
    }

    private void OnUnequip(Entity<StrippableComponent> ent, ref IsUnequippingTargetAttemptEvent args)
    {
        if (!ProtectsGear(args.Unequipee, ent.Owner))
            return;

        args.Reason = "rmc-pve-hub-personal-gear";
        args.Cancel();
    }

    private void OnDamage(Entity<DamageableComponent> ent, ref DamageModifyAfterResistEvent args)
    {
        // Mixed effects can heal one type and damage another. Never mutate the caller's specifier.
        if (InHub(ent.Owner) && !HasComp<Content.Shared._RMC14.ShootingTarget.RMCTargetComponent>(ent.Owner) && args.Damage.AnyPositive())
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
