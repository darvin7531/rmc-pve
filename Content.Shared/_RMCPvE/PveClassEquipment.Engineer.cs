namespace Content.Shared._RMCPvE;

public static partial class PveClassEquipment
{
    public static readonly (PveService Service, string Category, string Id, int Price, PveTraining? Training)[] EngineerStock =
    [
        (PveService.Arms, "Турели", "RMCSentry", 950, new PveTraining(PveClass.Engineer)),
        (PveService.Arms, "Турели", "RMCSentryMini", 740, new PveTraining(PveClass.Engineer)),
        (PveService.Arms, "Турели", "RMCSentrySniper", 1100, new PveTraining(PveClass.Engineer)),
        (PveService.Arms, "Турели", "RMCSentryOmni", 1050, new PveTraining(PveClass.Engineer)),
        (PveService.Arms, "Турели", "RMCSentryShotgun", 880, new PveTraining(PveClass.Engineer)),
        (PveService.Arms, "Турели", "RMCSentryFire", 1150, new PveTraining(PveClass.Engineer)),
        (PveService.Arms, "Турели", "RMCSentryMiniFire", 820, new PveTraining(PveClass.Engineer)),
        (PveService.Arms, "Турели", "RMCSentrySniperFire", 1280, new PveTraining(PveClass.Engineer)),
        (PveService.Ammo, "Турели", "RMCMagazineSentry", 300, new PveTraining(PveClass.Engineer)),
        (PveService.Ammo, "Турели", "RMCMagazineSentryShotgun", 200, new PveTraining(PveClass.Engineer)),
        (PveService.Ammo, "Турели", "RMCMagazineSentryFireBlue", 260, new PveTraining(PveClass.Engineer)),
        (PveService.Ammo, "Турели", "RMCMagazineSentryFire", 200, new PveTraining(PveClass.Engineer)),
        (PveService.Ammo, "Турели", "RMCMagazineSentryFireSmoke", 300, new PveTraining(PveClass.Engineer)),
        (PveService.Ammo, "Подрыв", "RMCExplosiveClaymoreMine", 140, new PveTraining(PveClass.Engineer)),
        (PveService.Ammo, "Подрыв", "RMCExplosiveBreachingCharge", 130, new PveTraining(PveClass.Engineer)),
        (PveService.Ammo, "Подрыв", "RMCExplosivePlastic", 220, new PveTraining(PveClass.Engineer)),
        (PveService.Gear, "Материалы", "CMSheetMetal", 200, new PveTraining(PveClass.Engineer)),
        (PveService.Gear, "Материалы", "CMSheetPlasteel", 320, new PveTraining(PveClass.Engineer)),
        (PveService.Gear, "Материалы", "CMSheetGlass", 100, new PveTraining(PveClass.Engineer)),
        (PveService.Gear, "Материалы", "CMSheetGlassReinforced", 200, new PveTraining(PveClass.Engineer)),
        (PveService.Gear, "Материалы", "RMCPlankWood", 100, null),
        (PveService.Gear, "Материалы", "BarbedWire10", 40, new PveTraining(PveClass.Engineer)),
        (PveService.Gear, "Материалы", "BarbedWire1", 4, new PveTraining(PveClass.Engineer)),
        (PveService.Gear, "Укрепления", "CMSandbagEmpty10", 20, null),
        (PveService.Gear, "Укрепления", "CMSandbagEmpty", 2, null),
        (PveService.Gear, "Укрепления", "CMSandbagFull5", 20, null),
        (PveService.Gear, "Укрепления", "CMSandbagFull", 4, null),
        (PveService.Gear, "Инструменты", "CMEntrenchingTool", 60, null),
        (PveService.Gear, "Инструменты", "CMScrewdriver", 20, null),
        (PveService.Gear, "Инструменты", "CMWrench", 30, null),
        (PveService.Gear, "Инструменты", "CMWirecutter", 20, null),
        (PveService.Gear, "Инструменты", "CMMultitool", 80, new PveTraining(PveClass.Engineer)),
        (PveService.Gear, "Пояса", "CMBeltUtility", 100, null),
        (PveService.Gear, "Пояса", "RMCBeltConstruction", 160, new PveTraining(PveClass.Engineer)),
    ];
}
