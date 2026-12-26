using System.Linq;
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

// Only original entities assigned by the sector loader or the patrol director can score.
public sealed class PveObjectiveProgress(PveObjectivePrototype definition)
{
    public readonly PveObjectivePrototype Definition = definition;
    public readonly HashSet<EntityUid> Targets = new();
    public EntityUid? Item;
    public EntityUid? Carrier;
    public int Count;
}

public sealed partial class PveRaidSystem
{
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
            if (quest.ID.Length == 0 || !quest.ID.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))
                throw new InvalidOperationException($"Invalid PvE quest ID: {quest.ID}");
            if (quest.QuickStart && (quest.Scenario == PveScenario.Ambush || !quest.Repeatable || quest.Requires.Count != 0))
                throw new InvalidOperationException($"Invalid quick start: {quest.ID}");
            if (quest.Objectives.Count == 0 ? quest.Scenario != PveScenario.Training || quest.Reward != 0 : quest.Reward <= 0)
                throw new InvalidOperationException($"Invalid objectives or payment for {quest.ID}");
            if (!Loc.TryGetString(quest.Name, out _) || !Loc.TryGetString(quest.Title, out _) || !Loc.TryGetString(quest.Briefing, out _))
                throw new InvalidOperationException($"Missing PvE quest text: {quest.ID}");
            foreach (var prerequisite in quest.Requires)
            {
                var previous = _catalog.Index(prerequisite);
                if (previous.Scenario != quest.Scenario || previous.Objectives.Count == 0)
                    throw new InvalidOperationException($"Unreachable prerequisite {previous.ID} for {quest.ID}");
                Check(previous);
            }
            var targets = new HashSet<(PveObjectiveKind, string)>();
            foreach (var id in quest.Objectives)
            {
                var goal = _catalog.Index(id);
                var target = _catalog.Index(goal.Target);
                var valid = goal.Kind switch
                {
                    PveObjectiveKind.Extract => goal.Position != null && goal.Count == 1 &&
                        target.HasComponent<ItemComponent>(EntityManager.ComponentFactory),
                    PveObjectiveKind.Destroy => quest.Scenario == PveScenario.Colony &&
                        target.HasComponent<DestructibleComponent>(EntityManager.ComponentFactory) &&
                        _placements.Count(p => p.Prototype == target.ID) >= goal.Count,
                    PveObjectiveKind.Eliminate => PatrolRoutes(quest.Scenario, 1).Count(p => p.Caste == target.ID) >= goal.Count,
                    _ => false,
                };
                if (!valid || goal.Count < 1 || goal.Kind != PveObjectiveKind.Extract && goal.Position != null ||
                    !targets.Add((goal.Kind, target.ID)) || !Loc.TryGetString(goal.Pending, out _) || !Loc.TryGetString(goal.Done, out _))
                    throw new InvalidOperationException($"Invalid or unreachable PvE objective {goal.ID} in {quest.ID}");
            }
            path.Remove(quest.ID);
            validated.Add(quest.ID);
        }
    }

    private string? Locked(PveQuestPrototype quest, IEnumerable<EntityUid> members)
    {
        foreach (var member in members)
        {
            var owner = Comp<ActorComponent>(member).PlayerSession.UserId.UserId;
            if (!quest.Repeatable && _stash.Completed(owner, quest.ID))
                return Loc.GetString("pve-quest-completed");
            foreach (var prerequisite in quest.Requires)
            {
                if (!_stash.Completed(owner, prerequisite.Id))
                    return Loc.GetString("pve-quest-required", ("quest", Loc.GetString(_catalog.Index(prerequisite).Name)));
            }
        }
        return null;
    }

    private bool CanAccept(PveQuestPrototype quest, IEnumerable<EntityUid> members) =>
        (TrainingEnabled || quest.Scenario == PveScenario.Colony) && Locked(quest, members) == null;

    private PveQuestOffer[] Offers(IEnumerable<EntityUid> members) => _quests
        .Where(q => q.Scenario == PveScenario.Colony)
        .Select(q => new PveQuestOffer(q.ID, Loc.GetString(q.Name), Loc.GetString(q.Title),
            Loc.GetString(q.Briefing), q.Reward, Locked(q, members))).ToArray();

    private bool StartQuest(EntityUid root, PveRaidMapComponent raid, PveQuestPrototype quest)
    {
        raid.Quest = quest;
        foreach (var id in quest.Objectives)
        {
            var goal = _catalog.Index(id);
            var progress = new PveObjectiveProgress(goal);
            raid.Objectives.Add(progress);
            if (goal.Position is not { } position)
                continue;
            var site = new EntityCoordinates(root, position);
            if (!ClearTile(site))
            {
                Log.Error($"Blocked PvE objective {goal.ID} at {site}");
                return false;
            }
            progress.Item = Spawn(goal.Target, site);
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
        if (args.NewMobState == MobState.Dead)
            Score(hunter.Owner);
    }

    private void Score(EntityUid uid)
    {
        if (!TryComp(Transform(uid).MapUid, out PveRaidMapComponent? raid) || raid.Closed)
            return;
        foreach (var goal in raid.Objectives)
        {
            if (goal.Count >= goal.Definition.Count || !goal.Targets.Remove(uid))
                continue;
            goal.Count++;
            Notify(raid.Accounts.Keys, ProgressText(goal, goal.Count == goal.Definition.Count));
        }
    }

    private string ProgressText(PveObjectiveProgress goal, bool complete)
    {
        var label = Loc.GetString(complete ? goal.Definition.Done : goal.Definition.Pending);
        return goal.Definition.Count > 1 ? $"{label} · {goal.Count}/{goal.Definition.Count}" : label;
    }

    private void TrackItems(PveRaidMapComponent raid)
    {
        foreach (var goal in raid.Objectives)
        {
            if (goal.Item is not { } item)
                continue;
            var root = item;
            while (Exists(root) && _containers.TryGetContainingContainer(root, out var container))
                root = container.Owner;
            EntityUid? carrier = raid.Accounts.ContainsKey(root) ? root : null;
            if (carrier == goal.Carrier)
                continue;
            goal.Carrier = carrier;
            var name = _catalog.Index(goal.Definition.Target).Name;
            Notify(raid.Accounts.Keys, carrier == null ? Loc.GetString("cmd-pveraid-dropped", ("item", name)) :
                Loc.GetString("cmd-pveraid-carrier", ("item", name), ("name", Name(root))));
        }
    }

    // Preview and settlement use the same test. A matching prototype from another raid is not a match.
    private bool Complete(PveObjectiveProgress goal, PveRaidMapComponent raid, List<EntityUid> cargo, EntityUid? boarding)
    {
        if (goal.Item is not { } item)
            return goal.Count >= goal.Definition.Count;
        if (!Exists(item) || boarding == null && Transform(item).MapUid != raid.Transit)
            return false;
        var root = item;
        while (!cargo.Contains(root) && _containers.TryGetContainingContainer(root, out var container))
            root = container.Owner;
        return cargo.Contains(root) || raid.Homes.ContainsKey(root) && (boarding == null || InReturnAisle(root, boarding.Value));
    }

    private void PrepareReward(PveRaidMapComponent raid)
    {
        if (raid.Payout > 0 || raid.Objectives.Count == 0 || !raid.Objectives.All(g => Complete(g, raid, raid.Cargo, null)))
            return;
        foreach (var goal in raid.Objectives)
        {
            if (goal.Item is not { } item)
                continue;
            raid.Cargo.Remove(item);
            Del(item);
        }
        raid.Payout = raid.Quest.Reward;
    }
}
