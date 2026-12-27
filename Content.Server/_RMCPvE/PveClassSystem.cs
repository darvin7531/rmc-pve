using System.Linq;
using Content.Server.GameTicking;
using Content.Server.Jobs;
using Content.Shared._RMC14.Weapons.Ranged.Whitelist;
using Content.Shared._RMCPvE;
using Content.Shared.GameTicking;
using Content.Shared.Roles;
using Robust.Shared.Network;
using Robust.Shared.Prototypes;

namespace Content.Server._RMCPvE;

public sealed partial class PveClassSystem : EntitySystem
{
    [Dependency] private readonly IPrototypeManager _prototypes = default!;
    [Dependency] private readonly GameTicker _ticker = default!;
    private readonly HashSet<NetUserId> _welcomed = new();

    private static readonly ProtoId<JobPrototype> Engineer = "CMCombatTech";
    private static readonly ProtoId<JobPrototype> Corpsman = "CMHospitalCorpsman";
    private static readonly ProtoId<JobPrototype> Specialist = "CMWeaponsSpecialist";

    public override void Initialize()
    {
        SubscribeLocalEvent<PlayerSpawnCompleteEvent>(OnSpawn);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ => _welcomed.Clear());
    }

    private void OnSpawn(PlayerSpawnCompleteEvent ev)
    {
        if (!HasComp<PveHubMapComponent>(Transform(ev.Mob).MapUid) || ev.JobId != SharedGameTicker.FallbackOverflowJob.Id)
            return;

        var training = ev.Profile.Training.Validated();
        var marine = EnsureComp<PveClassComponent>(ev.Mob);
        marine.Training = training;
        Dirty(ev.Mob, marine);

        if (_ticker.CurrentPreset?.ID == "RMCPvE" && _welcomed.Add(ev.Player.UserId))
            RaiseNetworkEvent(new PveWelcomeEvent(GetNetEntity(ev.Mob)), ev.Player.Channel);

        if (training.Class == PveClass.Rifleman)
            return;

        var job = _prototypes.Index(training.Class switch
        {
            PveClass.Engineer => Engineer,
            PveClass.Corpsman => Corpsman,
            _ => Specialist,
        });
        // Borrow training and insignia, not the job slot, vendor credits or loadout.
        var source = job.Special.OfType<AddComponentSpecial>().Single(s => s.Components.ContainsKey("Skills")).Components;
        EntityManager.AddComponents(ev.Mob, new ComponentRegistry
        {
            ["Skills"] = source["Skills"],
            ["JobPrefix"] = source["JobPrefix"],
            ["TacticalMapIcon"] = source["TacticalMapIcon"],
        });

        switch (training.Specialization)
        {
            case PveSpecialization.Sniper: EnsureComp<SniperWhitelistComponent>(ev.Mob); break;
            case PveSpecialization.Scout: EnsureComp<ScoutWhitelistComponent>(ev.Mob); break;
            case PveSpecialization.Grenadier: EnsureComp<GrenadeSpecWhitelistComponent>(ev.Mob); break;
            case PveSpecialization.Demolitionist: EnsureComp<DemoSpecWhitelistComponent>(ev.Mob); break;
            case PveSpecialization.Pyro: EnsureComp<PyroWhitelistComponent>(ev.Mob); break;
        }
    }
}
