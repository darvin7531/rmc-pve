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
        if (shell.Player?.AttachedEntity is not { } marine || args.Length != 1)
        {
            shell.WriteError(Help);
            return;
        }

        var raids = IoCManager.Resolve<IEntityManager>().System<PveRaidSystem>();
        var success = args[0] switch
        {
            "drop" => raids.TryDeploy(marine, out _),
            "call" => raids.TryCall(marine),
            "return" => raids.TryReturn(marine),
            _ => false,
        };
        if (!success)
            shell.WriteError(Loc.GetString("cmd-pveraid-failed"));
        else if (args[0] == "call")
            shell.WriteLine(Loc.GetString("cmd-pveraid-board"));
        else if (args[0] == "return")
            shell.WriteLine(Loc.GetString("cmd-pveraid-flight"));
    }
}
