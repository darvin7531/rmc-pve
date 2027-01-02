using System.Linq;
using System.Numerics;
using Robust.Shared.Random;
using Content.Server.Destructible;
using Content.Shared._RMCPvE;
using Content.Shared.Destructible;
using Content.Shared.Item;
using Content.Shared.Mobs;
using Content.Shared.Prototypes;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;

namespace Content.Server._RMCPvE;

public sealed partial class PveRaidMapComponent
{
    // The party can change in flight, and settlement writes receipts before debriefing.
    internal readonly HashSet<Guid> Mentors = new();
}

// Only original entities assigned by the sector loader or the patrol director can score.
public sealed class PveObjectiveProgress(PveObjectivePrototype definition, int bonus)
{
    public readonly PveObjectivePrototype Definition = definition;
    public readonly HashSet<EntityUid> Targets = new();
    public readonly int Bonus = bonus;
    public bool FromGm { get; init; }
    public readonly List<Vector2> Sites = new();
    public readonly List<EntityUid> Items = new();
    public readonly Dictionary<EntityUid, EntityUid> Carriers = new();
    public EntityUid? Tool;
    public TimeSpan? Started;
    public int Waves;
    public int Count;
}

public sealed partial class PveRaidSystem
{
    [Dependency] private readonly IRobustRandom _random = default!;
    private PveQuestPrototype[] _quests = [];
    private PveQuestPrototype QuickQuest => _quests.Single(q => q.QuickStart &&
        q.Scenario == (TrainingEnabled ? PveScenario.Training : PveScenario.Colony));

    private void LoadQuests()
    {
        _quests = _catalog.EnumeratePrototypes<PveQuestPrototype>().OrderBy(q => q.Order)
            .ThenBy(q => q.ID, StringComparer.Ordinal).ToArray();
        var validated = new HashSet<string>();
        var path = new HashSet<string>();
        foreach (var quest in _quests)
            Check(quest);
        foreach (var goal in _catalog.EnumeratePrototypes<PveObjectivePrototype>())
        {
            if (goal.GmBonus != 0 && (goal.GmBonus < 0 || goal.Kind != PveObjectiveKind.Eliminate ||
                goal.Count < 1 || goal.Product != null || goal.Tool != null ||
                PatrolRoutes(PveScenario.Colony, 1).Count(p => p.Caste == goal.Target.Id) < goal.Count ||
                goal.Task is not { } task || !Loc.TryGetString(task, out _) ||
                !Loc.TryGetString(goal.Pending, out _) || !Loc.TryGetString(goal.Done, out _)))
                throw new InvalidOperationException($"Invalid PvE GM objective {goal.ID}");
        }
        foreach (var mode in new[] { PveScenario.Colony, PveScenario.Training })
        {
            if (_quests.Count(q => q.Scenario == mode && q.QuickStart) != 1)
                throw new InvalidOperationException($"Expected one quick start for {mode}");
        }

        void Check(PveQuestPrototype quest)
        {
            if (validated.Contains(quest.ID))
                return;
            if (!path.Add(quest.ID))
                throw new InvalidOperationException($"Cyclic PvE prerequisite at {quest.ID}");
            if (quest.ID.Length == 0 || quest.ID.StartsWith("personal-", StringComparison.OrdinalIgnoreCase) ||
                !quest.ID.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))
                throw new InvalidOperationException($"Invalid PvE quest ID: {quest.ID}");
            if (quest.DispatchOnly && quest.Scenario != PveScenario.Colony)
                throw new InvalidOperationException($"Invalid PvE dispatch: {quest.ID}");
            if (quest.MentorReward < 0 || quest.MentorReward > 0 && (quest.Repeatable || quest.MentorReward >= quest.Reward))
                throw new InvalidOperationException($"Invalid PvE mentor payment for {quest.ID}");
            if (quest.QuickStart && (quest.Scenario == PveScenario.Ambush || !quest.Repeatable || quest.DispatchOnly ||
                quest.Requires.Count != 0 || quest.RequiresAny.Count != 0))
                throw new InvalidOperationException($"Invalid quick start: {quest.ID}");
            if (quest.Objectives.Count == 0 ? quest.Scenario != PveScenario.Training || quest.Reward != 0 : quest.Reward <= 0)
                throw new InvalidOperationException($"Invalid objectives or payment for {quest.ID}");
            if (!Loc.TryGetString(quest.Name, out _) || !Loc.TryGetString(quest.Title, out _) || !Loc.TryGetString(quest.Briefing, out _))
                throw new InvalidOperationException($"Missing PvE quest text: {quest.ID}");
            foreach (var prerequisite in quest.Requires.Concat(quest.RequiresAny))
            {
                var previous = _catalog.Index(prerequisite);
                if (previous.Scenario != quest.Scenario || previous.Objectives.Count == 0)
                    throw new InvalidOperationException($"Unreachable prerequisite {previous.ID} for {quest.ID}");
                Check(previous);
            }
            if (!Loc.TryGetString(quest.Category, out _) || !Loc.TryGetString(quest.Risk, out _) ||
                quest.Bonuses.Values.Any(v => v <= 0) || quest.Bonuses.Values.Sum(v => (long) v) + quest.Reward > int.MaxValue)
                throw new InvalidOperationException($"Invalid PvE offer {quest.ID}");

            var targets = new HashSet<(PveObjectiveKind, string)>();
            var sites = new HashSet<Vector2>();
            foreach (var id in quest.Objectives.Concat(quest.Bonuses.Keys))
            {
                var goal = _catalog.Index(id);
                var target = _catalog.Index(goal.Target);
                var colony = quest.Scenario == PveScenario.Colony;
                var patrol = PatrolRoutes(quest.Scenario, 1).Count(p => p.Caste == target.ID);
                var placed = goal.Kind is PveObjectiveKind.Recover or PveObjectiveKind.Power or PveObjectiveKind.Relay
                    or PveObjectiveKind.Defend or PveObjectiveKind.Deliver;
                var valid = goal.Kind switch
                {
                    PveObjectiveKind.Extract => target.HasComponent<ItemComponent>(EntityManager.ComponentFactory) &&
                        (goal.Position != null ? goal.Count == 1 && goal.Sites.Count == 0 : goal.Sites.Count >= goal.Count),
                    PveObjectiveKind.Destroy => colony && target.HasComponent<DestructibleComponent>(EntityManager.ComponentFactory) &&
                        _placements.Count(p => p.Prototype == target.ID) >= goal.Count,
                    PveObjectiveKind.Eliminate => patrol >= goal.Count,
                    PveObjectiveKind.Sample => colony && patrol > 0 && goal.Count == 1,
                    _ => placed && colony && goal.Sites.Count >= goal.Count &&
                        goal.Sites.All(site => _placements.Contains((target.ID, site))),
                };
                if (!valid || goal.Count < 1 || !targets.Add((goal.Kind, target.ID)) ||
                    goal.Kind != PveObjectiveKind.Extract && (goal.Position != null || !placed && goal.Sites.Count != 0) ||
                    goal.Sites.Any(site => !sites.Add(site)) || goal.Position is { } pos && !sites.Add(pos) ||
                    (goal.Kind is PveObjectiveKind.Sample or PveObjectiveKind.Recover) != goal.Product.HasValue ||
                    goal.Product is { } product && !_catalog.Index(product).HasComponent<ItemComponent>(EntityManager.ComponentFactory) ||
                    goal.Tool is { } tool && !_catalog.Index(tool).HasComponent<ItemComponent>(EntityManager.ComponentFactory) ||
                    goal.Kind == PveObjectiveKind.Deliver && (goal.Tool == null || goal.Count != 1) ||
                    goal.Kind == PveObjectiveKind.Defend && (goal.Seconds < 1 || goal.Count != 1) ||
                    placed && (goal.Action is not { } act || !Loc.TryGetString(act, out _)) ||
                    quest.Bonuses.ContainsKey(id) && goal.Task == null ||
                    goal.Task is { } task && !Loc.TryGetString(task, out _) ||
                    !Loc.TryGetString(goal.Pending, out _) || !Loc.TryGetString(goal.Done, out _))
                    throw new InvalidOperationException($"Invalid or unreachable PvE objective {goal.ID} in {quest.ID}");
            }
            path.Remove(quest.ID);
            validated.Add(quest.ID);
        }
    }

    private string? Locked(PveQuestPrototype quest, IEnumerable<EntityUid> members)
    {
        var firstRun = false;
        foreach (var member in members)
        {
            var owner = Comp<ActorComponent>(member).PlayerSession.UserId.UserId;
            if (!quest.Repeatable && _stash.Completed(owner, quest.ID))
            {
                if (quest.MentorReward == 0)
                    return Loc.GetString("pve-quest-completed");
            }
            else
                firstRun = true;
            if (quest.RequiresAny.Count > 0 && !quest.RequiresAny.Any(p => _stash.Completed(owner, p.Id)))
                return Loc.GetString("pve-quest-required", ("quest", string.Join(" / ",
                    quest.RequiresAny.Select(p => Loc.GetString(_catalog.Index(p).Name)))));
            foreach (var prerequisite in quest.Requires)
            {
                if (!_stash.Completed(owner, prerequisite.Id))
                    return Loc.GetString("pve-quest-required", ("quest", Loc.GetString(_catalog.Index(prerequisite).Name)));
            }
        }
        return firstRun ? null : Loc.GetString("pve-mentor-required");
    }

    private bool CanAccept(PveQuestPrototype quest, IEnumerable<EntityUid> members) =>
        (TrainingEnabled || quest.Scenario == PveScenario.Colony) && Published(quest) && Locked(quest, members) == null;

    private bool CanJoin(Squad squad, EntityUid candidate) =>
        CanAccept(squad.Quest, squad.Members.Append(candidate));

    private bool IsMentor(PveQuestPrototype quest, Guid owner) =>
        quest.MentorReward > 0 && _stash.Completed(owner, quest.ID);

    internal static int PayoutFor(PveRaidMapComponent raid, Guid owner, int reward) =>
        reward > 0 && raid.Mentors.Contains(owner) ? raid.Quest.MentorReward : reward;

    private PveQuestOffer[] Offers(IEnumerable<EntityUid> members, Guid owner) => _quests
        .Where(q => q.Scenario == PveScenario.Colony && Published(q))
        .Select(q =>
        {
            var mentor = IsMentor(q, owner);
            var brief = Loc.GetString(q.Briefing);
            if (q.MentorReward > 0)
                brief = Loc.GetString(mentor ? "pve-mentor-terms" : "pve-mentor-first", ("pay", $"${q.MentorReward}")) + "\n" + brief;
            return new PveQuestOffer(q.ID, Loc.GetString(q.Name), Loc.GetString(q.Title), brief,
                mentor ? q.MentorReward : q.Reward, Locked(q, members), Loc.GetString(q.Category), Loc.GetString(q.Risk),
                mentor ? "" : BonusText(q));
        }).ToArray();

    private string BonusText(PveQuestPrototype quest) => string.Join("\n", quest.Bonuses.Select(b =>
        $"+${b.Value} · {Loc.GetString(_catalog.Index(b.Key).Task!.Value)}"));

    private bool StartQuest(EntityUid root, PveRaidMapComponent raid, PveQuestPrototype quest)
    {
        raid.Quest = quest;
        foreach (var account in raid.Accounts.Values)
        {
            if (IsMentor(quest, account.UserId))
                raid.Mentors.Add(account.UserId);
        }
        var tools = new Dictionary<EntProtoId, EntityUid>();
        foreach (var id in quest.Objectives.Concat(quest.Bonuses.Keys))
        {
            var goal = _catalog.Index(id);
            var progress = new PveObjectiveProgress(goal, quest.Bonuses.GetValueOrDefault(id));
            raid.Objectives.Add(progress);
            if (goal.Tool is { } tool)
            {
                if (!tools.TryGetValue(tool, out var issued))
                {
                    issued = Spawn(tool, new EntityCoordinates(root, 7.5f, 7.5f));
                    tools.Add(tool, issued);
                }
                progress.Tool = issued;
            }
            if (goal.Position is { } fixedSite)
                progress.Sites.Add(fixedSite);
            else if (goal.Sites.Count != 0)
            {
                var candidates = goal.Sites.ToList();
                _random.Shuffle(candidates);
                progress.Sites.AddRange(candidates.Take(goal.Count));
            }
            if (goal.Kind != PveObjectiveKind.Extract)
            {
                foreach (var position in progress.Sites)
                    raid.FieldSites.Add((goal.Target.Id, position), progress);
                continue;
            }
            foreach (var position in progress.Sites)
            {
                var site = new EntityCoordinates(root, position);
                if (!ClearTile(site))
                {
                    Log.Error($"Blocked PvE objective {goal.ID} at {site}");
                    return false;
                }
                progress.Items.Add(Spawn(goal.Target, site));
            }
        }
        return true;
    }

    private bool BindTarget(PveRaidMapComponent raid, EntityUid uid, string prototype, PveObjectiveKind kind)
    {
        foreach (var goal in raid.Objectives)
        {
            if (goal.Definition.Kind == kind && goal.Definition.Target.Id == prototype)
                return goal.Targets.Add(uid);
        }
        return false;
    }

    private void OnTargetDestroyed(EntityUid uid, PveStrikeTargetComponent target, DestructionEventArgs args) => Score(uid);

    private void OnHunterState(Entity<PveHunterComponent> hunter, ref MobStateChangedEvent args)
    {
        if (args.NewMobState is MobState.Critical or MobState.Dead)
            StopHunter(hunter.Owner, hunter.Comp);
        else
            hunter.Comp.Rescued = false;
        if (args.NewMobState != MobState.Critical && _pulling.GetPuller(hunter.Owner) is { } rescuer &&
            TryComp(rescuer, out PveHunterComponent? helper) && helper.Casualty == hunter.Owner)
            ReleaseCasualty(rescuer, helper);
        if (args.NewMobState != MobState.Dead)
            return;
        Score(hunter.Owner);
        if (HasComp<PveFieldTargetComponent>(hunter) && TryComp(Transform(hunter).MapUid, out PveRaidMapComponent? raid))
        {
            foreach (var goal in raid.Objectives)
            {
                if (goal.Definition.Kind == PveObjectiveKind.Sample && goal.Items.Count == 0 && goal.Targets.Contains(hunter.Owner))
                    _meta.SetEntityDescription(hunter.Owner, Loc.GetString(goal.Definition.Task ?? raid.Quest.Briefing));
            }
        }
    }

    private void Score(EntityUid uid)
    {
        if (!TryComp(Transform(uid).MapUid, out PveRaidMapComponent? raid) || raid.Closed)
            return;
        foreach (var goal in raid.Objectives)
        {
            if (goal.Definition.Kind == PveObjectiveKind.Sample || goal.Count >= goal.Definition.Count || !goal.Targets.Remove(uid))
                continue;
            goal.Count++;
            foreach (var (member, account) in raid.Accounts)
                Notify([member], ProgressText(goal, goal.Count == goal.Definition.Count, goal.Count, raid.Mentors.Contains(account.UserId)));
        }
    }

    private string ProgressText(PveObjectiveProgress goal, bool complete, int count, bool mentor)
    {
        var label = Loc.GetString(complete ? goal.Definition.Done : goal.Definition.Pending);
        if (goal.Bonus > 0 && !mentor)
            label = $"+${goal.Bonus} · {label}";
        return goal.Definition.Count > 1 ? $"{label} · {count}/{goal.Definition.Count}" : label;
    }

    private void TrackItems(PveRaidMapComponent raid)
    {
        foreach (var goal in raid.Objectives)
        foreach (var item in goal.Items)
        {
            var root = item;
            while (Exists(root) && _containers.TryGetContainingContainer(root, out var container))
                root = container.Owner;
            if (raid.Accounts.ContainsKey(root))
            {
                if (goal.Carriers.TryGetValue(item, out var previous) && previous == root)
                    continue;
                goal.Carriers[item] = root;
                Notify(raid.Accounts.Keys, Loc.GetString("cmd-pveraid-carrier", ("item", Name(item)), ("name", Name(root))));
            }
            else if (goal.Carriers.Remove(item))
                Notify(raid.Accounts.Keys, Loc.GetString("cmd-pveraid-dropped", ("item", _catalog.Index(goal.Definition.Product ?? goal.Definition.Target).Name)));
        }
    }

    private bool Aboard(EntityUid item, PveRaidMapComponent raid, List<EntityUid> cargo, EntityUid? boarding)
    {
        if (!Exists(item) || boarding == null && Transform(item).MapUid != raid.Transit)
            return false;
        var root = item;
        while (!cargo.Contains(root) && !raid.Homes.ContainsKey(root) &&
               _containers.TryGetContainingContainer(root, out var container))
            root = container.Owner;
        return cargo.Contains(root) || raid.Homes.ContainsKey(root) &&
            (boarding == null || InReturnAisle(root, boarding.Value) || MedicalStatus(root, boarding.Value) != null ||
             _mobs.IsDead(root) && BodyInAisle(root, boarding.Value));
    }

    // Preview and settlement use the same manifest, including original item identities.
    private int Reward(PveRaidMapComponent raid, List<EntityUid> cargo, EntityUid? ship,
        Action<string, string, string>? row = null, bool mentor = false)
    {
        var total = raid.Quest.Reward;
        var success = raid.Objectives.Count > 0;
        foreach (var goal in raid.Objectives)
        {
            var count = goal.Definition.Kind == PveObjectiveKind.Extract || goal.Definition.Product != null
                ? goal.Items.Count(item => Aboard(item, raid, cargo, ship)) : goal.Count;
            var done = count >= goal.Definition.Count;
            if (done)
                total += goal.Bonus;
            else if (goal.Bonus == 0)
                success = false;
            row?.Invoke(ProgressText(goal, done, count, mentor), "goal", done ? "done" : "");
        }
        return success ? total : 0;
    }

    private void PrepareReward(PveRaidMapComponent raid)
    {
        if (raid.Payout > 0)
            return;
        raid.Payout = Reward(raid, raid.Cargo, null);
        if (raid.Payout == 0)
            return;
        foreach (var goal in raid.Objectives)
        foreach (var item in goal.Items)
        {
            if (!Aboard(item, raid, raid.Cargo, null))
                continue;
            raid.Cargo.Remove(item);
            Del(item);
        }
    }
}
