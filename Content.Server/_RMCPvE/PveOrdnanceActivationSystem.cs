using Content.Server.Explosion.EntitySystems;
using Content.Shared._RMCPvE;
using Content.Shared.Explosion.Components;
using Content.Shared.Interaction.Events;
using Content.Shared.Popups;

namespace Content.Server._RMCPvE;

public sealed partial class PveOrdnanceActivationSystem : EntitySystem
{
    [Dependency] private readonly SharedPopupSystem _popup = default!;

    public override void Initialize()
    {
        // Stop priming, not InteractUsing: loading a launcher in the hub is safe.
        SubscribeLocalEvent<ExplosiveComponent, UseInHandEvent>(OnPrime, before: [typeof(TriggerSystem)]);
    }

    private void OnPrime(EntityUid uid, ExplosiveComponent component, UseInHandEvent args)
    {
        if (args.Handled || !HasComp<OnUseTimerTriggerComponent>(uid) || !HasComp<PveHubMapComponent>(Transform(uid).MapUid))
            return;

        args.Handled = true;
        args.ApplyDelay = false;
        _popup.PopupEntity(Loc.GetString("rmc-pve-field-only"), uid, args.User);
    }
}
