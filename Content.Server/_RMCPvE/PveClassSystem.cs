using System.Linq;
using Content.Server.Jobs;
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

        var role = Enum.IsDefined(ev.Profile.PveClass) ? ev.Profile.PveClass : PveClass.Rifleman;
        var marine = EnsureComp<PveClassComponent>(ev.Mob);
        marine.Class = role;
        Dirty(ev.Mob, marine);
        if (role == PveClass.Rifleman)
            return;

        var job = _prototypes.Index(role switch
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

        switch (role)
        {
            case PveClass.Sniper: EnsureComp<SniperWhitelistComponent>(ev.Mob); break;
            case PveClass.Scout: EnsureComp<ScoutWhitelistComponent>(ev.Mob); break;
            case PveClass.Grenadier: EnsureComp<GrenadeSpecWhitelistComponent>(ev.Mob); break;
            case PveClass.Demolitionist: EnsureComp<DemoSpecWhitelistComponent>(ev.Mob); break;
            case PveClass.Pyro: EnsureComp<PyroWhitelistComponent>(ev.Mob); break;
        }
    }
}
