using System;
using Content.Server.Power.Components;
using Content.Server.Power.EntitySystems;
using Content.Server.PowerCell;
using Content.Shared._RMCPvE;
using Content.Shared.Interaction;
using Content.Shared.Medical;
using Content.Shared.Popups;

namespace Content.Server._RMCPvE;

public sealed partial class PveFuelSystem : EntitySystem
{
    [Dependency] private readonly PowerCellSystem _cells = default!;
    [Dependency] private readonly BatterySystem _batteries = default!;
    [Dependency] private readonly SharedPopupSystem _popup = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<DefibrillatorComponent, InteractUsingEvent>(OnCharge);
    }

    private void OnCharge(Entity<DefibrillatorComponent> defib, ref InteractUsingEvent args)
    {
        if (args.Handled || MetaData(args.Used).EntityPrototype?.ID != "PveDefibPack" ||
            MetaData(defib).EntityPrototype?.ID != "CMDefibrillator")
            return;

        args.Handled = true;
        if (!TryComp(args.User, out PveClassComponent? role) || role.Training.Class != PveClass.Corpsman)
        {
            _popup.PopupEntity(Loc.GetString("rmc-pve-class-required", ("class", Loc.GetString("rmc-pve-class-Corpsman"))), defib, args.User);
            return;
        }

        if (!_cells.TryGetBatteryFromSlot(defib, out var cell, out var battery) ||
            !TryComp(args.Used, out BatteryComponent? pack))
            return;

        var amount = Math.Min(pack.CurrentCharge, battery.MaxCharge - battery.CurrentCharge);
        if (amount <= 0)
        {
            _popup.PopupEntity(Loc.GetString(pack.CurrentCharge <= 0 ? "rmc-pve-pack-empty" : "rmc-pve-defib-full"), defib, args.User);
            return;
        }

        if (!_batteries.TryUseCharge(args.Used, amount, pack))
            return;

        _batteries.SetCharge(cell.Value, battery.CurrentCharge + amount, battery);
        _popup.PopupEntity(Loc.GetString("rmc-pve-defib-charged", ("charge", battery.CurrentCharge), ("left", pack.CurrentCharge)), defib, args.User);
    }
}
