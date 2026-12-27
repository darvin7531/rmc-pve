using Content.Shared._RMC14.Weapons.Ranged.Chamber;
using Content.Shared.Popups;
using Content.Shared.Weapons.Ranged;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.Containers;

namespace Content.Shared._RMCPvE;

public sealed partial class PveOrdnanceSystem : EntitySystem
{
    [Dependency] private readonly SharedContainerSystem _containers = default!;
    [Dependency] private readonly SharedPopupSystem _popup = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<MagazineAmmoProviderComponent, ShotAttemptedEvent>(OnMagazineShot);
        SubscribeLocalEvent<BallisticAmmoProviderComponent, ShotAttemptedEvent>(OnTubeShot);
    }

    private void OnMagazineShot(Entity<MagazineAmmoProviderComponent> gun, ref ShotAttemptedEvent args)
    {
        if (args.Cancelled || !HasComp<PveHubMapComponent>(Transform(args.User).MapUid))
            return;

        // Unloading the magazine can leave a live round in the chamber.
        if (TryComp(gun, out RMCGunChamberComponent? chamber) && chamber.Enabled &&
            _containers.TryGetContainer(gun, chamber.ContainerId, out var slot) && slot.ContainedEntities is [var round] &&
            FieldOnly(MetaData(round).EntityPrototype?.ID))
        {
            Block(ref args);
            return;
        }

        if (_containers.TryGetContainer(gun, SharedGunSystem.MagazineSlot, out var magazine) &&
            magazine.ContainedEntities is [var mag] && TryComp(mag, out BallisticAmmoProviderComponent? feed) && UnsafeFeed(feed))
            Block(ref args);
    }

    private void OnTubeShot(Entity<BallisticAmmoProviderComponent> gun, ref ShotAttemptedEvent args)
    {
        if (args.Cancelled)
            return;

        var id = MetaData(gun).EntityPrototype?.ID;
        if (id == "RMCAttachmentU1GrenadeLauncher")
        {
            // A loaded attachment can change hands without the new shooter handling its ammunition.
            if (TryComp(args.User, out PveClassComponent? role) && gun.Comp.Entities.Count > 0 &&
                MetaData(gun.Comp.Entities[^1]).EntityPrototype is { } round && PveClassEquipment.RequiredTraining(round.ID) is { } required &&
                !PveClassEquipment.Qualifies(role.Training, round.ID, required))
            {
                args.Cancel();
                _popup.PopupClient(Loc.GetString("rmc-pve-class-required", ("class", required.Name)), args.User, args.User);
            }
            return;
        }

        if (HasComp<PveHubMapComponent>(Transform(args.User).MapUid) &&
            (id is "WeaponLauncherM83" or "RMCWeaponLauncherM5ATL" || UnsafeFeed(gun.Comp)))
            Block(ref args);
    }

    private bool UnsafeFeed(BallisticAmmoProviderComponent feed)
    {
        if (feed.UnspawnedCount > 0 && FieldOnly(feed.Proto?.Id))
            return true;
        foreach (var round in feed.Entities)
        {
            if (FieldOnly(MetaData(round).EntityPrototype?.ID))
                return true;
        }
        return false;
    }

    private static bool FieldOnly(string? id) => id is
        "RMCCartridgeSniper10x99mmAntiMateriel" or "CMCartridgeSniper10x28mmIncendiary" or "CMCartridgeSniper10x28mmFlak" or
        "RMCCartridgeRifleM4SPRA19Incendiary" or "RMCCartridgeRifleM4SPRA19Impact" or
        "RMCCartridgeRifle10x24mmIncendiary" or "RMCCartridge10x20mmIncendiary" or
        "RMCCartridgeRifle10x24mmWP" or "RMCCartridge10x20mmWP" or
        "CMShellShotgunIncendiary" or "CMShellShotgunIncendiaryBuckshot";

    private void Block(ref ShotAttemptedEvent args)
    {
        args.Cancel();
        _popup.PopupClient(Loc.GetString("rmc-pve-field-only"), args.User, args.User);
    }
}
