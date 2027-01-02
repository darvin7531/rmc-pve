using System.Linq;
using Content.Server.Chat.Managers;
using Content.Shared._RMC14.Marines.Orders;
using Content.Shared._RMC14.Marines.Skills;
using Content.Shared._RMC14.Marines.Squads;
using Content.Shared._RMC14.Tracker.SquadLeader;
using Content.Shared._RMCPvE;
using Content.Shared.GameTicking;
using Content.Shared.Mobs;
using Content.Shared.Stacks;
using Robust.Server.Player;
using Robust.Shared.Containers;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;

namespace Content.Server._RMCPvE;

public sealed partial class PveRaidSystem
{
    [Dependency] private readonly IPlayerManager _players = default!;
    [Dependency] private readonly IChatManager _chat = default!;
    [Dependency] private readonly SkillsSystem _skills = default!;
    [Dependency] private readonly SquadLeaderTrackerSystem _trackers = default!;
    private static readonly EntProtoId<SkillDefinitionComponent> Leadership = "RMCSkillLeadership";

    // The small test grid remains available to integration fixtures only.
    internal bool TrainingEnabled;

    internal sealed class Squad(EntityUid leader, PveQuestPrototype quest)
    {
        public bool Deployed;
        public PveQuestPrototype Quest = quest;
        public readonly List<EntityUid> Members = [leader];
        public readonly HashSet<EntityUid> Invitations = new();
        public readonly HashSet<EntityUid> Ready = new();
    }

    private readonly Dictionary<EntityUid, Squad> _squads = new();

    private void ClearParty(EntityUid member)
    {
        if (TerminatingOrDeleted(member) || !TryComp(member, out PvePartyComponent? party))
            return;

        if (party.Leader == member)
        {
            _skills.SetSkill(member, Leadership, 0);
            RemComp<SquadLeaderComponent>(member);
            if (TryComp(member, out MarineOrdersComponent? orders))
            {
                RemComp<MarineOrdersComponent>(member);
                // Removing orders detaches the actions, but they still live in the marine's container.
                QueueDel(orders.MoveActionEntity);
                QueueDel(orders.HoldActionEntity);
                QueueDel(orders.FocusActionEntity);
            }
        }
        RemComp<FocusOrderComponent>(member);
        RemComp<MoveOrderComponent>(member);
        RemComp<HoldOrderComponent>(member);
        _ui.CloseUi(member, SquadLeaderTrackerUI.Key);
        RemComp<SquadLeaderTrackerComponent>(member);
        RemComp<PvePartyComponent>(member);
    }

    private void SyncParty(Squad squad)
    {
        if (squad.Members.Count == 0)
            return;

        var leader = squad.Members[0];
        if (squad.Members.Count == 1)
        {
            ClearParty(leader);
            return;
        }

        foreach (var member in squad.Members)
        {
            var party = EnsureComp<PvePartyComponent>(member);
            party.Leader = leader;
            Dirty(member, party);
        }
        if (!EnsureComp<SquadLeaderComponent>(leader, out _))
            _skills.SetSkill(leader, Leadership, 1);
        EnsureComp<MarineOrdersComponent>(leader);
        _trackers.TrackParty(squad.Members);
    }

    // Accounts is the extraction manifest. Returning to a body never displaces its successor.
    private void RefreshParty(EntityUid map, PveRaidMapComponent raid)
    {
        if (raid.Squad is not { } squad)
            return;

        var changed = false;
        foreach (var (member, account) in raid.Accounts)
        {
            var present = TryComp(member, out ActorComponent? actor) && actor.PlayerSession.UserId == account &&
                !TerminatingOrDeleted(member) && !_mobs.IsDead(member) && InSector(map, member);
            if (present && _squads.TryAdd(member, squad))
            {
                squad.Members.Add(member);
                changed = true;
            }
            else if (!present && squad.Members.Remove(member))
            {
                _squads.Remove(member);
                ClearParty(member);
                changed = true;
            }
        }
        if (changed)
            SyncParty(squad);
    }

    private void Debrief(PveRaidMapComponent raid)
    {
        RefreshParty(Transform(raid.Home.EntityId).MapUid!.Value, raid);
        var squad = raid.Squad!;
        raid.Squad = null;
        if (squad.Members.Count == 0)
            return;

        squad.Deployed = false;
        squad.Quest = !Published(raid.Quest) || raid.Payout > 0 && !raid.Quest.Repeatable ? QuickQuest : raid.Quest;

        var title = Loc.GetString(raid.Quest.Name);
        foreach (var member in squad.Members)
        {
            var account = raid.Accounts[member].UserId;
            var pay = PayoutFor(raid, account, raid.Payout);
            var outcome = raid.Objectives.Count == 0 ? Loc.GetString("cmd-pveraid-free") :
                pay > 0 ? Loc.GetString(raid.Mentors.Contains(account) ? "pve-mentor-paid" : "pve-quest-paid",
                    ("quest", title), ("pay", $"${pay}")) : Loc.GetString("pve-quest-failed", ("quest", title));
            Notify([member], Loc.GetString("cmd-pveraid-report", ("count", squad.Members.Count),
                ("total", raid.Accounts.Count), ("leader", Username(squad.Members[0])), ("result", outcome)));
        }
    }

    private void InitializeSquads()
    {
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ =>
        {
            _flights.Clear();
            _lastFlight = null;
            _squads.Clear();
            _dispatches.Clear();
        });
        SubscribeLocalEvent<PlayerDetachedEvent>(ev => Leave(ev.Entity));
        SubscribeLocalEvent<PveClassComponent, MobStateChangedEvent>(OnMarineState);
        SubscribeLocalEvent<PveClassComponent, EntityTerminatingEvent>(OnMarineTerminating);
        SubscribeLocalEvent<EntInsertedIntoContainerMessage>(ev => GearChanged(ev.Container.Owner));
        SubscribeLocalEvent<EntRemovedFromContainerMessage>(ev => GearChanged(ev.Container.Owner));
        SubscribeLocalEvent<StackComponent, StackCountChangedEvent>((uid, _, _) => GearChanged(uid));
    }

    private void OnMarineState(Entity<PveClassComponent> marine, ref MobStateChangedEvent args)
    {
        if (args.NewMobState == MobState.Dead)
        {
            DropTag(marine);
            Leave(marine);
        }
    }

    private void OnMarineTerminating(Entity<PveClassComponent> marine, ref EntityTerminatingEvent args) => Leave(marine);

    private void GearChanged(EntityUid uid)
    {
        if (_squads.Count == 0)
            return;

        while (_containers.TryGetContainingContainer(uid, out var container))
            uid = container.Owner;

        if (_squads.TryGetValue(uid, out var squad) && !squad.Deployed && squad.Ready.Remove(uid))
        {
            CancelLaunch(squad.Members[0]);
            Status(squad);
        }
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
        if (squad.Quest.MentorReward > 0 && Locked(squad.Quest, squad.Members) is { } reason)
            plan += $" · {reason}";
        Notify(squad.Members, Loc.GetString("cmd-pveraid-roster", ("members", string.Join(", ", names)), ("plan", plan)));
    }

    private bool Leave(EntityUid uid)
    {
        if (_flights.Count > 0)
            _flights.RemoveAll(f => f.Pilot == uid);
        if (!_squads.Remove(uid, out var squad))
            return false;

        CancelLaunch(squad.Members[0]);
        squad.Members.Remove(uid);
        squad.Ready.Clear();
        squad.Invitations.Clear();
        ClearParty(uid);
        SyncParty(squad);
        if (!squad.Deployed && squad.Members.Count > 0)
            Status(squad);
        return true;
    }

    public bool SquadOrder(EntityUid uid, string[] args)
    {
        _squads.TryGetValue(uid, out var squad);
        if (squad is { Deployed: true })
            return false;

        if (args is ["leave"])
            return Leave(uid);

        if (!CanTravel(uid) || !HasComp<PveHubMapComponent>(Transform(uid).MapUid))
            return false;

        switch (args)
        {
            case ["contract", var id] when squad == null || squad.Members[0] == uid:
                if (!_catalog.TryIndex<PveQuestPrototype>(id, out var quest) || !CanAccept(quest, squad?.Members ?? [uid]))
                    return false;
                squad ??= _squads[uid] = new Squad(uid, quest);
                CancelLaunch(uid);
                squad.Quest = quest;
                squad.Ready.Clear();
                break;
            case ["invite", var name]:
                if (!_players.TryGetSessionByUsername(name, out var guest) || guest.AttachedEntity is not { } target ||
                    target == uid || _squads.ContainsKey(target) || !CanTravel(target) ||
                    squad != null && !CanJoin(squad, target) ||
                    Transform(target).MapUid != Transform(uid).MapUid ||
                    squad != null && (squad.Members[0] != uid || squad.Members.Count >= 4))
                    return false;

                squad ??= _squads[uid] = new Squad(uid, QuickQuest);
                CancelLaunch(uid);
                squad.Invitations.Add(target);
                _chat.DispatchServerMessage(guest, IsMentor(squad.Quest, guest.UserId.UserId)
                    ? Loc.GetString("pve-mentor-invite", ("leader", Username(uid)), ("quest", Loc.GetString(squad.Quest.Name)),
                        ("pay", $"${squad.Quest.MentorReward}"))
                    : Loc.GetString("cmd-pveraid-invited", ("leader", Username(uid))));
                break;
            case ["join", var leader] when squad == null:
                if (!_players.TryGetSessionByUsername(leader, out var host) || host.AttachedEntity is not { } owner ||
                    !_squads.TryGetValue(owner, out squad) || squad.Members[0] != owner || squad.Members.Count >= 4 ||
                    Transform(owner).MapUid != Transform(uid).MapUid || !CanJoin(squad, uid) ||
                    !squad.Invitations.Remove(uid))
                    return false;

                CancelLaunch(uid);
                CancelLaunch(owner);
                _squads.Add(uid, squad);
                squad.Members.Add(uid);
                squad.Ready.Clear();
                SyncParty(squad);
                break;
            case ["ready"] when squad != null:
                squad.Ready.Add(uid);
                break;
            case ["unready"] when squad != null:
                CancelLaunch(squad.Members[0]);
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
