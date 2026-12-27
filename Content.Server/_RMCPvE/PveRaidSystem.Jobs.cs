using System.IO;
using System.Linq;
using Content.Shared._RMCPvE;
using Robust.Shared.Prototypes;

namespace Content.Server._RMCPvE;

[Prototype("pveJob")]
public sealed partial class PveJobPrototype : IPrototype
{
    [IdDataField] public string ID { get; private set; } = default!;
    [DataField(required: true)] public PveService Giver;
    [DataField(required: true)] public ProtoId<PveSalvagePrototype> Item;
    [DataField(required: true)] public int Reward;
    [DataField] public List<ProtoId<PveJobPrototype>> Requires = new();
    [DataField] public List<ProtoId<PveJobPrototype>> RequiresAny = new();
    [DataField] public ProtoId<PveQuestPrototype>? Operation;
    [DataField] public string? Choice;
    public string Receipt => $"personal-{ID}";
    public string Text => $"pve-job-{ID}";
}

public sealed partial class PveRaidSystem
{
    private PveJobPrototype[] _jobs = [];

    private void LoadJobs()
    {
        ValidateSalvage();
        _jobs = _catalog.EnumeratePrototypes<PveJobPrototype>().OrderBy(j => j.ID, StringComparer.Ordinal).ToArray();
        var path = new HashSet<string>();
        var visited = new HashSet<string>();
        foreach (var job in _jobs)
            Check(job);

        void Check(PveJobPrototype job)
        {
            if (visited.Contains(job.ID))
                return;
            if (!path.Add(job.ID))
                throw new InvalidOperationException($"Cyclic PvE job at {job.ID}");
            if (job.ID.Length == 0 || !job.ID.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-') ||
                job.Giver is not (PveService.Liaison or PveService.Dispatcher) ||
                job.Reward <= 0 || job.Choice != null && string.IsNullOrWhiteSpace(job.Choice) ||
                job.Operation is { } op && _catalog.Index(op).Scenario != PveScenario.Colony ||
                !Loc.TryGetString(job.Text, out _) || !Loc.TryGetString($"{job.Text}.brief", out _) ||
                !Loc.TryGetString($"{job.Text}.done", out _))
                throw new InvalidOperationException($"Invalid PvE job {job.ID}");
            _catalog.Index(job.Item);
            var choices = new HashSet<string>();
            if (job.Choice != null)
                choices.Add(job.Choice);
            foreach (var id in job.Requires)
            {
                if (_catalog.Index(id).Choice is { } choice && !choices.Add(choice))
                    throw new InvalidOperationException($"Mutually exclusive PvE job requirements for {job.ID}");
            }
            foreach (var id in job.Requires.Concat(job.RequiresAny))
                Check(_catalog.Index(id));
            path.Remove(job.ID);
            visited.Add(job.ID);
        }
    }

    private void ShowJob(EntityUid user, Guid owner, PveService service, string action, string value,
        Action<string, string, string> add, out string heading, out string brief, out string result)
    {
        heading = Loc.GetString("pve-job-finished");
        brief = result = "";
        try
        {
            var history = _stash.JobHistory(owner);
            bool Done(PveJobPrototype j) => history.Contains($"{j.Receipt}.dat");
            bool Active(PveJobPrototype j) => history.Contains($"{j.Receipt}.txt") && !Done(j);
            bool Completed(ProtoId<PveJobPrototype> id) => Done(_catalog.Index(id));
            bool Available(PveJobPrototype j) => !Done(j) && j.Requires.All(Completed) &&
                (j.RequiresAny.Count == 0 || j.RequiresAny.Any(Completed)) &&
                (j.Choice == null || !_jobs.Any(other => other.Choice == j.Choice && (Active(other) || Done(other))));

            var jobs = _jobs.Where(j => j.Giver == service);
            var active = jobs.FirstOrDefault(Active);
            if (action is "job" or "submit")
                result = Loc.GetString("pve-job-invalid");
            if (action == "submit" && active != null && _hands.GetActiveItem(user) is { } held &&
                value == $"{active.ID}:{GetNetEntity(held)}" && _hands.CanDrop(user, held) &&
                _hands.GetActiveItem(user) == held && !TerminatingOrDeleted(held) &&
                MetaData(held).EntityPrototype?.ID == active.Item.Id && _stash.Supported(held))
            {
                _stash.CompleteJob(owner, active.Receipt);
                PayForItem(user, held, active.Reward);
                history.Add($"{active.Receipt}.dat");
                result = Loc.GetString("pve-job-paid", ("pay", $"${active.Reward}"),
                    ("story", Loc.GetString($"{active.Text}.done")));
                active = null;
            }

            if (active == null)
            {
                var candidates = jobs.Where(Available).ToArray();
                var offers = candidates.Where(j => j.Operation is not { } op || history.Contains($"{op.Id}.dat")).ToArray();
                if (action == "job" && offers.FirstOrDefault(j => j.ID == value) is { } selected)
                {
                    _stash.AcceptJob(owner, selected.Receipt);
                    active = selected;
                    result = Loc.GetString("pve-job-accepted");
                }
                else if (offers.Length == 0)
                {
                    if (candidates.FirstOrDefault()?.Operation is { } required)
                    {
                        heading = Loc.GetString("pve-job-locked");
                        brief = Loc.GetString("pve-job-operation", ("name", Loc.GetString(_catalog.Index(required).Name)));
                        add(Loc.GetString(candidates[0].Text), "", "");
                    }
                    else
                        brief = Loc.GetString(_jobs.Any(Available) || _jobs.Any(Active) ? "pve-job-other" : "pve-job-epilogue");
                    return;
                }
                else if (offers.Length == 1 && offers[0].Choice == null)
                {
                    var offer = offers[0];
                    heading = Loc.GetString(offer.Text);
                    brief = Loc.GetString($"{offer.Text}.brief");
                    add(Loc.GetString("pve-job-offer", ("pay", $"${offer.Reward}")), "job", offer.ID);
                    return;
                }
                else
                {
                    heading = Loc.GetString("pve-job-leads");
                    var fork = offers[0].Choice != null && offers.All(j => j.Choice == offers[0].Choice);
                    if (fork)
                        brief = Loc.GetString("pve-job-exclusive");
                    foreach (var offer in offers)
                    {
                        var title = Loc.GetString(offer.Text);
                        var note = fork || offer.Choice == null ? "" : " " + Loc.GetString("pve-job-exclusive");
                        add(Loc.GetString($"{offer.Text}.brief") + note, "lead", "");
                        add(Loc.GetString("pve-job-choose", ("title", title), ("pay", $"${offer.Reward}")), "job", offer.ID);
                    }
                    return;
                }
            }

            heading = Loc.GetString("pve-job-active", ("title", Loc.GetString(active.Text)));
            brief = Loc.GetString($"{active.Text}.brief");
            var submit = Loc.GetString("pve-job-submit", ("pay", $"${active.Reward}"));
            if (_hands.GetActiveItem(user) is { } uid && MetaData(uid).EntityPrototype?.ID == active.Item.Id)
                add(submit, "submit", $"{active.ID}:{GetNetEntity(uid)}");
            else
            {
                brief += "\n" + Loc.GetString("pve-job-held", ("item", _catalog.Index<EntityPrototype>(active.Item.Id).Name));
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
