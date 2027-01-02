using Content.Shared.Administration;
using Content.Shared._RMCPvE;
using Robust.Shared.Console;

namespace Content.Server._RMCPvE;

[AnyCommand]
public sealed class PveRaidCommand : IConsoleCommand
{
    public string Command => "pveraid";
    public string Description => Loc.GetString("cmd-pveraid-desc");
    public string Help => Loc.GetString("cmd-pveraid-help");

    public void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (shell.Player?.AttachedEntity is not { } marine || args.Length == 0)
        {
            shell.WriteError(Help);
            return;
        }

        var raids = IoCManager.Resolve<IEntityManager>().System<PveRaidSystem>();
        var success = args switch
        {
            ["drop"] => raids.RequestFlight(marine, PveService.Launch),
            ["call"] => raids.RequestFlight(marine, PveService.Call),
            ["return"] => raids.RequestFlight(marine, PveService.Return),
            ["lobby"] => raids.TryLobby(shell.Player),
            _ => raids.SquadOrder(marine, args),
        };
        if (!success)
            shell.WriteError(Loc.GetString("cmd-pveraid-failed"));
    }
}
