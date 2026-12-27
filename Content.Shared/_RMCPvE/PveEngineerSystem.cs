using System.Linq;
using Content.Shared._RMC14.Construction;
using Content.Shared._RMC14.Construction.Prototypes;
using Content.Shared._RMC14.Construction.Upgrades;
using Content.Shared._RMC14.Entrenching;
using Content.Shared._RMC14.Explosion;
using Content.Shared._RMC14.Item.Deploy;
using Content.Shared._RMC14.Sentry;
using Content.Shared._RMC14.Weapons.Ranged.IFF;
using Content.Shared.Interaction;
using Content.Shared.Interaction.Events;
using Content.Shared.Item;
using Content.Shared.Popups;
using Content.Shared.Stacks;
using Content.Shared.Sticky;
using Content.Shared.Weapons.Ranged.Events;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.Shared._RMCPvE;

public sealed partial class PveEngineerSystem : EntitySystem
{
    [Dependency] private readonly SharedPopupSystem _popup = default!;
    [Dependency] private readonly IPrototypeManager _prototypes = default!;
    private static readonly EntProtoId<IFFFactionComponent> Marines = "FactionMarine";

    public override void Initialize()
    {
        // Waypoint assigns a class, not an RMC job ID. Both mines and sentries query this event.
        SubscribeLocalEvent<PveClassComponent, GetIFFFactionEvent>(OnFaction, before: [typeof(GunIFFSystem)]);
        SubscribeLocalEvent<ItemComponent, GettingUsedAttemptEvent>(OnUse);
        SubscribeLocalEvent<SentryComponent, ShotAttemptedEvent>(OnShot);
        SubscribeLocalEvent<SentryComponent, EquipmentDeployDoAfterEvent>(OnDeploy, before: [typeof(DeployableEquipmentSystem)]);
        SubscribeLocalEvent<RMCExplosiveDeleteComponent, AttemptEntityStickEvent>(OnPlant);
        // Full bags also have a world activation verb; construction windows can survive a map change.
        SubscribeLocalEvent<StackComponent, ActivateInWorldEvent>(OnActivate, before: [typeof(BarricadeSystem)]);
        SubscribeLocalEvent<RMCConstructionItemComponent, BoundUserInterfaceMessageAttempt>(OnConstruction);
        SubscribeLocalEvent<RMCConstructionUpgradeTargetComponent, BoundUserInterfaceMessageAttempt>(OnUpgrade);
        SubscribeLocalEvent<RMCConstructionAttemptEvent>(OnConstructionAttempt);
    }

    private void OnFaction(Entity<PveClassComponent> user, ref GetIFFFactionEvent args)
    {
        args.Factions.Add(Marines);
    }

    private bool InHub(EntityUid uid) => HasComp<PveHubMapComponent>(Transform(uid).MapUid);

    private void OnUse(EntityUid item, ItemComponent component, GettingUsedAttemptEvent args)
    {
        if (!InHub(args.User))
            return;

        if (!HasComp<SentryComponent>(item) && !HasComp<RMCLandmineComponent>(item) &&
            !HasComp<RMCExplosiveDeleteComponent>(item) && !HasComp<RMCConstructionItemComponent>(item) &&
            !HasComp<FullSandbagComponent>(item) && !HasComp<EntrenchingToolComponent>(item) &&
            MetaData(item).EntityPrototype?.ID is not ("BarbedWire1" or "BarbedWire10" or "BarbedWire15" or "CMFoldingBarricade"))
            return;

        args.Cancel();
        _popup.PopupClient(Loc.GetString("rmc-pve-field-only"), args.User, args.User);
    }

    private void OnDeploy(Entity<SentryComponent> item, ref EquipmentDeployDoAfterEvent args)
    {
        if (!args.Cancelled && (InHub(args.User) || InHub(item.Owner)))
            args.Handled = true;
    }

    private void OnShot(Entity<SentryComponent> item, ref ShotAttemptedEvent args)
    {
        if (InHub(item.Owner))
            args.Cancel();
    }

    private void OnPlant(Entity<RMCExplosiveDeleteComponent> item, ref AttemptEntityStickEvent args)
    {
        if (InHub(args.User) || InHub(args.Target))
            args.Cancelled = true;
    }

    private void OnActivate(Entity<StackComponent> stack, ref ActivateInWorldEvent args)
    {
        if (HasComp<FullSandbagComponent>(stack) && InHub(args.User))
            args.Handled = true;
    }

    private void OnConstruction(Entity<RMCConstructionItemComponent> item, ref BoundUserInterfaceMessageAttempt args)
    {
        if (InHub(args.Actor))
        {
            args.Cancel();
            return;
        }

        if (args.Message is not RMCConstructionBuiMsg build || !TryComp(args.Actor, out PveClassComponent? role))
            return;

        // The native menu sends both the recipe and quantity. Accept only choices offered by this material.
        if (MetaData(item).EntityPrototype is not { } proto ||
            PveClassEquipment.RequiredTraining(proto.ID) is { } required && !PveClassEquipment.Qualifies(role.Training, proto.ID, required) ||
            item.Comp.Buildable is not { } menu || !_prototypes.TryIndex<RMCConstructionPrototype>(build.Build, out var recipe) ||
            recipe.IsDivider || recipe.Listed != null ||
            build.Amount != recipe.Amount && recipe.StackAmounts?.Contains(build.Amount) != true ||
            !menu.Any(entry => entry == build.Build || _prototypes.Index(entry).Listed?.Contains(build.Build) == true))
            args.Cancel();
    }

    private void OnUpgrade(Entity<RMCConstructionUpgradeTargetComponent> item, ref BoundUserInterfaceMessageAttempt args)
    {
        if (InHub(args.Actor) || args.Message is RMCConstructionUpgradeBuiMsg upgrade &&
            HasComp<PveClassComponent>(args.Actor) && item.Comp.Upgrades?.Contains(upgrade.Upgrade) != true)
            args.Cancel();
    }

    private void OnConstructionAttempt(ref RMCConstructionAttemptEvent args)
    {
        if (args.Location.IsValid(EntityManager) && InHub(args.Location.EntityId))
        {
            args.Popup = Loc.GetString("rmc-pve-field-only");
            args.Cancelled = true;
        }
    }
}
