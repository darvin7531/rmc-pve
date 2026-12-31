using System.Linq;
using Content.Server.Jobs;
using Content.Server.Temperature.Components;
using Content.Shared._RMC14.Weapons.Ranged.Whitelist;
using Content.Shared._RMCPvE;
using Content.Shared.GameTicking;
using Content.Shared.Roles;
using Robust.Shared.Prototypes;

namespace Content.Server._RMCPvE;

public sealed partial class PveClassSystem : EntitySystem
{
    [Dependency] private readonly IPrototypeManager _prototypes = default!;

    private static readonly ProtoId<JobPrototype> Engineer = "CMCombatTech";
    private static readonly ProtoId<JobPrototype> Corpsman = "CMHospitalCorpsman";
    private static readonly ProtoId<JobPrototype> Specialist = "CMWeaponsSpecialist";

    public override void Initialize()
    {
        SubscribeLocalEvent<PlayerSpawnCompleteEvent>(OnSpawn);
    }

    private void OnSpawn(PlayerSpawnCompleteEvent ev)
    {
        if (!HasComp<PveHubMapComponent>(Transform(ev.Mob).MapUid) || ev.JobId != SharedGameTicker.FallbackOverflowJob.Id)
            return;

        // At 20 C and one atmosphere this sheds ~700 J/s, matching the human's net metabolism.
        // Keep the native regulator, clothing, fire and medical effects; never reset body temperature.
        if (TryComp<TemperatureComponent>(ev.Mob, out var temperature))
            temperature.AtmosTemperatureTransferEfficiency = 0.028f;

        var training = ev.Profile.Training.Validated();
        var marine = EnsureComp<PveClassComponent>(ev.Mob);
        marine.Training = training;
        Dirty(ev.Mob, marine);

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
