using System.Linq;
using Content.Server.Administration;
using Content.Server.Administration.Logs;
using Content.Server.Administration.Managers;
using Content.Server.GameTicking;
using Content.Shared.Administration;
using Content.Shared.Database;
using Content.Shared._RMCPvE;
using Robust.Shared.Console;

namespace Content.Server._RMCPvE;

[AdminCommand(AdminFlags.Fun)]
public sealed class PveOrderCommand : IConsoleCommand
{
    public string Command => "pveorder";
    public string Description => Loc.GetString("pve-order-desc");
    public string Help => "pveorder list | open <id> | close <id>";

    public void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (shell.Player is { } player && !IoCManager.Resolve<IAdminManager>().HasAdminFlag(player, AdminFlags.Fun))
        {
            shell.WriteError(Loc.GetString("pve-order-denied"));
            return;
        }
        var raids = IoCManager.Resolve<IEntityManager>().System<PveRaidSystem>();
        if (args is ["list"])
        {
            foreach (var line in raids.DispatchList())
                shell.WriteLine(line);
            return;
        }
        if (args is not ["open" or "close", var id] || !raids.SetDispatch(id, args[0] == "open"))
        {
            shell.WriteError(Loc.GetString("pve-order-invalid") + " " + Help);
            return;
        }
        IoCManager.Resolve<IAdminLogManager>().Add(LogType.AdminCommands, LogImpact.Medium,
            $"{shell.Player?.Name ?? "console"} pveorder {args[0]} {id}");
        shell.WriteLine($"{args[0]}: {id}");
    }
}

public sealed partial class PveRaidSystem
{
    private readonly HashSet<string> _dispatches = new();
    private bool Published(PveQuestPrototype quest) => !quest.DispatchOnly || _dispatches.Contains(quest.ID);

    internal IEnumerable<string> DispatchList() => _quests.Where(q => q.DispatchOnly).Select(q =>
        $"{q.ID} · {Loc.GetString(q.Name)} · ${q.Reward} · {(Published(q) ? "open" : "closed")}");

    internal bool SetDispatch(string id, bool open)
    {
        if (_ticker.RunLevel != GameRunLevel.InRound || _ticker.CurrentPreset?.ID != "RMCPvE" ||
            _quests.FirstOrDefault(q => q.DispatchOnly && q.ID == id) is not { } quest ||
            !(open ? _dispatches.Add(id) : _dispatches.Remove(id)))
            return false;

        // A launched sortie keeps its original contract and payout through extraction.
        if (!open)
        {
            foreach (var squad in _squads.Values.Distinct().Where(s => !s.Deployed && s.Quest.ID == id))
            {
                squad.Quest = QuickQuest;
                squad.Ready.Clear();
                Status(squad);
            }
        }
        var text = Loc.GetString(open ? "pve-order-open" : "pve-order-close", ("name", Loc.GetString(quest.Name)));
        foreach (var session in _players.Sessions)
        {
            if (session.AttachedEntity is { } uid && HasComp<PveHubMapComponent>(Transform(uid).MapUid))
                _chat.DispatchServerMessage(session, text);
        }
        return true;
    }
}
