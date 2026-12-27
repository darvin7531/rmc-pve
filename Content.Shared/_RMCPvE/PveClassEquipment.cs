namespace Content.Shared._RMCPvE;

public static class PveClassEquipment
{
    public static PveClass? RequiredClass(string prototype) => prototype switch
    {
        "RMCWeaponRifleM54CE2" or "CMMagazineRifleM54CE2" => PveClass.Rifleman,
        "CMFoldingBarricade" or "RMCTacticalPrybar" or "RMCWelderIndustrialHighCapacity" or
            "RMCWeldingGogglesSuperior" => PveClass.Engineer,
        "CMSurgicalLine" or "CMSynthGraft" or "CMDefibrillator" => PveClass.Corpsman,
        "CMM96SSniperRifle" or "CMMagazineSniperM96S" => PveClass.Sniper,
        "WeaponRifleM4SPRCustom" or "RMCMagazineRifleM4SPRA19" => PveClass.Scout,
        "WeaponLauncherM83" or "CMGrenadeHighExplosive" => PveClass.Grenadier,
        "RMCWeaponLauncherM5ATL" or "RMCRocket84mm" => PveClass.Demolitionist,
        "RMCWeaponFlamerSpec" or "RMCTankFlamerLarge" => PveClass.Pyro,
        _ => null,
    };
}
