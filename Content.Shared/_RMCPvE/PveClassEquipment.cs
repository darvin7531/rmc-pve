using System.Collections.Generic;
using System.Linq;

namespace Content.Shared._RMCPvE;

public static partial class PveClassEquipment
{
    public static readonly (PveService Service, string Category, string Id, int Price, PveTraining? Training)[] AdditionalStock;
    private static readonly Dictionary<string, PveTraining?> TrainingById;

    static PveClassEquipment()
    {
        AdditionalStock = [.. OutfitStock, .. OrdnanceStock, .. EngineerStock, .. CorpsmanStock];
        TrainingById = AdditionalStock.ToDictionary(entry => entry.Id, entry => entry.Training);
    }

    public static bool Qualifies(PveTraining training, string id, PveTraining required) =>
        training == required || id == "RMCExplosivePlastic" && training.Class == PveClass.Specialist &&
            training.Specialization is PveSpecialization.Scout or PveSpecialization.Demolitionist;

    public static PveTraining? RequiredTraining(string prototype) => prototype switch
    {
        "CMFoldingBarricade" or "RMCTacticalPrybar" or "RMCWelderIndustrialHighCapacity" or
            "RMCWeldingGogglesSuperior" => new(PveClass.Engineer),
        "CMSurgicalLine" or "CMSynthGraft" or "CMDefibrillator" => new(PveClass.Corpsman),
        "CMM96SSniperRifle" or "CMMagazineSniperM96S" => new(PveClass.Specialist, PveSpecialization.Sniper),
        "WeaponRifleM4SPRCustom" or "RMCMagazineRifleM4SPRA19" => new(PveClass.Specialist, PveSpecialization.Scout),
        "WeaponLauncherM83" or "CMGrenadeHighExplosive" => new(PveClass.Specialist, PveSpecialization.Grenadier),
        "RMCWeaponLauncherM5ATL" or "RMCRocket84mm" => new(PveClass.Specialist, PveSpecialization.Demolitionist),
        "RMCWeaponFlamerSpec" or "RMCTankFlamerLarge" => new(PveClass.Specialist, PveSpecialization.Pyro),
        _ => TrainingById.GetValueOrDefault(prototype),
    };
}
