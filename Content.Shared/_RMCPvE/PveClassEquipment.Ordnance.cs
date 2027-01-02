namespace Content.Shared._RMCPvE;

public static partial class PveClassEquipment
{
    public static readonly (PveService Service, string Category, string Id, int Price, PveTraining? Training)[] OrdnanceStock =
    [
        (PveService.Arms, "Пистолеты", "RMCMK80", 250, null),
        (PveService.Ammo, "MK80", "CMMagazinePistolMK80", 60, null),
        (PveService.Arms, "Снайпер", "RMCXM43E1AntiMaterielRifle", 1400, new PveTraining(PveClass.Specialist, PveSpecialization.Sniper)),
        (PveService.Ammo, "Снайпер", "RMCMagazineSniperXM43E1AntiMateriel", 240, new PveTraining(PveClass.Specialist, PveSpecialization.Sniper)),
        (PveService.Ammo, "Снайпер", "CMMagazineSniperM96SIncendiary", 210, new PveTraining(PveClass.Specialist, PveSpecialization.Sniper)),
        (PveService.Ammo, "Снайпер", "CMMagazineSniperM96SFlak", 210, new PveTraining(PveClass.Specialist, PveSpecialization.Sniper)),
        (PveService.Ammo, "Разведчик", "RMCMagazineRifleM4SPRA19Impact", 150, new PveTraining(PveClass.Specialist, PveSpecialization.Scout)),
        (PveService.Ammo, "Разведчик", "RMCMagazineRifleM4SPRA19Incendiary", 160, new PveTraining(PveClass.Specialist, PveSpecialization.Scout)),
        (PveService.Ammo, "Гранаты", "CMGrenadeSmoke", 60, new PveTraining(PveClass.Specialist, PveSpecialization.Grenadier)),
        (PveService.Ammo, "Гранаты", "RMCGrenadeIncendiary", 120, new PveTraining(PveClass.Specialist, PveSpecialization.Grenadier)),
        (PveService.Ammo, "Гранаты", "RMCGrenadeWhitePhosphorus", 140, new PveTraining(PveClass.Specialist, PveSpecialization.Grenadier)),
        (PveService.Ammo, "Гранаты", "RMCGrenadeWhitePhosphorusCompound", 160, new PveTraining(PveClass.Specialist, PveSpecialization.Grenadier)),
        (PveService.Ammo, "Гранаты", "RMC40MMGrenadeM74AGMF", 100, new PveTraining(PveClass.Specialist, PveSpecialization.Grenadier)),
        (PveService.Ammo, "Гранаты", "RMC40MMGrenadeM74AGMI", 140, new PveTraining(PveClass.Specialist, PveSpecialization.Grenadier)),
        (PveService.Ammo, "Гранаты", "RMC40MMGrenadeM74AGMS", 80, new PveTraining(PveClass.Specialist, PveSpecialization.Grenadier)),
        (PveService.Ammo, "Гранаты", "RMCHornetShellM74AGMS", 120, new PveTraining(PveClass.Specialist, PveSpecialization.Grenadier)),
        (PveService.Ammo, "Гранаты", "RMCStarShellM74AGMS", 100, new PveTraining(PveClass.Specialist, PveSpecialization.Grenadier)),
        (PveService.Ammo, "Подрывник", "RMCRocket84mmAntiArmor", 300, new PveTraining(PveClass.Specialist, PveSpecialization.Demolitionist)),
        (PveService.Ammo, "Подрывник", "RMCRocket84mmWhitePhosphorus", 360, new PveTraining(PveClass.Specialist, PveSpecialization.Demolitionist)),
    ];
}
