using System.Collections.Generic;
using System.Linq;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server._RMCPvE;
using Content.Server.Storage.EntitySystems;
using Content.Shared._RMCPvE;
using Content.Shared.Inventory;
using Content.Shared.Storage;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.ContentPack;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Utility;
using Robust.UnitTesting;

namespace Content.IntegrationTests._RMC14;

public sealed class PveClassLoadoutTest : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    private EntityUid SpawnItem(string id) => SEntMan.SpawnEntity(id, SEntMan.GetCoordinates(PlayerCoords));
    private string Id(EntityUid item) => SEntMan.GetComponent<MetaDataComponent>(item).EntityPrototype!.ID;

    [Test]
    public async Task MercenaryKeepsLoadedBeltWithoutUniform()
    {
        var inventory = Server.System<InventorySystem>();
        await Server.WaitAssertion(() =>
        {
            var belt = SpawnItem("CMBeltMarine");
            Assert.That(HandSys.TryPickup(SPlayer, belt), Is.True);
            Assert.That(inventory.TryGetSlotEntity(SPlayer, "jumpsuit", out _), Is.False);
            Assert.That(inventory.CanEquip(SPlayer, belt, "belt", out _), Is.False, "Standard crew still need a uniform");
            SEntMan.EnsureComponent<PveClassComponent>(SPlayer);
            Assert.That(inventory.TryEquip(SPlayer, belt, "belt"), Is.True, "M276 before the uniform");
            var mag = SpawnItem("CMMagazineRifleM54C");
            Assert.That(Server.System<StorageSystem>().Insert(belt, mag, out _, out _), Is.True);
            Assert.That(inventory.TryEquip(SPlayer, SpawnItem("JumpsuitMarine"), "jumpsuit"), Is.True);
            Assert.That(inventory.TryUnequip(SPlayer, "jumpsuit"), Is.True);
            Assert.That(inventory.TryGetSlotEntity(SPlayer, "belt", out var worn), Is.True);
            Assert.That(worn, Is.EqualTo(belt));
            Assert.That(SEntMan.GetComponent<StorageComponent>(belt).Container.ContainedEntities.Single(), Is.EqualTo(mag));
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task StarterKeepsWornArmorAndNeverRefillsAMagazine(bool wearingArmor)
    {
        var shop = Server.System<PveRaidSystem>();
        var inventory = Server.System<InventorySystem>();
        var guns = Server.System<SharedGunSystem>();
        await Server.WaitAssertion(() =>
        {
            SEntMan.EnsureComponent<PveHubMapComponent>(MapData.MapUid);
            SEntMan.EnsureComponent<PveClassComponent>(SPlayer);
            var trader = SpawnItem("PveArms");
            var armor = EntityUid.Invalid;
            if (wearingArmor)
            {
                armor = SpawnItem("CMArmorM3Light");
                Assert.That(inventory.TryEquip(SPlayer, armor, "outerClothing"), Is.True);
            }
            void Issue() => shop.Loadouts(trader, SPlayer, "starter", "", new List<string[]>());
            Issue();
            EntityUid Slot(string slot)
            {
                Assert.That(inventory.TryGetSlotEntity(SPlayer, slot, out var item), Is.True, slot);
                return item!.Value;
            }
            if (wearingArmor)
                Assert.That(Slot("outerClothing"), Is.EqualTo(armor));
            else
                Assert.That(Id(Slot("outerClothing")), Is.EqualTo("CMArmorM3Medium"));
            Assert.That(Id(Slot("head")), Is.EqualTo("ArmorHelmetM10"));
            Assert.That(Id(Slot("ears")), Is.EqualTo("CMHeadsetAlpha"));
            Assert.That(Id(Slot("suitstorage")), Is.EqualTo("RMCWeaponRifleM54CStripped"));
            Assert.That(Id(Slot("belt")), Is.EqualTo("CMBeltMarine"));
            var belt = SEntMan.GetComponent<StorageComponent>(Slot("belt"));
            var spares = belt.Container.ContainedEntities.ToArray();
            Assert.That(spares.Select(Id), Is.EquivalentTo(Enumerable.Repeat("CMMagazineRifleM54C", 3)));
            var ammo = SEntMan.GetComponent<BallisticAmmoProviderComponent>(spares[0]);
            guns.SetBallisticUnspawned((spares[0], ammo), 2);
            var gear = inventory.GetHandOrInventoryEntities(SPlayer).ToArray();
            var pocket = SEntMan.GetComponent<StorageComponent>(Slot("outerClothing"));
            Assert.That(gear.Concat(pocket.Container.ContainedEntities).Select(Id), Does.Contain("RMCFlashlight"));
            Issue();
            Assert.That(inventory.GetHandOrInventoryEntities(SPlayer), Is.EquivalentTo(gear));
            Assert.That(belt.Container.ContainedEntities, Is.EquivalentTo(spares));
            Assert.That(ammo.Count, Is.EqualTo(2));
        });
    }

    [Test]
    public async Task OnlyConfirmedMissingStockIsChargedOnceForThisSpecialty()
    {
        var shop = Server.System<PveRaidSystem>();
        var storage = Server.System<StorageSystem>();
        var inventory = Server.System<InventorySystem>();
        var guns = Server.System<SharedGunSystem>();
        var files = Server.ResolveDependency<IResourceManager>().UserData;
        var directory = new ResPath($"/pve-loadouts/{ServerSession.UserId.UserId:N}");
        Assert.That(files.IsDir(directory), Is.False);
        try
        {
            await Server.WaitAssertion(() =>
            {
                SEntMan.EnsureComponent<PveHubMapComponent>(MapData.MapUid);
                var role = SEntMan.EnsureComponent<PveClassComponent>(SPlayer);
                role.Training = new(PveClass.Specialist, PveSpecialization.Scout);
                var trader = SpawnItem("PveArms");
                var bag = SpawnItem("CMBackpackMarine");
                Assert.That(inventory.TryEquip(SPlayer, bag, "back"), Is.True);
                var bills = SpawnItem("RMCSpaceCash1000");
                Assert.That(HandSys.TryPickup(SPlayer, bills), Is.True);
                const string magazine = "RMCMagazineRifleM4SPRA19";
                var first = SpawnItem(magazine);
                var spare = SpawnItem(magazine);
                Assert.That(storage.Insert(bag, first, out _, out _), Is.True);
                Assert.That(storage.Insert(bag, spare, out _, out _), Is.True);
                var ammo = SEntMan.GetComponent<BallisticAmmoProviderComponent>(first);
                guns.SetBallisticUnspawned((first, ammo), 3);
                var rows = new List<string[]>();
                void Order(string action, string value)
                {
                    rows.Clear();
                    shop.Loadouts(trader, SPlayer, action, value, rows);
                }
                string Preview()
                {
                    Order("loadout", "1");
                    var confirm = rows.Single(row => row[1] == "confirm");
                    Assert.That(confirm[0], Does.Contain("$100"));
                    return confirm[2];
                }
                Order("save-kit", "1");
                Order("loadout", "1");
                Assert.That(rows.Any(r => r[1] == "kit-complete"), Is.True);
                Assert.That(rows.Where(r => r[1] == "kit-item").Select(r => r[0]),
                    Is.EquivalentTo(new[] { "CMBackpackMarine", magazine }));
                SEntMan.DeleteEntity(spare);
                var old = Preview();
                Order("confirm", old + "0");
                Assert.That(Stack.GetCount(bills), Is.EqualTo(1000));
                old = Preview();
                role.Training = new(PveClass.Specialist, PveSpecialization.Sniper);
                Order("confirm", old);
                Order("loadout", "1");
                Assert.That(rows.Any(r => r[1] == "confirm"), Is.False);
                role.Training = new(PveClass.Specialist, PveSpecialization.Scout);
                var stale = Preview();
                var replacement = SpawnItem(magazine);
                Assert.That(storage.Insert(bag, replacement, out _, out _), Is.True);
                Order("confirm", stale);
                SEntMan.DeleteEntity(replacement);
                Assert.That(Stack.GetCount(bills), Is.EqualTo(1000));
                var quote = Preview();
                Stack.SetCount(bills, 99);
                Order("confirm", quote);
                Assert.That(Stack.GetCount(bills), Is.EqualTo(99));
                Stack.SetCount(bills, 1000);
                quote = Preview();
                Order("confirm", quote);
                var container = SEntMan.GetComponent<StorageComponent>(bag).Container;
                Assert.That(container.ContainedEntities.Select(Id), Is.EquivalentTo(new[] { magazine, magazine }));
                Assert.That(ammo.Count, Is.EqualTo(3));
                SEntMan.DeleteEntity(container.ContainedEntities.Single(item => item != first));
                Order("confirm", quote);
                Assert.That(container.ContainedEntities, Is.EquivalentTo(new[] { first }));
                Assert.That(Stack.GetCount(bills), Is.EqualTo(900));

                // The helmet fits, the rifle does not. Roll back the helmet and keep the cash.
                var helmet = SpawnItem("ArmorHelmetM10");
                Assert.That(inventory.TryEquip(SPlayer, helmet, "head"), Is.True);
                var rifle = SpawnItem("WeaponRifleM4SPRCustom");
                Assert.That(HandSys.TryPickupAnyHand(SPlayer, rifle), Is.True);
                Order("save-kit", "2");
                SEntMan.DeleteEntity(rifle);
                SEntMan.DeleteEntity(helmet);
                var blocker = SpawnItem("CMArmorM3Heavy");
                Assert.That(HandSys.TryPickupAnyHand(SPlayer, blocker), Is.True);
                Order("loadout", "2");
                var batch = rows.Single(r => r[1] == "confirm");
                Assert.That(batch[0], Does.Contain("$750"));
                Order("confirm", batch[2]);
                Assert.That(inventory.TryGetSlotEntity(SPlayer, "head", out _), Is.False);
                Assert.That(Stack.GetCount(bills), Is.EqualTo(900));
                Assert.That(container.ContainedEntities, Is.EquivalentTo(new[] { first }));
                Assert.That(HandSys.EnumerateHeld(SPlayer), Is.EquivalentTo(new[] { bills, blocker }));
            });
        }
        finally
        {
            if (files.IsDir(directory))
                files.Delete(directory);
        }
    }
}
