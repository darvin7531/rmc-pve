using System.Linq;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;

namespace Content.Server._RMCPvE;

public sealed partial class PveRaidSystem
{
    private EntityUid[] GmRecipients(EntityUid root, PveRaidMapComponent raid)
    {
        if (raid.Closed || raid.Transit != null || raid.Placement != -1 || raid.Quest?.Scenario != PveScenario.Colony)
            return [];

        return raid.Accounts.Where(p => TryComp(p.Key, out ActorComponent? actor) &&
                actor.PlayerSession.UserId == p.Value && Transform(p.Key).MapUid == root && _mobs.IsAlive(p.Key))
            .Select(p => p.Key).ToArray();
    }

    private PveObjectiveProgress? GmOffer(EntityUid root, PveRaidMapComponent raid, PveObjectivePrototype def)
    {
        // A sample, a contract kill and a dispatch order must never claim the same patrol.
        if (def.GmBonus <= 0 || def.Kind != PveObjectiveKind.Eliminate ||
            raid.Objectives.Any(g => g.Definition.ID == def.ID || g.Definition.Target.Id == def.Target.Id) ||
            raid.Quest.Reward + raid.Objectives.Sum(g => (long) g.Bonus) + def.GmBonus > int.MaxValue)
            return null;

        var goal = new PveObjectiveProgress(def, def.GmBonus) { FromGm = true };
        foreach (var (mob, _, _) in raid.Patrols)
        {
            if (!TerminatingOrDeleted(mob) && Transform(mob).MapUid == root && _mobs.IsAlive(mob) &&
                MetaData(mob).EntityPrototype?.ID == def.Target.Id && HasComp<PveHunterComponent>(mob))
                goal.Targets.Add(mob);
        }
        return goal.Targets.Count >= def.Count ? goal : null;
    }

    internal string GmList()
    {
        var lines = new List<string>();
        var raids = EntityQueryEnumerator<PveRaidMapComponent>();
        while (raids.MoveNext(out var root, out var raid))
        {
            var members = GmRecipients(root, raid);
            if (members.Length == 0)
                continue;

            lines.Add($"LV-624 · {root} · {raid.Quest.ID} · {string.Join(", ", members.Select(Username))}");
            foreach (var goal in raid.Objectives)
            {
                var source = goal.FromGm ? "ГМ" : goal.Bonus > 0 ? "бонус" : "контракт";
                var progress = goal.Definition.Kind == PveObjectiveKind.Eliminate ? $" {goal.Count}/{goal.Definition.Count}" : "";
                lines.Add($"  {source}: {goal.Definition.ID}{progress}");
            }
            foreach (var def in _catalog.EnumeratePrototypes<PveObjectivePrototype>())
            {
                if (GmOffer(root, raid, def) != null)
                    lines.Add($"  add {root} {def.ID} · +${def.GmBonus} · {Loc.GetString(def.Task!.Value)}");
            }
        }
        return lines.Count == 0 ? "Нет активных вылетов на LV-624." : string.Join('\n', lines);
    }

    internal bool GmOrder(string flight, string action, string value, out string result)
    {
        var raids = EntityQueryEnumerator<PveRaidMapComponent>();
        while (raids.MoveNext(out var root, out var raid))
        {
            if (root.ToString() != flight)
                continue;
            var members = GmRecipients(root, raid);
            if (members.Length == 0)
                break;

            var text = value;
            if (action != "say")
            {
                PveObjectiveProgress goal;
                if (action == "add" && _catalog.TryIndex<PveObjectivePrototype>(value, out var def) &&
                    GmOffer(root, raid, def) is { } offer)
                {
                    goal = offer;
                    raid.Objectives.Add(goal);
                }
                else if (action == "revoke" && raid.Objectives.FirstOrDefault(g => g.FromGm &&
                             g.Definition.ID == value && g.Count < g.Definition.Count) is { } pending)
                {
                    goal = pending;
                    raid.Objectives.Remove(goal);
                }
                else
                {
                    result = "Цель недоступна. Проверьте pvegm list. Отозвать можно только незавершённое задание ГМ.";
                    return false;
                }
                text = Loc.GetString(action == "add" ? "pve-gm-add" : "pve-gm-revoke",
                    ("task", Loc.GetString(goal.Definition.Task!.Value)), ("pay", $"${goal.Bonus}"));
            }
            result = Loc.GetString("pve-gm-message", ("text", text));
            Notify(members, result);
            return true;
        }
        result = "Вылет не найден или нет бойцов на связи. Проверьте pvegm list.";
        return false;
    }
}