using Content.Shared.Administration;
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
            ["drop"] => raids.TryDeploy(marine, out _),
            ["call"] => raids.TryCall(marine),
            ["return"] => raids.TryReturn(marine),
            ["lobby"] => raids.TryLobby(shell.Player),
            _ => raids.SquadOrder(marine, args),
        };
        if (!success)
            shell.WriteError(Loc.GetString("cmd-pveraid-failed"));
    }
}
