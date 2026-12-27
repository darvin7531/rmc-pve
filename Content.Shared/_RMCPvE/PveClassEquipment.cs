namespace Content.Shared._RMCPvE;

public static class PveClassEquipment
{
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
        _ => null,
    };
}
