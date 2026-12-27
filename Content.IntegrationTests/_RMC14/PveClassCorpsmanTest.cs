using System;
using System.Linq;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server._RMCPvE;
using Content.Server.Stack;
using Content.Shared._RMC14.Marines.Skills;
using Content.Shared._RMC14.Medical.HUD.Events;
using Content.Shared._RMC14.Medical.IV;
using Content.Shared._RMC14.Medical.Stasis;
using Content.Shared._RMCPvE;
using Content.Shared.Buckle;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Explosion.Components;
using Content.Shared.FixedPoint;
using Content.Shared.Foldable;
using Content.Shared.Inventory;
using Content.Shared.Storage;
using Content.Shared.Storage.EntitySystems;
using Robust.Shared.ContentPack;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;
using Robust.UnitTesting;

namespace Content.IntegrationTests._RMC14;

public sealed class PveClassCorpsmanTest : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    [Test]
    public async Task MedicalStockPaysOnlyForRemainingSupplies()
    {
        var stash = Server.System<PveStashSystem>();
        var shop = Server.System<PveRaidSystem>();
        var solutions = Server.System<SharedSolutionContainerSystem>();
        var stacks = Server.System<StackSystem>();
        await Server.WaitAssertion(() =>
        {
            EntityUid SpawnItem(string id) => SEntMan.SpawnEntity(id, SEntMan.GetCoordinates(PlayerCoords));
            Assert.That(HandSys.TryPickup(SPlayer, SpawnItem("RMCSpaceCash1000")), Is.True);
            var role = SEntMan.EnsureComponent<PveClassComponent>(SPlayer);
            role.Training = new(PveClass.Rifleman);
            Assert.That(shop.Buy(SPlayer, PveService.Med, "CMBloodPackFull"), Is.False);
            Assert.That(stash.Cash(SPlayer).Sum(c => c.Comp.Count), Is.EqualTo(1000));
            role.Training = new(PveClass.Corpsman);
            SEntMan.Dirty(SPlayer, role);
            Assert.That(shop.Buy(SPlayer, PveService.Med, "CMBloodPackFull"), Is.True);
            var pack = HandSys.EnumerateHeld(SPlayer).Single(uid => SEntMan.HasComponent<BloodPackComponent>(uid));
            var full = shop.ResaleValue(pack);
            Assert.That(full, Is.EqualTo(90));
            var blood = SEntMan.GetComponent<BloodPackComponent>(pack);
            blood.AttachedTo = SPlayer;
            Assert.That(stash.Supported(pack), Is.False);
            blood.AttachedTo = null;
            Assert.That(solutions.TryGetSolution(pack, "pack", out var source, out _), Is.True);
            solutions.SplitSolution(source!.Value, FixedPoint2.New(150));
            Assert.That(stash.Supported(pack), Is.True);
            Assert.That(shop.ResaleValue(pack), Is.EqualTo(full / 2));
            Assert.That(solutions.TryAddReagent(source!.Value, "Water", FixedPoint2.New(1)), Is.True);
            Assert.That(stash.Supported(pack), Is.False);

            var kit = SpawnItem("RMCStandardAidKitFilledPVE");
            var contents = SEntMan.GetComponent<StorageComponent>(kit).Container.ContainedEntities;
            var initial = shop.ResaleValue(kit);
            Assert.That(initial, Is.EqualTo(PveClassEquipment.CorpsmanStock.Single(row => row.Id == "RMCStandardAidKitFilledPVE").Price / 2));
            var trauma = contents.First(uid => SEntMan.GetComponent<MetaDataComponent>(uid).EntityPrototype?.ID == "CMTraumaKit10");
            var pen = contents.Single(uid => SEntMan.GetComponent<MetaDataComponent>(uid).EntityPrototype?.ID == "CMDexalinPlusAutoInjector");
            var loss = shop.ResaleValue(trauma) / 2 + shop.ResaleValue(pen) / 3;
            stacks.SetCount(trauma, 5);
            Assert.That(solutions.TryGetSolution(pen, "pen", out var dose, out _), Is.True);
            solutions.SplitSolution(dose!.Value, FixedPoint2.New(1));
            Assert.That(stash.Supported(kit), Is.True);
            Assert.That(shop.ResaleValue(kit), Is.EqualTo(initial - loss));
            SEntMan.EnsureComponent<ActiveTimerTriggerComponent>(pen);
            Assert.That(stash.Supported(kit), Is.False);
            Assert.That(shop.ResaleValue(SpawnItem("CMFirstAidKitFilled")), Is.EqualTo(500));

            var antidotes = SpawnItem("CMToxinAidKitFilled");
            var bottle = SEntMan.GetComponent<StorageComponent>(antidotes).StoredItems.Keys
                .Single(uid => SEntMan.HasComponent<StorageComponent>(uid));
            var pills = SEntMan.GetComponent<StorageComponent>(bottle).StoredItems;
            Assert.That(pills.Count, Is.EqualTo(16));
            Assert.That(stash.Supported(antidotes), Is.True);
            Assert.That(shop.ResaleValue(antidotes), Is.EqualTo(500));
            SEntMan.DeleteEntity(pills.Keys.First());
            Assert.That(stash.Supported(antidotes), Is.True);
            Assert.That(shop.ResaleValue(antidotes), Is.EqualTo(480));
        });
    }

    [Test]
    public async Task LockerPreservesPartialDosesAndStasisTime()
    {
        var stash = Server.System<PveStashSystem>();
        var shop = Server.System<PveRaidSystem>();
        var solutions = Server.System<SharedSolutionContainerSystem>();
        var files = Server.ResolveDependency<IResourceManager>().UserData;
        var directory = new ResPath($"/pve-stash/{ServerSession.UserId.UserId:N}");
        Assert.That(files.IsDir(directory), Is.False);
        try
        {
            await Server.WaitAssertion(() =>
            {
                SEntMan.EnsureComponent<PveHubMapComponent>(MapData.MapUid);
                SEntMan.EnsureComponent<PveClassComponent>(SPlayer).Training = new(PveClass.Corpsman);
                var coords = SEntMan.GetCoordinates(PlayerCoords);
                EntityUid Store(EntityUid item)
                {
                    Assert.That(HandSys.TryPickup(SPlayer, item), Is.True);
                    Assert.That(stash.Execute(SPlayer, ["put"], ServerSession, _ => { }), Is.True);
                    Assert.That(SEntMan.EntityExists(item), Is.False);
                    var key = Guid.Empty;
                    Assert.That(stash.Execute(SPlayer, ["list"], ServerSession, _ => { },
                        (entry, _, _) => key = entry), Is.True);
                    Assert.That(stash.Execute(SPlayer, ["take", key.ToString("N")], ServerSession, _ => { }), Is.True);
                    return HandSys.GetActiveItem(SPlayer)!.Value;
                }

                var pen = SEntMan.SpawnEntity("CMEpinephrineAutoInjector", coords);
                Assert.That(solutions.TryGetSolution(pen, "pen", out var source, out _), Is.True);
                solutions.SplitSolution(source!.Value, FixedPoint2.New(5.25));
                var restored = Store(pen);
                Assert.That(solutions.TryGetSolution(restored, "pen", out _, out var liquid), Is.True);
                Assert.That(liquid!.GetTotalPrototypeQuantity("CMEpinephrine"), Is.EqualTo(FixedPoint2.New(10.5)));
                Assert.That(shop.ResaleValue(restored), Is.EqualTo(50));
                SEntMan.DeleteEntity(restored);

                var bag = SEntMan.SpawnEntity("CMStasisBagFolded", coords);
                var folds = Server.System<FoldableSystem>();
                var storage = Server.System<SharedEntityStorageSystem>();
                var fold = SEntMan.GetComponent<FoldableComponent>(bag);
                SEntMan.RemoveComponent<PveHubMapComponent>(MapData.MapUid);
                Assert.That(folds.TrySetFolded(bag, fold, false), Is.True);
                var patient = SEntMan.SpawnEntity("MobHuman", coords);
                Assert.That(storage.Insert(patient, bag), Is.True);
                Server.System<CMStasisBagSystem>().Update(600f);
                Assert.That(storage.Remove(patient, bag), Is.True);
                SEntMan.DeleteEntity(patient);
                Assert.That(folds.TrySetFolded(bag, fold, true), Is.True);
                SEntMan.EnsureComponent<PveHubMapComponent>(MapData.MapUid);
                var recovered = Store(bag);
                Assert.That(SEntMan.GetComponent<CMStasisBagComponent>(recovered).StasisLeft, Is.EqualTo(TimeSpan.FromMinutes(5)));
                Assert.That(shop.ResaleValue(recovered), Is.EqualTo(60));
                SEntMan.DeleteEntity(recovered);
            });
        }
        finally
        {
            if (files.IsDir(directory))
                files.Delete(directory);
        }
    }

    [Test]
    public async Task MedicalHudChecksWearerAndStopsScanningAfterRemoval()
    {
        var inventory = Server.System<InventorySystem>();
        var skills = Server.System<SkillsSystem>();
        await Server.WaitAssertion(() =>
        {
            var role = SEntMan.EnsureComponent<PveClassComponent>(SPlayer);
            var glasses = SEntMan.SpawnEntity("RMCGlassesMedicalHUDGlasses", SEntMan.GetCoordinates(PlayerCoords));
            EntProtoId<SkillDefinitionComponent> medical = "RMCSkillMedical";
            skills.SetSkill(SPlayer, medical, 2);
            role.Training = new(PveClass.Rifleman);
            Assert.That(inventory.TryEquip(SPlayer, glasses, "eyes"), Is.False);
            role.Training = new(PveClass.Corpsman);
            SEntMan.Dirty(SPlayer, role);
            Assert.That(inventory.TryEquip(SPlayer, glasses, "eyes"), Is.True);
            var scan = new HolocardScanEvent(false, SlotFlags.EYES);
            SEntMan.EventBus.RaiseLocalEvent(SPlayer, ref scan);
            Assert.That(scan.CanScan, Is.True);
            Assert.That(inventory.TryUnequip(SPlayer, "eyes"), Is.True);
            scan = new HolocardScanEvent(false, SlotFlags.EYES);
            SEntMan.EventBus.RaiseLocalEvent(SPlayer, ref scan);
            Assert.That(scan.CanScan, Is.False);
            Assert.That(Server.System<PveStashSystem>().Supported(glasses), Is.True);
        });
    }

    [Test]
    public async Task EvacuationEquipmentCannotCarryPlayersInHub()
    {
        var stash = Server.System<PveStashSystem>();
        var folds = Server.System<FoldableSystem>();
        var buckle = Server.System<SharedBuckleSystem>();
        var storage = Server.System<SharedEntityStorageSystem>();
        await Server.WaitAssertion(() =>
        {
            foreach (var id in new[] { "CMRollerBedSpawnFolded", "CMPortableSurgicalBedSpawnFolded", "CMBodyBagFolded", "CMStasisBagFolded" })
            {
                var item = SEntMan.SpawnEntity(id, SEntMan.GetCoordinates(TargetCoords));
                var fold = SEntMan.GetComponent<FoldableComponent>(item);
                Assert.That(stash.Supported(item), Is.True, id);
                Assert.That(folds.TrySetFolded(item, fold, false), Is.True, id);
                Assert.That(stash.Supported(item), Is.False, id);
                SEntMan.EnsureComponent<PveHubMapComponent>(MapData.MapUid);
                if (id is "CMBodyBagFolded" or "CMStasisBagFolded")
                {
                    Assert.That(storage.CanInsert(SPlayer, item), Is.False, id);
                    Assert.That(storage.Insert(SPlayer, item), Is.False, id);
                }
                else
                    Assert.That(buckle.TryBuckle(SPlayer, SPlayer, item, popup: false), Is.False, id);
                Assert.That(folds.TrySetFolded(item, fold, true), Is.True, id);
                Assert.That(folds.TrySetFolded(item, fold, false), Is.False, id);
                SEntMan.RemoveComponent<PveHubMapComponent>(MapData.MapUid);
                SEntMan.DeleteEntity(item);
            }
        });
    }
}
