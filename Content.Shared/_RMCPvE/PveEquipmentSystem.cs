using Content.Shared._RMC14.Weapons.Ranged.Flamer;
using Content.Shared.Interaction.Events;
using Content.Shared._RMC14.Marines.Skills.Pamphlets;
using Content.Shared._RMC14.Rangefinder.Spotting;
using Content.Shared._RMC14.Stealth;
using Content.Shared.Foldable;
using Content.Shared.Actions.Components;
using Content.Shared.Actions.Events;
using Content.Shared.Inventory;
using Content.Shared.Inventory.Events;
using Content.Shared.Item.ItemToggle.Components;
using Content.Shared.Popups;
using Content.Shared.Tools.Components;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Wieldable;

namespace Content.Shared._RMCPvE;

public sealed partial class PveEquipmentSystem : EntitySystem
{
    [Dependency] private readonly SharedPopupSystem _popup = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<RMCPassiveStealthComponent, FoldAttemptEvent>(OnTarp);
        SubscribeLocalEvent<PveClassComponent, UseAttemptEvent>(OnUse);
        SubscribeLocalEvent<ActionComponent, ActionAttemptEvent>(OnAction);
        SubscribeLocalEvent<PveClassComponent, WieldAttemptEvent>(OnWield);
        SubscribeLocalEvent<PveClassComponent, ShotAttemptedEvent>(OnShoot);
        SubscribeLocalEvent<Content.Shared.Weapons.Ranged.Components.GunComponent, ShotAttemptedEvent>(OnGunShoot);
        SubscribeLocalEvent<PveClassComponent, IsEquippingTargetAttemptEvent>(OnEquip);
        SubscribeLocalEvent<ItemToggleComponent, ItemToggleActivateAttemptEvent>(OnActivate);
        SubscribeLocalEvent<ToolComponent, ToolUseAttemptEvent>(OnTool);
    }

    private bool Denied(Entity<PveClassComponent> user, EntityUid item, bool firing = false)
    {
        if (MetaData(item).EntityPrototype is not { } prototype ||
            PveClassEquipment.RequiredTraining(prototype.ID) is not { } required)
            return false;

        if (user.Comp.Training.Class == PveClass.Rifleman)
        {
            if (prototype.ID is "CMArmorM45" or "CMArmorHelmetM45" or "CMBackpackSniper" or "CMGlassesM42ScoutSight" &&
                HasComp<SpotterWhitelistComponent>(user))
                return false;
            if (prototype.ID is "RMCArmorM3TDemo" or "RMCArmorHelmetM3TDemo" or "RMCSatchelDemoSpec" or
                "RMCRocket84mm" or "RMCRocket84mmAntiArmor" or "RMCRocket84mmWhitePhosphorus" &&
                TryComp(user, out UsedSkillPamphletComponent? course) && course.JobTitle == "rmc-job-name-loader")
                return false;
        }

        if (!PveClassEquipment.Qualifies(user.Comp.Training, prototype.ID, required))
        {
            var name = required.Name;
            _popup.PopupClient(Loc.GetString("rmc-pve-class-required", ("class", name)), user.Owner, user.Owner);
            return true;
        }

        var fieldOnly = firing
            ? required.Specialization is PveSpecialization.Grenadier or PveSpecialization.Demolitionist or PveSpecialization.Pyro
            : prototype.ID == "CMFoldingBarricade";
        if (!fieldOnly || !HasComp<PveHubMapComponent>(Transform(user).MapUid))
            return false;

        _popup.PopupClient(Loc.GetString("rmc-pve-field-only"), user.Owner, user.Owner);
        return true;
    }

    private void OnTarp(Entity<RMCPassiveStealthComponent> item, ref FoldAttemptEvent args)
    {
        if (HasComp<PveHubMapComponent>(Transform(item).MapUid) && args.Comp.IsFolded &&
            MetaData(item).EntityPrototype?.ID == "RMCThermalTarpFolded")
            args.Cancelled = true;
    }

    private void OnUse(Entity<PveClassComponent> user, ref UseAttemptEvent args)
    {
        if (Denied(user, args.Used))
            args.Cancel();
    }

    private void OnWield(Entity<PveClassComponent> user, ref WieldAttemptEvent args)
    {
        if (Denied(user, args.Wielded))
            args.Cancelled = true;
    }

    // The gun receives this event before the shooter, including for a selected underbarrel weapon.
    private void OnGunShoot(Entity<Content.Shared.Weapons.Ranged.Components.GunComponent> gun, ref ShotAttemptedEvent args)
    {
        if ((!HasComp<RMCFlamerAmmoProviderComponent>(gun) && !HasComp<RMCFlamerNozzleComponent>(gun) &&
             MetaData(gun).EntityPrototype?.ID != "RMCAttachmentU1GrenadeLauncher") ||
            !HasComp<PveHubMapComponent>(Transform(args.User).MapUid))
            return;

        args.Cancel();
        _popup.PopupClient(Loc.GetString("rmc-pve-field-only"), args.User, args.User);
    }

    private void OnShoot(Entity<PveClassComponent> user, ref ShotAttemptedEvent args)
    {
        if (Denied(user, args.Used.Owner, firing: true))
            args.Cancel();
    }

    private void OnEquip(Entity<PveClassComponent> user, ref IsEquippingTargetAttemptEvent args)
    {
        if (!args.SlotFlags.HasFlag(SlotFlags.POCKET) && Denied(user, args.Equipment))
            args.Cancel();
    }

    private void OnAction(Entity<ActionComponent> action, ref ActionAttemptEvent args)
    {
        if (TryComp(args.User, out PveClassComponent? role) && Transform(action).ParentUid is { Valid: true } item &&
            Denied((args.User, role), item))
            args.Cancelled = true;
    }

    private void OnActivate(Entity<ItemToggleComponent> item, ref ItemToggleActivateAttemptEvent args)
    {
        if (args.User is { } user && TryComp(user, out PveClassComponent? role) && Denied((user, role), item.Owner))
            args.Cancelled = true;
    }

    private void OnTool(EntityUid item, ToolComponent component, ToolUseAttemptEvent args)
    {
        if (TryComp(args.User, out PveClassComponent? role) && Denied((args.User, role), item))
            args.Cancel();
    }
}
