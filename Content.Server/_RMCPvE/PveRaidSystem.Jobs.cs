using System.IO;
using System.Linq;
using Content.Shared._RMCPvE;
using Robust.Shared.Prototypes;

namespace Content.Server._RMCPvE;

public sealed partial class PveRaidSystem
{
    private sealed record PersonalJob(string Id, string Item, int Price, int Reward)
    {
        public string Receipt => $"personal-{Id}";
    }

    private static readonly PersonalJob[] CorporateJobs =
    [
        new("tape", "PveSalvageTape", 90, 300),
        new("chip", "PveSalvageChip", 140, 400),
        new("sample", "PveSalvageSample", 180, 500),
        new("ledger", "PveSalvageLedger", 120, 650),
    ];

    private static readonly PersonalJob[] CrewJobs =
    [
        new("relay", "PveSalvageRelay", 80, 250),
        new("filter", "PveSalvageFilter", 100, 350),
        new("valve", "PveSalvageValve", 120, 400),
        new("cell", "PveSalvageCell", 160, 550),
    ];

    internal static readonly IReadOnlyDictionary<string, int> SalvagePrices =
        CorporateJobs.Concat(CrewJobs).ToDictionary(j => j.Item, j => j.Price);

    private void ShowJob(EntityUid user, Guid owner, PveService service, string action, string value,
        Action<string, string, string> add, out string heading, out string brief, out string result)
    {
        var jobs = service == PveService.Liaison ? CorporateJobs : CrewJobs;
        heading = "Личные заказы";
        brief = result = "";
        try
        {
            PersonalJob? Current() => jobs.FirstOrDefault(j => !_stash.Completed(owner, j.Receipt));
            var job = Current();
            if (job != null && action is "job" or "submit")
            {
                var accepted = _stash.Accepted(owner, job.Receipt);
                result = Loc.GetString("pve-job-invalid");
                if (action == "job" && !accepted && value == job.Id)
                {
                    _stash.AcceptJob(owner, job.Receipt);
                    result = Loc.GetString("pve-job-accepted");
                }
                else if (action == "submit" && accepted && _hands.GetActiveItem(user) is { } held &&
                         value == $"{job.Id}:{GetNetEntity(held)}" && _hands.CanDrop(user, held) &&
                         _hands.GetActiveItem(user) == held && !TerminatingOrDeleted(held) &&
                         MetaData(held).EntityPrototype?.ID == job.Item && _stash.Supported(held))
                {
                    _stash.CompleteJob(owner, job.Receipt);
                    PayForItem(user, held, job.Reward);
                    result = Loc.GetString("pve-job-paid", ("pay", $"${job.Reward}"),
                        ("story", Loc.GetString($"pve-job-{job.Id}.done")));
                    job = Current();
                }
            }

            if (job == null)
            {
                heading = Loc.GetString("pve-job-finished");
                brief = _stash.Completed(owner, CorporateJobs[^1].Receipt) && _stash.Completed(owner, CrewJobs[^1].Receipt)
                    ? Loc.GetString("pve-job-epilogue") : Loc.GetString("pve-job-other");
                return;
            }

            heading = Loc.GetString($"pve-job-{job.Id}");
            brief = Loc.GetString($"pve-job-{job.Id}.brief");
            if (!_stash.Accepted(owner, job.Receipt))
            {
                add(Loc.GetString("pve-job-offer", ("pay", $"${job.Reward}")), "job", job.Id);
                return;
            }

            heading = Loc.GetString("pve-job-active", ("title", heading));
            var item = _hands.GetActiveItem(user);
            var submit = Loc.GetString("pve-job-submit", ("pay", $"${job.Reward}"));
            if (item is { } uid && MetaData(uid).EntityPrototype?.ID == job.Item)
                add(submit, "submit", $"{job.Id}:{GetNetEntity(uid)}");
            else
            {
                brief += "\n" + Loc.GetString("pve-job-held", ("item", _catalog.Index<EntityPrototype>(job.Item).Name));
                add(submit, "", "");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Waypoint personal job unavailable: {e.Message}");
            result = Loc.GetString("pve-job-unavailable");
        }
    }
}
