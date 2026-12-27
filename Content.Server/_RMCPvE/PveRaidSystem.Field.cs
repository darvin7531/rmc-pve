using System.Linq;
using System.Numerics;
using Content.Shared.Interaction;
using Robust.Shared.Map;
using Robust.Shared.Player;

namespace Content.Server._RMCPvE;

[RegisterComponent]
public sealed partial class PveFieldTargetComponent : Component;

public sealed partial class PveRaidSystem
{
    [Dependency] private readonly MetaDataSystem _meta = default!;
    [Dependency] private readonly SharedPointLightSystem _lights = default!;

    private void BindFieldTarget(PveRaidMapComponent raid, EntityUid uid, string prototype, Vector2 position)
    {
        foreach (var goal in raid.Objectives)
        {
            if (goal.Definition.Target.Id != prototype || !goal.Sites.Contains(position) || goal.Definition.Action is not { } action)
                continue;
            goal.Targets.Add(uid);
            AddComp<PveFieldTargetComponent>(uid);
            _meta.SetEntityName(uid, Loc.GetString(action));
            _meta.SetEntityDescription(uid, Loc.GetString(raid.Quest.Briefing));
        }
    }

    private void OnFieldHand(EntityUid uid, PveFieldTargetComponent component, InteractHandEvent args)
    {
        if (!args.Handled)
            args.Handled = WorkAt(args.User, uid, null);
    }

    private void OnFieldTool(EntityUid uid, PveFieldTargetComponent component, InteractUsingEvent args)
    {
        if (!args.Handled)
            args.Handled = WorkAt(args.User, uid, args.Used);
    }

    private bool WorkAt(EntityUid user, EntityUid uid, EntityUid? used)
    {
        if (!TryComp(Transform(uid).MapUid, out PveRaidMapComponent? raid) || raid.Closed ||
            !raid.Accounts.TryGetValue(user, out var owner) || !TryComp(user, out ActorComponent? actor) ||
            actor.PlayerSession.UserId != owner || !CanTravel(user) || !_blocker.CanInteract(user, uid) ||
            !_interaction.InRangeUnobstructed(user, uid) || _hands.GetActiveItem(user) != used)
            return false;

        var goal = raid.Objectives.FirstOrDefault(g => g.Targets.Contains(uid));
        if (goal == null || goal.Count >= goal.Definition.Count || goal.Items.Count >= goal.Definition.Count)
            return false;
        var def = goal.Definition;
        if (def.Kind == PveObjectiveKind.Sample && !_mobs.IsDead(uid))
            return false;
        if (def.Kind == PveObjectiveKind.Relay && goal.Started != null)
        {
            if (used != null)
            {
                Notify([user], Loc.GetString("pve-field-send"));
                return true;
            }
        }
        else if (goal.Tool != used)
        {
            Notify([user], Loc.GetString(raid.Quest.Briefing));
            return true;
        }

        switch (def.Kind)
        {
            case PveObjectiveKind.Deliver:
                QueueDel(used!.Value);
                break;
            case PveObjectiveKind.Power:
                EnsureComp<Robust.Server.GameObjects.PointLightComponent>(uid);
                _lights.SetEnabled(uid, true);
                _lights.SetRadius(uid, 10f);
                _lights.SetEnergy(uid, 2f);
                break;
            case PveObjectiveKind.Relay when goal.Started == null:
                goal.Started = _timing.CurTime;
                _meta.SetEntityName(uid, Loc.GetString("pve-field-send"));
                Notify(raid.Accounts.Keys, Loc.GetString("pve-field-send"));
                return true;
            case PveObjectiveKind.Defend:
                if (goal.Started == null)
                {
                    goal.Started = _timing.CurTime;
                    Notify(raid.Accounts.Keys, Loc.GetString("pve-field-live"));
                }
                return true;
            case PveObjectiveKind.Sample:
            case PveObjectiveKind.Recover:
                var item = Spawn(def.Product!.Value, Transform(user).Coordinates);
                goal.Items.Add(item);
                if (!_hands.TryPickupAnyHand(user, item))
                    Notify([user], Loc.GetString("pve-field-floor", ("item", Name(item))));
                goal.Targets.Remove(uid);
                if (def.Kind == PveObjectiveKind.Recover)
                    _meta.SetEntityName(uid, Loc.GetString("pve-field-empty"));
                Notify(raid.Accounts.Keys, Loc.GetString("pve-field-collected", ("item", Name(item)),
                    ("count", goal.Items.Count), ("total", def.Count)));
                return true;
        }
        goal.Started = null;
        Score(uid);
        _meta.SetEntityName(uid, Loc.GetString(def.Done));
        return true;
    }

    private void UpdateTransmission(EntityUid root, PveRaidMapComponent raid)
    {
        foreach (var goal in raid.Objectives)
        {
            if (goal.Definition.Kind != PveObjectiveKind.Defend || goal.Started is not { } start || goal.Count != 0)
                continue;
            var radio = goal.Targets.Single();
            if (!Exists(radio))
                continue;
            if (!raid.Accounts.Keys.Any(m => Exists(m) && CanTravel(m) && _interaction.InRangeUnobstructed(m, radio, 4f)))
            {
                goal.Started = null;
                Notify(raid.Accounts.Keys, Loc.GetString("pve-field-lost"));
                continue;
            }
            var seconds = (int) (_timing.CurTime - start).TotalSeconds;
            if (seconds >= goal.Definition.Seconds)
            {
                goal.Started = null;
                Score(radio);
                _meta.SetEntityName(radio, Loc.GetString(goal.Definition.Done));
                continue;
            }
            // Breaking contact resets the clock but never duplicates an assault wave.
            if (goal.Waves >= 3 || seconds < 10 + 40 * goal.Waves)
                continue;
            goal.Waves++;
            var site = goal.Sites.Single();
            var entry = site + new Vector2(6, -4);
            for (var i = 0; i < 1 + raid.Accounts.Count; i++)
                SpawnHunter(root, raid, "RMCPvERunner", entry - new Vector2(i, 0), site - Vector2.UnitY);
            Notify(raid.Accounts.Keys, Loc.GetString("pve-field-wave", ("wave", goal.Waves),
                ("left", goal.Definition.Seconds - seconds)));
        }
    }
}
