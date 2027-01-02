#nullable enable
using System.Linq;
using Content.Shared._RMC14.Marines.Skills;
using Content.Shared._RMC14.Weapons.Ranged.Whitelist;
using Content.Shared._RMCPvE;
using Content.Shared.ActionBlocker;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;
using Robust.UnitTesting;

namespace Content.IntegrationTests._RMC14;

public sealed partial class PveStagingTest
{
    private static readonly EntProtoId<SkillDefinitionComponent> Medical = "RMCSkillMedical";
    private static readonly EntProtoId<SkillDefinitionComponent> Engineering = "RMCSkillEngineer";
    private static readonly EntProtoId<SkillDefinitionComponent> Specialist = "RMCSkillSpecialistWeapons";

    private static void CheckClasses(Pair.TestPair pair, EntityUid[] marines, PveTraining[] roles)
    {
        var server = pair.Server;
        var entities = server.EntMan;
        var skills = server.System<SkillsSystem>();
        var blocker = server.System<ActionBlockerSystem>();
        var coords = entities.GetComponent<TransformComponent>(marines[0]).Coordinates;
        foreach (var (marine, role) in marines.Zip(roles))
        {
            Assert.That(entities.GetComponent<PveClassComponent>(marine).Training, Is.EqualTo(role));
            Assert.That(skills.GetSkill(marine, Medical), Is.EqualTo(role.Class == PveClass.Corpsman ? 2 : 0));
            Assert.That(skills.GetSkill(marine, Engineering) == 3, Is.EqualTo(role.Class == PveClass.Engineer));
            Assert.That(skills.GetSkill(marine, Specialist) == 1, Is.EqualTo(role.Class == PveClass.Specialist));
            Assert.That(entities.HasComponent<SniperWhitelistComponent>(marine), Is.EqualTo(role.Specialization == PveSpecialization.Sniper));
            Assert.That(entities.HasComponent<ScoutWhitelistComponent>(marine), Is.EqualTo(role.Specialization == PveSpecialization.Scout));
            Assert.That(entities.HasComponent<GrenadeSpecWhitelistComponent>(marine), Is.EqualTo(role.Specialization == PveSpecialization.Grenadier));
            Assert.That(entities.HasComponent<DemoSpecWhitelistComponent>(marine), Is.EqualTo(role.Specialization == PveSpecialization.Demolitionist));
            Assert.That(entities.HasComponent<PyroWhitelistComponent>(marine), Is.EqualTo(role.Specialization == PveSpecialization.Pyro));
        }

        // The same item can change hands: access follows the user, never the buyer.
        foreach (var id in new[]
                 {
                     "RMCWeaponRifleM54CStripped", "RMCWeaponRifleM54CE2", "CMM96SSniperRifle", "WeaponRifleM4SPRCustom",
                     "WeaponLauncherM83", "RMCWeaponLauncherM5ATL", "RMCWeaponFlamerSpec", "CMDefibrillator",
                     "CMSurgicalLine", "RMCTacticalPrybar", "CMGauze10",
                     "CMArmorM45", "RMCArmorHelmetM3Scout", "RMCBackpackScout", "RMCHandsM3G4",
                     "RMCArmorM3TDemo", "RMCSatchelDemoSpec", "CMArmorM35", "RMCBackpackBroiler",
                 })
        {
            var item = entities.SpawnEntity(id, coords);
            var required = PveClassEquipment.RequiredTraining(id);
            Assert.That(required == null, Is.EqualTo(id is "RMCWeaponRifleM54CStripped" or "RMCWeaponRifleM54CE2" or "CMGauze10"), id);
            foreach (var (marine, role) in marines.Zip(roles))
            {
                var allowed = required == null || role == required;
                Assert.That(blocker.CanUseHeldEntity(marine, item), Is.EqualTo(allowed), $"{role}: {id}");
                if (!entities.TryGetComponent(item, out GunComponent? gun))
                    continue;
                var shot = new ShotAttemptedEvent { User = marine, Used = (item, gun) };
                entities.EventBus.RaiseLocalEvent(marine, ref shot);
                var fieldOnly = required?.Specialization is PveSpecialization.Grenadier or PveSpecialization.Demolitionist or PveSpecialization.Pyro;
                Assert.That(shot.Cancelled, Is.EqualTo(!allowed || fieldOnly), $"{role}: {id}");
            }
            entities.DeleteEntity(item);
        }
    }
}
