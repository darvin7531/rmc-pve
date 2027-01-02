using Content.Shared._RMCPvE;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Server._RMCPvE;

public sealed partial class PveRaidSystem
{
    // Leave a simulation tick between queued map loads so combat can catch up.
    private sealed record Flight(EntityUid Pilot, EntityUid Map, PveService Service, EntityUid? Terminal);
    private readonly List<Flight> _flights = new();
    private GameTick? _lastFlight;

    private bool CanDispatch(PveService service) => _lastFlight is not { } last ||
        (_timing.CurTick != last && (service != PveService.Launch || _timing.CurTick != last + 1));

    internal bool RequestFlight(EntityUid pilot, PveService service, EntityUid? terminal = null)
    {
        if (!CanTravel(pilot) || Transform(pilot).MapUid is not { } map ||
            _flights.Exists(f => f.Pilot == pilot || service != PveService.Launch && f.Map == map))
            return false;

        var flight = new Flight(pilot, map, service, terminal);
        if (_flights.Count == 0 && CanDispatch(service))
            return Fly(flight);

        if (!Fly(flight, checkOnly: true))
            return false;
        _flights.Add(flight);
        Notify([pilot], Loc.GetString("cmd-pveraid-queued", ("position", _flights.Count)));
        return true;
    }

    private void ProcessFlight()
    {
        if (_flights.Count == 0 || !CanDispatch(_flights[0].Service))
            return;

        var flight = _flights[0];
        _flights.RemoveAt(0);
        if (!Fly(flight) && HasComp<ActorComponent>(flight.Pilot))
            Notify([flight.Pilot], Loc.GetString("cmd-pveraid-failed"));
    }

    private bool Fly(Flight flight, bool checkOnly = false)
    {
        var pilot = flight.Pilot;
        if (TerminatingOrDeleted(pilot) || !CanTravel(pilot) || Transform(pilot).MapUid != flight.Map ||
            flight.Terminal is { } panel && (!TryComp(panel, out PveTerminalComponent? terminal) ||
                terminal.Service != flight.Service || !_blocker.CanInteract(pilot, panel) ||
                !_interaction.InRangeUnobstructed(pilot, panel)))
            return false;

        var accepted = flight.Service switch
        {
            PveService.Launch => TryDeploy(pilot, out _, checkOnly),
            PveService.Call => TryCall(pilot, checkOnly),
            PveService.Return => TryReturn(pilot, checkOnly),
            _ => false,
        };
        if (accepted && !checkOnly)
            _lastFlight = _timing.CurTick;
        return accepted;
    }

    private void CancelLaunch(EntityUid leader)
    {
        if (_flights.Count != 0 && _flights.RemoveAll(f => f.Service == PveService.Launch && f.Pilot == leader) > 0 &&
            !TerminatingOrDeleted(leader) && HasComp<ActorComponent>(leader))
            Notify([leader], Loc.GetString("cmd-pveraid-cancelled"));
    }
}
