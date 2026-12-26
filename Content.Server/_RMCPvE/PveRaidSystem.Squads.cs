using System.Linq;
using Content.Server.Chat.Managers;
using Content.Shared._RMCPvE;
using Content.Shared.GameTicking;
using Content.Shared.Stacks;
using Robust.Server.Player;
using Robust.Shared.Containers;
using Robust.Shared.Player;

namespace Content.Server._RMCPvE;

public sealed partial class PveRaidSystem
{
    [Dependency] private readonly IPlayerManager _players = default!;
    [Dependency] private readonly IChatManager _chat = default!;

    // The small test grid remains available to integration fixtures only.
    internal bool TrainingEnabled;

    private sealed class Squad(EntityUid leader, PveQuestPrototype quest)
    {
        public PveQuestPrototype Quest = quest;
        public readonly List<EntityUid> Members = [leader];
        public readonly HashSet<EntityUid> Invitations = new();
        public readonly HashSet<EntityUid> Ready = new();
    }

    private readonly Dictionary<EntityUid, Squad> _squads = new();

    private void Debrief(PveRaidMapComponent raid)
    {
        Squad? squad = null;
        foreach (var (member, account) in raid.Accounts)
        {
            if (!TryComp(member, out ActorComponent? actor) || actor.PlayerSession.UserId != account ||
                Transform(member).MapUid != Transform(raid.Home.EntityId).MapUid || _mobs.IsDead(member) ||
                _squads.ContainsKey(member))
                continue;

            if (squad == null)
                squad = new Squad(member, raid.Payout > 0 && !raid.Quest.Repeatable ? QuickQuest : raid.Quest);
            else
                squad.Members.Add(member);
            _squads.Add(member, squad);
        }
        if (squad == null)
            return;

        var outcome = raid.Objectives.Count == 0 ? Loc.GetString("cmd-pveraid-free") :
            raid.Payout > 0 ? Loc.GetString("pve-quest-paid", ("quest", Loc.GetString(raid.Quest.Name)), ("pay", $"${raid.Payout}")) :
            Loc.GetString("pve-quest-failed", ("quest", Loc.GetString(raid.Quest.Name)));
        Notify(squad.Members, Loc.GetString("cmd-pveraid-report", ("count", squad.Members.Count),
            ("total", raid.Accounts.Count), ("leader", Username(squad.Members[0])), ("result", outcome)));
    }

    private void InitializeSquads()
    {
        SubscribeLocalEvent<PlayerSpawnCompleteEvent>(ev =>
        {
            if (HasComp<PveHubMapComponent>(Transform(ev.Mob).MapUid))
                _chat.DispatchServerMessage(ev.Player, Loc.GetString("rmc-pve-waypoint"));
        });
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ => _squads.Clear());
        SubscribeLocalEvent<PlayerDetachedEvent>(ev => Leave(ev.Entity));
        SubscribeLocalEvent<EntInsertedIntoContainerMessage>(ev => GearChanged(ev.Container.Owner));
        SubscribeLocalEvent<EntRemovedFromContainerMessage>(ev => GearChanged(ev.Container.Owner));
        SubscribeLocalEvent<StackComponent, StackCountChangedEvent>((uid, _, _) => GearChanged(uid));
    }

    private void GearChanged(EntityUid uid)
    {
        if (_squads.Count == 0)
            return;

        while (_containers.TryGetContainingContainer(uid, out var container))
            uid = container.Owner;

        if (_squads.TryGetValue(uid, out var squad) && squad.Ready.Remove(uid))
            Status(squad);
    }

    private void Notify(IEnumerable<EntityUid> members, string message)
    {
        foreach (var member in members)
        {
            if (TryComp(member, out ActorComponent? actor))
                _chat.DispatchServerMessage(actor.PlayerSession, message);
        }
    }

    private string Username(EntityUid uid) => Comp<ActorComponent>(uid).PlayerSession.Name;

    private void Status(Squad squad)
    {
        var names = squad.Members.Select(uid => squad.Ready.Contains(uid) ? $"✓ {Username(uid)}" : Username(uid));
        var plan = Loc.GetString(squad.Quest.Title);
        Notify(squad.Members, Loc.GetString("cmd-pveraid-roster", ("members", string.Join(", ", names)), ("plan", plan)));
    }

    private bool Leave(EntityUid uid)
    {
        if (!_squads.Remove(uid, out var squad))
            return false;

        squad.Members.Remove(uid);
        squad.Ready.Clear();
        squad.Invitations.Clear();
        if (squad.Members.Count > 0)
            Status(squad);
        return true;
    }

    public bool SquadOrder(EntityUid uid, string[] args)
    {
        if (args is ["leave"])
            return Leave(uid);

        if (!CanTravel(uid) || !HasComp<PveHubMapComponent>(Transform(uid).MapUid))
            return false;

        _squads.TryGetValue(uid, out var squad);
        switch (args)
        {
            case ["contract", var id] when squad == null || squad.Members[0] == uid:
                if (!_catalog.TryIndex<PveQuestPrototype>(id, out var quest) || !CanAccept(quest, squad?.Members ?? [uid]))
                    return false;
                squad ??= _squads[uid] = new Squad(uid, quest);
                squad.Quest = quest;
                squad.Ready.Clear();
                break;
            case ["invite", var name]:
                if (!_players.TryGetSessionByUsername(name, out var guest) || guest.AttachedEntity is not { } target ||
                    target == uid || _squads.ContainsKey(target) || !CanTravel(target) ||
                    squad != null && !CanAccept(squad.Quest, [target]) ||
                    Transform(target).MapUid != Transform(uid).MapUid ||
                    squad != null && (squad.Members[0] != uid || squad.Members.Count >= 4))
                    return false;

                squad ??= _squads[uid] = new Squad(uid, QuickQuest);
                squad.Invitations.Add(target);
                _chat.DispatchServerMessage(guest, Loc.GetString("cmd-pveraid-invited", ("leader", Username(uid))));
                break;
            case ["join", var leader] when squad == null:
                if (!_players.TryGetSessionByUsername(leader, out var host) || host.AttachedEntity is not { } owner ||
                    !_squads.TryGetValue(owner, out squad) || squad.Members[0] != owner || squad.Members.Count >= 4 ||
                    Transform(owner).MapUid != Transform(uid).MapUid || !CanAccept(squad.Quest, [uid]) ||
                    !squad.Invitations.Remove(uid))
                    return false;

                _squads.Add(uid, squad);
                squad.Members.Add(uid);
                squad.Ready.Clear();
                break;
            case ["ready"] when squad != null:
                squad.Ready.Add(uid);
                break;
            case ["unready"] when squad != null:
                squad.Ready.Remove(uid);
                break;
            case ["status"] when squad != null:
                break;
            default:
                return false;
        }

        Status(squad);
        return true;
    }
}
