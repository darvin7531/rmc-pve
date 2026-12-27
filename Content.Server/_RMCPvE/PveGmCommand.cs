using System.Linq;
using Content.Server.Administration;
using Content.Server.Administration.Logs;
using Content.Server.Administration.Managers;
using Content.Shared.Administration;
using Content.Shared.Database;
using Robust.Shared.Console;

namespace Content.Server._RMCPvE;

[AdminCommand(AdminFlags.Fun)]
public sealed partial class PveGmCommand : IConsoleCommand
{
    [Dependency] private readonly IAdminManager _admins = default!;
    [Dependency] private readonly IAdminLogManager _log = default!;
    [Dependency] private readonly IEntityManager _entities = default!;

    public string Command => "pvegm";
    public string Description => Loc.GetString("cmd-pvegm-desc");
    public string Help => Loc.GetString("cmd-pvegm-help");

    public void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (shell.Player is { } player && !_admins.HasAdminFlag(player, AdminFlags.Fun))
        {
            shell.WriteError(Loc.GetString("pve-order-denied"));
            return;
        }

        var raids = _entities.System<PveRaidSystem>();
        if (args is ["list"])
        {
            shell.WriteLine(raids.GmList());
            return;
        }
        if (args is not (["add" or "revoke", _, _] or ["say", _, _, ..]))
        {
            shell.WriteError(Help);
            return;
        }

        var value = string.Join(' ', args.Skip(2)).Trim();
        if (value.Length is 0 or > 240 || value.Any(char.IsControl))
        {
            shell.WriteError("Нужна одна строка до 240 символов.");
            return;
        }
        if (!raids.GmOrder(args[1], args[0], value, out var result))
        {
            shell.WriteLine(result);
            return;
        }

        var source = shell.Player is { } admin ? $"{admin.Name} ({admin.UserId})" : "server";
        _log.Add(LogType.AdminCommands, LogImpact.Medium, $"{source} pvegm {args[0]} {args[1]} {value}");
        shell.WriteLine(result);
    }
}