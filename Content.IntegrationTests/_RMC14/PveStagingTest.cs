using System;
using System.Collections.Generic;
using System.IO;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using System.Linq;
using System.Numerics;
using Content.Client.GameTicking.Managers;
using Content.Client.Lobby.UI;
using Content.Server._RMC14.Rules.DistressSignal;
using Content.Server._RMCPvE;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Temperature.Components;
using Content.Shared.Atmos;
using Content.Server.Database;
using Content.Server.Explosion.EntitySystems;
using Content.Server.GameTicking;
using Content.Server.Ghost.Roles;
using Content.Server.Ghost.Roles.Components;
using Content.Server.Maps;
using Content.Server.Mind;
using Content.Server.NPC.Components;
using Content.Shared.Maps;
using Content.Shared._RMCPvE;
using Content.Shared.UserInterface;
using Content.Shared.Physics;
using Content.Server.Roles.Jobs;
using Content.Server.Station.Systems;
using Content.Server.Storage.EntitySystems;
using Content.Server.Strip;
using Content.Server.Voting.Managers;
using Content.Shared._RMC14.Weapons.Ranged.Ammo.BulletBox;
using Content.Shared._RMC14.Attachable.Components;
using Content.Shared._RMC14.Attachable.Systems;
using Content.Shared._RMC14.CCVar;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Weapons.Melee;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.Containers;
using Content.Shared._RMC14.Rules;
using Content.Shared._RMC14.Stamina;
using Content.Shared._RMC14.Xenonids.Hive;
using Content.Shared._RMC14.Xenonids.JoinXeno;
using Content.Shared.Actions.Events;
using Content.Shared.CCVar;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.FixedPoint;
using Content.Shared.CombatMode;
using Content.Shared.Damage;
using Content.Shared.Explosion.Components;
using Content.Shared.GameTicking;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Inventory;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared._RMC14.ParaDrop;
using Content.Shared.Preferences;
using Content.Shared.Humanoid;
using Content.Shared._RMC14.TacticalMap;
using Robust.Shared.IoC;
using Content.Shared.Pulling.Events;
using Content.Shared.Roles;
using Content.Shared.Stacks;
using Content.Shared.Storage;
using Content.Shared.Strip.Components;
using Robust.Shared.Configuration;
using Robust.Shared.Console;
using Robust.Shared.ContentPack;
using Robust.Shared.GameObjects;
using Robust.Shared.Localization;
using Robust.Shared.Input;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Content.Shared.Light.Components;
using Content.Shared.Light.EntitySystems;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;
using Robust.UnitTesting;

namespace Content.IntegrationTests._RMC14;

[TestFixture]
public sealed partial class PveStagingTest
{
    private static readonly ProtoId<JobPrototype> Rifleman = "CMRifleman";

    [Test]
    public async Task CrashRecovery()
    {
        var root = Environment.GetEnvironmentVariable("PVE_CRASH_DIR");
        if (root == null)
            Assert.Ignore("Run in an isolated testhost with persistent UserData");

        await using var pair = await PoolManager.GetServerClient(new PoolSettings
        {
            Destructive = true, InLobby = true, Map = string.Empty,
        });
        var server = pair.Server;
        var votes = server.ResolveDependency<IVoteManager>();
        var resources = server.ResolveDependency<IResourceManager>();
        var ticker = server.System<GameTicker>();
        var host = server.ResolveDependency<IConsoleHost>();
        var cfg = server.ResolveDependency<IConfigurationManager>();
        await server.WaitPost(() =>
        {
            server.System<PveRaidSystem>().TrainingEnabled = true;
            // Pool servers default to volatile UserData. Mount the engine's real disk provider.
            resources.GetType().GetMethod("Initialize", [typeof(string), typeof(bool), typeof(ResPath[])])!
                .Invoke(resources, [root!, true, Array.Empty<ResPath>()]);
            using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "pve.toml"));
            cfg.LoadFromTomlStream(file);
            ticker.SetGamePreset(cfg.GetCVar(CCVars.GameLobbyDefaultPreset));
            foreach (var vote in votes.ActiveVotes.ToArray())
                vote.Cancel();
            votes.Update();
        });
        // The pool otherwise generates a new account for every process.
        var account = new Robust.Shared.Network.NetUserId(Guid.Parse("f2677935-3ff2-4662-814d-984a542b1ef9"));
        ((System.Collections.Generic.IDictionary<string, Robust.Shared.Network.NetUserId>)server.DummyUsers).Add("Recovery", account);
        var player = await server.AddDummySession("Recovery");
        await pair.RunTicksSync(5);
        await pair.SetJobPriority(Rifleman, JobPriority.High, account);
        await server.WaitPost(() => ticker.ToggleReadyAll(true));
        await pair.WaitCommand("startround");
        var user = player.AttachedEntity!.Value;
        void BoardAtHub()
        {
            var deck = server.EntMan.GetComponent<TransformComponent>(user).ParentUid;
            server.System<SharedTransformSystem>().SetCoordinates(user, new EntityCoordinates(deck, 24.5f, 24.5f));
        }
        var hands = server.System<SharedHandsSystem>();
        var stacks = server.System<SharedStackSystem>();
        var files = resources.UserData;
        var directory = new ResPath($"/pve-stash/{account.UserId:N}");
        var phase = Environment.GetEnvironmentVariable("PVE_CRASH_PHASE");
        var containers = server.System<SharedContainerSystem>();
        var attachments = server.System<AttachableHolderSystem>();
        var guns = server.System<SharedGunSystem>();
        EntityUid Magazine(EntityUid gun) => containers.GetContainer(gun, "gun_magazine").ContainedEntities.Single();
        EntityUid Underbarrel(EntityUid gun) => containers.GetContainer(gun, "rmc-aslot-underbarrel").ContainedEntities.Single();
        void LoadRound(EntityUid gun, string proto)
        {
            var module = server.EntMan.HasComponent<BallisticAmmoProviderComponent>(gun) ? gun : Underbarrel(gun);
            var round = server.EntMan.SpawnEntity(proto, server.EntMan.GetComponent<TransformComponent>(user).Coordinates);
            Assert.That(guns.TryAmmoInsert(module, server.EntMan.GetComponent<BallisticAmmoProviderComponent>(module),
                round, user, gun, 0), Is.True, proto);
        }
        void CheckRounds(EntityUid gun, params string[] expected)
        {
            var module = server.EntMan.HasComponent<BallisticAmmoProviderComponent>(gun) ? gun : Underbarrel(gun);
            var ammo = new GetAmmoCountEvent();
            server.EntMan.EventBus.RaiseLocalEvent(module, ref ammo);
            Assert.That(ammo.Count, Is.EqualTo(expected.Length));
            var take = new TakeAmmoEvent(expected.Length, [], server.EntMan.GetComponent<TransformComponent>(user).Coordinates, null);
            server.EntMan.EventBus.RaiseLocalEvent(module, take);
            Assert.That(take.Ammo.Select(a => server.EntMan.GetComponent<MetaDataComponent>(a.Entity!.Value).EntityPrototype?.ID), Is.EqualTo(expected));
            foreach (var round in take.Ammo)
                server.EntMan.DeleteEntity(round.Entity!.Value);
        }
        void CheckWeapon(EntityUid gun, EntityUid spare)
        {
            Assert.That(server.EntMan.GetComponent<MetaDataComponent>(Magazine(gun)).EntityPrototype?.ID, Is.EqualTo("RMCMagazinePistolM1984AP"));
            var round = containers.GetContainer(gun, "rmc_gun_chamber").ContainedEntities.Single();
            Assert.That(server.EntMan.GetComponent<MetaDataComponent>(round).EntityPrototype?.ID, Is.EqualTo("CMCartridgePistol9mm"));
            var holder = server.EntMan.GetComponent<AttachableHolderComponent>(gun);
            foreach (var (slot, proto) in new[] { ("rmc-aslot-rail", "RMCAttachmentS5RedDotSight"), ("rmc-aslot-barrel", "RMCAttachmentSuppressor"), ("rmc-aslot-underbarrel", "RMCAttachmentLaserSight") })
            {
                Assert.That(attachments.TryGetAttachable((gun, holder), slot, out var mod), Is.True);
                Assert.That(server.EntMan.GetComponent<MetaDataComponent>(mod.Owner).EntityPrototype?.ID, Is.EqualTo(proto));
            }
            foreach (var (mag, count) in new[] { (Magazine(gun), 5), (spare, 9) })
            {
                var ammo = new GetAmmoCountEvent();
                server.EntMan.EventBus.RaiseLocalEvent(mag, ref ammo);
                Assert.That(ammo.Count, Is.EqualTo(count));
            }
        }
        await server.WaitPost(() =>
        {
            var shell = new ConsoleShell(host, player, false);
            void Stash(params string[] args) => host.AvailableCommands["pvestash"].Execute(shell, string.Join(" ", args), args);
            if (phase == "start")
            {
                var rifle = server.EntMan.SpawnEntity("RMCWeaponRifleM54CFilled", server.EntMan.GetComponent<TransformComponent>(user).Coordinates);
                var rifleHolder = server.EntMan.GetComponent<AttachableHolderComponent>(rifle);
                var brake = server.EntMan.SpawnEntity("RMCAttachmentExtendedCompensator", server.EntMan.GetComponent<TransformComponent>(user).Coordinates);
                Assert.That(attachments.Attach((rifle, rifleHolder), brake, user), Is.True);
                LoadRound(rifle, "CMGrenadeSmoke");
                LoadRound(rifle, "CMGrenadeHighExplosive");
                var rifleMag = Magazine(rifle);
                guns.SetBallisticUnspawned((rifleMag, server.EntMan.GetComponent<BallisticAmmoProviderComponent>(rifleMag)), 0);
                Assert.That(hands.TryPickup(user, rifle), Is.True);
                Stash("put");
                Assert.That(hands.GetActiveItem(user), Is.Null, "Store M54C");
                var file = files.DirectoryEntries(directory).Single(f => f.EndsWith(".yml"));
                Stash("take", Path.GetFileNameWithoutExtension(file));
                var restored = hands.GetActiveItem(user)!.Value;
                var empty = new GetAmmoCountEvent();
                server.EntMan.EventBus.RaiseLocalEvent(Magazine(restored), ref empty);
                Assert.That(empty.Count, Is.Zero);
                var muzzle = containers.GetContainer(restored, "rmc-aslot-barrel").ContainedEntities.Single();
                Assert.That(server.EntMan.GetComponent<MetaDataComponent>(muzzle).EntityPrototype?.ID, Is.EqualTo("RMCAttachmentExtendedCompensator"));
                foreach (var slot in new[] { "rmc-aslot-stock", "rmc-aslot-underbarrel" })
                    Assert.That(containers.GetContainer(restored, slot).Count, Is.EqualTo(1));
                CheckRounds(restored, "CMGrenadeHighExplosive", "CMGrenadeSmoke");
                server.EntMan.DeleteEntity(restored);

                var coords = server.EntMan.GetComponent<TransformComponent>(user).Coordinates;
                EntityUid Withdraw(EntityUid target)
                {
                    var id = server.EntMan.GetComponent<MetaDataComponent>(target).EntityPrototype!.ID;
                    Assert.That(hands.TryPickup(user, target), Is.True, id);
                    Stash("put");
                    var entry = files.DirectoryEntries(directory).Single(f => f.EndsWith(".yml"));
                    Stash("take", Path.GetFileNameWithoutExtension(entry));
                    var result = hands.GetActiveItem(user)!.Value;
                    Assert.That(server.EntMan.GetComponent<MetaDataComponent>(result).EntityPrototype?.ID, Is.EqualTo(id));
                    return result;
                }

                foreach (var id in new[] { "CMCartridgePistol9mm", "CMCartridgeRifle10x24mmAP", "CMCartridge10x20mm", "CMShellShotgunBuckshot1" })
                    server.EntMan.DeleteEntity(Withdraw(server.EntMan.SpawnEntity(id, coords)));

                foreach (var (carrier, contentsId) in new[]
                {
                    ("RMCPouchMagazineLarge", "CMMagazineRifleM54C"),
                    ("RMCPouchMagazinePistolLarge", "CMMagazinePistolM1984"),
                    ("RMCPouchShotgunLarge", "CMShellShotgunBuckshot"),
                    ("RMCPouchMedical", "CMGauze10"),
                    ("RMCPouchGeneralLarge", "CMGauze10"),
                    ("CMBeltMedical", "CMTraumaKit10"),
                    ("CMSatchelMarineIntel", "CMGauze10"),
                    ("CMBackpackMarine", "PveSalvageLedger"),
                    ("CMBeltMarine", "CMMagazineRifleM54C"),
                    ("RMCPouchMagazine", "CMMagazinePistolM1984"),
                    ("RMCM276ShotgunShellLoadingRig", "CMShellShotgunSlugs"),
                })
                {
                    var carrierItem = server.EntMan.SpawnEntity(carrier, coords);
                    var packedItem = server.EntMan.SpawnEntity(contentsId, coords);
                    Assert.That(server.System<StorageSystem>().Insert(carrierItem, packedItem, out _, out _), Is.True, carrier);
                    var returnedBag = Withdraw(carrierItem);
                    var restoredItem = server.EntMan.GetComponent<StorageComponent>(returnedBag).StoredItems.Keys.Single();
                    Assert.That(server.EntMan.GetComponent<MetaDataComponent>(restoredItem).EntityPrototype!.ID, Is.EqualTo(contentsId));
                    server.EntMan.DeleteEntity(returnedBag);
                }

                var boxes = server.System<BulletBoxSystem>();
                foreach (var (id, left) in new[] { ("RMCBoxBulletsRifleAP", 37), ("RMCBoxBulletsSMG", 0), ("RMCBoxBulletsPistolEmpty", 13) })
                {
                    var supply = server.EntMan.SpawnEntity(id, coords);
                    Assert.That(boxes.TrySetAmount((supply, server.EntMan.GetComponent<BulletBoxComponent>(supply)), left), Is.True);
                    var loaded = Withdraw(supply);
                    Entity<BulletBoxComponent> saved = (loaded, server.EntMan.GetComponent<BulletBoxComponent>(loaded));
                    if (left > 0)
                        Assert.That(boxes.TryConsume(saved, left), Is.True);
                    Assert.That(boxes.TryConsume(saved, 1), Is.False, id);
                    server.EntMan.DeleteEntity(loaded);
                }

                foreach (var kind in new[] { "Buckshot", "Slugs", "Incendiary", "Beanbag", "Flechette", "IncendiaryBuckshot" })
                {
                    var carton = server.EntMan.SpawnEntity("RMCBoxShotgun" + kind, coords);
                    var piles = server.EntMan.GetComponent<StorageComponent>(carton).StoredItems.Keys.ToArray();
                    stacks.SetCount(piles[0], 2);
                    server.EntMan.DeleteEntity(piles[1]);
                    var loaded = Withdraw(carton);
                    var saved = server.EntMan.GetComponent<StorageComponent>(loaded).StoredItems.Keys;
                    Assert.That(saved.Select(p => stacks.GetCount(p)), Is.EquivalentTo(new[] { 2, 5, 5, 5 }), kind);
                    server.EntMan.DeleteEntity(loaded);
                }

                var stripped = server.EntMan.SpawnEntity("RMCWeaponRifleM54CStripped", coords);
                var shotgun = server.EntMan.SpawnEntity("RMCAttachmentU7UnderbarrelShotgun", coords);
                Assert.That(attachments.Attach((stripped, server.EntMan.GetComponent<AttachableHolderComponent>(stripped)), shotgun, user), Is.True);
                guns.SetBallisticUnspawned((shotgun, server.EntMan.GetComponent<BallisticAmmoProviderComponent>(shotgun)), 1);
                LoadRound(stripped, "CMShellShotgunBuckshot");
                Assert.That(hands.TryPickup(user, stripped), Is.True);
                Stash("put");
                var shotgunFile = files.DirectoryEntries(directory).Single(f => f.EndsWith(".yml"));
                Stash("take", Path.GetFileNameWithoutExtension(shotgunFile));
                var returned = hands.GetActiveItem(user)!.Value;
                CheckRounds(returned, "CMShellShotgunBuckshot", "CMShellShotgunBuckshot");
                server.EntMan.DeleteEntity(returned);

                var solutions = server.System<SharedSolutionContainerSystem>();
                foreach (var (module, tank, reagent, remaining) in new[]
                {
                    ("RMCAttachmentMiniFlamethrower", "rmc_flamer_tank", "RMCNapalmUT", 17),
                    ("RMCAttachmentMiniFlamethrower", "rmc_flamer_tank", "WeldingFuel", 9),
                    ("RMCAttachmentUnderbarrelExtinguisher", "spray", "Water", 35),
                    ("RMCAttachmentUnderbarrelExtinguisher", "spray", "Water", 0),
                })
                {
                    var gun = server.EntMan.SpawnEntity("RMCWeaponRifleM54CStripped", coords);
                    var part = server.EntMan.SpawnEntity(module, coords);
                    Assert.That(attachments.Attach((gun, server.EntMan.GetComponent<AttachableHolderComponent>(gun)), part, user), Is.True, module);
                    Assert.That(solutions.TryGetSolution(part, tank, out var source, out var fluid), Is.True);
                    var amount = FixedPoint2.New(remaining);
                    if (reagent == "WeldingFuel")
                    {
                        solutions.SplitSolution(source!.Value, fluid!.Volume);
                        Assert.That(solutions.TryAddReagent(source.Value, reagent, amount), Is.True);
                    }
                    else
                        solutions.SplitSolution(source!.Value, fluid!.Volume - amount);
                    Assert.That(hands.TryPickup(user, gun), Is.True);
                    Stash("put");
                    var entry = files.DirectoryEntries(directory).Single(f => f.EndsWith(".yml"));
                    Stash("take", Path.GetFileNameWithoutExtension(entry));
                    var loaded = hands.GetActiveItem(user)!.Value;
                    Assert.That(solutions.TryGetSolution(Underbarrel(loaded), tank, out _, out var contentsAfter), Is.True);
                    Assert.That(contentsAfter!.Volume, Is.EqualTo(amount), module);
                    Assert.That(contentsAfter.GetTotalPrototypeQuantity(reagent), Is.EqualTo(amount), reagent);
                    server.EntMan.DeleteEntity(loaded);
                }

                foreach (var (model, rail, barrel, under) in new[]
                {
                    ("CMWeaponPistolM1984", "RMCAttachmentS5MicroRedDotSight", "RMCAttachmentSuppressorCompact", "RMCAttachmentBurstFireAssembly"),
                    ("CMWeaponPistolM1984", "RMCAttachmentRailFlashlight", "RMCAttachmentRecoilCompensator", "RMCAttachmentLaserSight"),
                    ("RMCWeaponRifleM54CStripped", "RMCAttachmentS84xTelescopicScope", "RMCAttachmentBarrelCharger", "RMCAttachmentBipod"),
                    ("RMCWeaponRifleM54CStripped", "RMCAttachmentS42xTelescopicMiniscope", "RMCM5Bayonet", "RMCAttachmentGyroscopicStabilizer"),
                    ("RMCWeaponRifleM54CStripped", "RMCAttachmentMagneticHarness", "RMCAttachmentSuppressor", "RMCAttachmentFlashlightGrip"),
                })
                {
                    var gun = server.EntMan.SpawnEntity(model, coords);
                    var holder = server.EntMan.GetComponent<AttachableHolderComponent>(gun);
                    var modules = new[] { ("rmc-aslot-rail", rail), ("rmc-aslot-barrel", barrel), ("rmc-aslot-underbarrel", under) };
                    foreach (var (slot, proto) in modules)
                        Assert.That(attachments.Attach((gun, holder), server.EntMan.SpawnEntity(proto, coords), user, slot), Is.True, proto);
                    Assert.That(hands.TryPickup(user, gun), Is.True);
                    Stash("put");
                    var entry = files.DirectoryEntries(directory).Single(f => f.EndsWith(".yml"));
                    Stash("take", Path.GetFileNameWithoutExtension(entry));
                    var loaded = hands.GetActiveItem(user)!.Value;
                    foreach (var (slot, proto) in modules)
                    {
                        var module = containers.GetContainer(loaded, slot).ContainedEntities.Single();
                        Assert.That(server.EntMan.GetComponent<MetaDataComponent>(module).EntityPrototype?.ID, Is.EqualTo(proto));
                    }
                    server.EntMan.DeleteEntity(loaded);
                }
                foreach (var model in new[] { "WeaponShotgunM42A1", "WeaponShotgunM42A2", "RMCWeaponShotgunM42A2Filled" })
                {
                    var pump = server.EntMan.SpawnEntity(model, coords);
                    var filled = model == "RMCWeaponShotgunM42A2Filled";
                    if (filled)
                        guns.SetBallisticUnspawned((pump, server.EntMan.GetComponent<BallisticAmmoProviderComponent>(pump)), 1);
                    else
                        LoadRound(pump, "CMShellShotgunBuckshot");
                    LoadRound(pump, "CMShellShotgunSlugs");
                    Assert.That(hands.TryPickup(user, pump), Is.True);
                    Stash("put");
                    var entry = files.DirectoryEntries(directory).Single(f => f.EndsWith(".yml"));
                    Stash("take", Path.GetFileNameWithoutExtension(entry));
                    var loaded = hands.GetActiveItem(user)!.Value;
                    Assert.That(server.EntMan.GetComponent<MetaDataComponent>(loaded).EntityPrototype?.ID, Is.EqualTo(model));
                    CheckRounds(loaded, "CMShellShotgunSlugs", "CMShellShotgunBuckshot");
                    server.EntMan.DeleteEntity(loaded);
                }
                var slots = server.System<ItemSlotsSystem>();
                foreach (var (weapon, magazine, cartridge, capacity) in new[]
                {
                    ("WeaponSMGM63", "CMMagazineSMGM63", "CMCartridge10x20mm", 48),
                    ("WeaponSMGM63", "CMMagazineSMGM63AP", "CMCartridge10x20mmAP", 48),
                    ("WeaponSMGM63", "CMMagazineSMGM63Ext", "CMCartridge10x20mm", 72),
                    ("WeaponSMGM63", "RMCMagazineSMGM63Rubber", "RMCCartridge10x20mmRubber", 48),
                    ("WeaponSMGM63", "RMCMagazineSMGM63HEAP", "RMCCartridge10x20mmHEAP", 48),
                    ("WeaponSMGM63", "RMCMagazineSMGM63WP", "RMCCartridge10x20mmWP", 48),
                    ("WeaponSMGM63", "RMCMagazineSMGM63Incendiary", "RMCCartridge10x20mmIncendiary", 48),
                    ("CMWeaponPistolM1984Empty", "RMCMagazinePistolM1984AP", "CMCartridgePistolM77AP", 12),
                    ("CMWeaponPistolM1984Empty", "RMCMagazinePistolM1984HP", "RMCCartridgePistol9mmHP", 12),
                    ("CMWeaponPistolM1984Empty", "RMCMagazinePistolM1984Rubber", "RMCCartridgePistol9mmRubber", 12),
                    ("RMCWeaponRifleM54C", "CMMagazineRifleM54CAP", "CMCartridgeRifle10x24mmAP", 40),
                    ("RMCWeaponRifleM54C", "RMCMagazineRifleM54CIncendiary", "RMCCartridgeRifle10x24mmIncendiary", 40),
                    ("RMCWeaponRifleM54C", "RMCMagazineRifleM54CHEAP", "RMCCartridgeRifle10x24mmHEAP", 40),
                    ("RMCWeaponRifleM54C", "RMCMagazineRifleM54CWP", "RMCCartridgeRifle10x24mmWP", 40),
                    ("RMCWeaponRifleM54C", "CMMagazineRifleM54CExt", "CMCartridgeRifle10x24mm", 60),
                })
                {
                    var gun = server.EntMan.SpawnEntity(weapon, coords);
                    var mag = server.EntMan.SpawnEntity(magazine, coords);
                    Assert.That(slots.TryInsert(gun, "gun_magazine", mag, null), Is.True, magazine);
                    Assert.That(slots.TryEject(gun, "gun_magazine", null, out _), Is.True);
                    Assert.That(slots.TryInsert(gun, "gun_magazine", mag, null), Is.True);
                    Assert.That(hands.TryPickup(user, gun), Is.True);
                    Stash("put");
                    var entry = files.DirectoryEntries(directory).Single(f => f.EndsWith(".yml"));
                    Stash("take", Path.GetFileNameWithoutExtension(entry));
                    var loaded = hands.GetActiveItem(user)!.Value;
                    var round = containers.GetContainer(loaded, "rmc_gun_chamber").ContainedEntities.Single();
                    Assert.That(server.EntMan.GetComponent<MetaDataComponent>(round).EntityPrototype?.ID, Is.EqualTo(cartridge));
                    Assert.That(server.EntMan.GetComponent<MetaDataComponent>(Magazine(loaded)).EntityPrototype?.ID, Is.EqualTo(magazine));
                    var ammo = new GetAmmoCountEvent();
                    server.EntMan.EventBus.RaiseLocalEvent(Magazine(loaded), ref ammo);
                    Assert.That(ammo.Count, Is.EqualTo(capacity - 1), magazine);
                    server.EntMan.DeleteEntity(loaded);
                }
                foreach (var count in new[] { 3, 7 })
                {
                    var item = server.EntMan.SpawnEntity("CMGauze10", server.EntMan.GetComponent<TransformComponent>(user).Coordinates);
                    stacks.SetCount(item, count);
                    Assert.That(hands.TryPickup(user, item), Is.True);
                    Stash("put");
                }
            }
            Stash("list");
            var entries = files.DirectoryEntries(directory).Where(f => f.EndsWith(".yml")).ToArray();
            if (phase is "settled" or "unloaded")
            {
                if (phase == "settled")
                {
                    Assert.That(entries, Is.Empty);
                    var personal = server.EntMan.SpawnEntity("CMGauze10", server.EntMan.GetComponent<TransformComponent>(user).Coordinates);
                    stacks.SetCount(personal, 8);
                    Assert.That(hands.TryPickup(user, personal), Is.True);
                    Stash("put");
                    var original = files.DirectoryEntries(directory).Single(f => f.EndsWith(".yml"));
                    File.WriteAllText(Path.Combine(root!, "personal"), original);
                    Stash("take", Path.GetFileNameWithoutExtension(original));
                    var raids = server.System<PveRaidSystem>();
                    Assert.That(raids.SquadOrder(user, new[] { "contract", "disk" }), Is.True);
                    Assert.That(raids.SquadOrder(user, new[] { "ready" }), Is.True);
                    BoardAtHub();
                    Assert.That(raids.TryDeploy(user, out _), Is.True);
                    return;
                }

                Assert.That(files.Exists(new ResPath($"/pve-quests/{account.UserId:N}/disk.dat")), Is.True,
                    "The same committed shipment must recover both payment and quest completion");
                var originalFile = File.ReadAllText(Path.Combine(root!, "personal"));
                Assert.That(entries, Has.Length.EqualTo(4), "Restore both held items, the worn pack and one payment");
                var payout = entries.Single(file => files.ReadAllText(directory / file).Contains("RMCSpaceCash1"));
                Stash("take", Path.GetFileNameWithoutExtension(payout));
                var bills = hands.GetActiveItem(user)!.Value;
                Assert.That(stacks.GetCount(bills), Is.EqualTo(350));
                server.EntMan.DeleteEntity(bills);
                entries = entries.Where(file => file != payout).ToArray();
                Assert.That(entries, Does.Contain(originalFile));
                Stash("take", Path.GetFileNameWithoutExtension(originalFile));
                Assert.That(stacks.GetCount(hands.GetActiveItem(user)!.Value), Is.EqualTo(2));
                Assert.That(hands.TrySetActiveHand(user, hands.EnumerateHands(user).Last()), Is.True);
                var gear = entries.Where(f => f != originalFile).ToArray();
                Stash("take", Path.GetFileNameWithoutExtension(gear[0]));
                var first = hands.GetActiveItem(user)!.Value;
                Assert.That(hands.TryDrop(user, first), Is.True);
                Stash("take", Path.GetFileNameWithoutExtension(gear[1]));
                var second = hands.GetActiveItem(user)!.Value;
                var firstIsPack = server.EntMan.HasComponent<StorageComponent>(first);
                CheckRounds(firstIsPack ? second : first, "CMGrenadeSmoke", "CMGrenadeFrag");
                if (firstIsPack)
                {
                    Assert.That(hands.TryDrop(user, second), Is.True);
                    Assert.That(hands.TryPickup(user, first), Is.True);
                }
                var recovered = server.EntMan.GetComponent<StorageComponent>(hands.GetActiveItem(user)!.Value);
                var contents = recovered.StoredItems.Keys.ToDictionary(item =>
                    server.EntMan.GetComponent<MetaDataComponent>(item).EntityPrototype!.ID);
                Assert.That(contents.Count, Is.EqualTo(7));
                CheckWeapon(contents["CMWeaponPistolM1984"], contents["CMMagazinePistolM1984"]);
                Assert.That(stacks.GetCount(contents["CMGauze10"]), Is.EqualTo(4));
                Assert.That(stacks.GetCount(contents["CMOintment10"]), Is.EqualTo(5));
                Assert.That(stacks.GetCount(contents["CMBurnKit10"]), Is.EqualTo(3));
                Assert.That(stacks.GetCount(contents["CMTraumaKit10"]), Is.EqualTo(7));
                Assert.That(server.System<SharedSolutionContainerSystem>().TryGetSolution(
                    contents["CMInaprovalineAutoInjector"], "pen", out _, out var solution), Is.True);
                Assert.That(solution!.GetTotalPrototypeQuantity("CMInaprovaline"), Is.EqualTo(FixedPoint2.New(60)));
                Stash("put");
                var saved = files.DirectoryEntries(directory).Single(f => f.EndsWith(".yml"));
                Stash("take", Path.GetFileNameWithoutExtension(saved));
                var unpacked = server.EntMan.GetComponent<StorageComponent>(hands.GetActiveItem(user)!.Value);
                Assert.That(unpacked.StoredItems.Count, Is.EqualTo(7));
                EntityUid Find(string proto) => unpacked.StoredItems.Keys.Single(item =>
                    server.EntMan.GetComponent<MetaDataComponent>(item).EntityPrototype?.ID == proto);
                CheckWeapon(Find("CMWeaponPistolM1984"), Find("CMMagazinePistolM1984"));
                Stash("list");
                Assert.That(files.DirectoryEntries(directory).Any(f => f.EndsWith(".yml")), Is.False);

                // Cargo is public; contract pay must never be dropped with it.
                var spawn = server.EntMan.GetComponent<TransformComponent>(user);
                var restored = server.EntMan.AllEntityQueryEnumerator<StorageComponent, TransformComponent>();
                var kits = 0;
                var cargo = 0;
                while (restored.MoveNext(out var uid, out var storage, out var xf))
                {
                    if (xf.MapID != ticker.DefaultMap || xf.ParentUid != spawn.ParentUid ||
                        (xf.LocalPosition - spawn.LocalPosition).LengthSquared() > 0.25f)
                        continue;
                    var proto = server.EntMan.GetComponent<MetaDataComponent>(uid).EntityPrototype?.ID;
                    if (proto == "CMFirstAidKitFilled" && storage.StoredItems.Count == 5)
                        kits++;
                    if (proto == "CMBackpackMarine" && storage.StoredItems.Count == 1 &&
                        stacks.GetCount(storage.StoredItems.Keys.Single()) == 6)
                        cargo++;
                }
                Assert.That(cargo, Is.EqualTo(1), "Missing or duplicated cargo after unloading crash");
                Assert.That(kits, Is.Zero);
                Assert.That(files.DirectoryEntries(directory.Directory).Any(f => f.EndsWith(".txt")), Is.False);
                return;
            }
            Assert.That(entries, Has.Length.EqualTo(2));
            var counts = new System.Collections.Generic.List<int>();
            foreach (var file in entries)
            {
                Stash("take", Path.GetFileNameWithoutExtension(file));
                counts.Add(stacks.GetCount(hands.GetActiveItem(user)!.Value));
                hands.TrySetActiveHand(user, hands.EnumerateHands(user).Last());
            }
            Assert.That(counts, Is.EquivalentTo(new[] { 3, 7 }));
            BoardAtHub();
            Assert.That(server.System<PveRaidSystem>().TryDeploy(user, out _), Is.True);
        });
        if (phase == "settled")
        {
            await pair.RunSeconds(6);
            var transform = server.System<SharedTransformSystem>();
            var map = server.EntMan.GetComponent<TransformComponent>(user).MapUid!.Value;
            var raid = server.EntMan.GetComponent<PveRaidMapComponent>(map);
            var raids = server.System<PveRaidSystem>();
            await server.WaitPost(() =>
            {
                stacks.SetCount(hands.GetActiveItem(user)!.Value, 2);
                var inventory = server.System<InventorySystem>();
                Assert.That(inventory.TryUnequip(user, "back"), Is.True);
                var site = server.EntMan.GetComponent<TransformComponent>(user).Coordinates;
                var bag = server.EntMan.SpawnEntity("CMBackpackMarine", site);
                foreach (var (proto, amount) in new[] { ("CMGauze10", 4), ("CMOintment10", 5), ("CMBurnKit10", 3), ("CMTraumaKit10", 7) })
                {
                    var supply = server.EntMan.SpawnEntity(proto, site);
                    stacks.SetCount(supply, amount);
                    Assert.That(server.System<StorageSystem>().Insert(bag, supply, out _, out _), Is.True, proto);
                }
                var injector = server.EntMan.SpawnEntity("CMInaprovalineAutoInjector", site);
                var solutions = server.System<SharedSolutionContainerSystem>();
                Assert.That(solutions.TryGetSolution(injector, "pen", out var dose, out _), Is.True);
                solutions.SplitSolution(dose!.Value, FixedPoint2.New(30));
                Assert.That(server.System<StorageSystem>().Insert(bag, injector, out _, out _), Is.True);
                var gun = server.EntMan.SpawnEntity("CMWeaponPistolM1984", site);
                var holder = server.EntMan.GetComponent<AttachableHolderComponent>(gun);
                foreach (var proto in new[] { "RMCAttachmentS5RedDotSight", "RMCAttachmentSuppressor", "RMCAttachmentLaserSight" })
                    Assert.That(attachments.Attach((gun, holder), server.EntMan.SpawnEntity(proto, site), user), Is.True, proto);
                var slots = server.System<ItemSlotsSystem>();
                Assert.That(slots.TryEject(gun, "gun_magazine", null, out var magOut), Is.True);
                server.EntMan.DeleteEntity(magOut!.Value);
                var ap = server.EntMan.SpawnEntity("RMCMagazinePistolM1984AP", site);
                Assert.That(slots.TryInsert(gun, "gun_magazine", ap, null), Is.True);
                var spare = server.EntMan.SpawnEntity("CMMagazinePistolM1984", site);
                foreach (var (mag, count) in new[] { (Magazine(gun), 5), (spare, 9) })
                    guns.SetBallisticUnspawned((mag, server.EntMan.GetComponent<BallisticAmmoProviderComponent>(mag)), count);
                CheckWeapon(gun, spare);
                Assert.That(server.System<StorageSystem>().Insert(bag, gun, out _, out _), Is.True);
                Assert.That(server.System<StorageSystem>().Insert(bag, spare, out _, out _), Is.True);
                Assert.That(inventory.TryEquip(user, bag, "back"), Is.True);
                var rifle = server.EntMan.SpawnEntity("RMCWeaponRifleM54CFilled", site);
                LoadRound(rifle, "CMGrenadeFrag");
                LoadRound(rifle, "CMGrenadeSmoke");
                Assert.That(hands.TryPickupAnyHand(user, rifle), Is.True);
                transform.SetCoordinates(user, new EntityCoordinates(map, 8.5f, 14.5f));
                Assert.That(raids.TryCall(user), Is.True);
            });
            await pair.RunSeconds(3);
            await server.WaitPost(() =>
            {
                var bay = new EntityCoordinates(raid.Alamo!.Value, 0.5f, -3.5f);
                transform.SetCoordinates(user, bay);
                transform.SetCoordinates(raid.Objectives.Single().Items.Single(), bay);
                var pack = server.EntMan.SpawnEntity("CMBackpackMarine", bay);
                var gauze = server.EntMan.SpawnEntity("CMGauze10", bay);
                stacks.SetCount(gauze, 6);
                Assert.That(server.System<StorageSystem>().Insert(pack, gauze, out _, out _), Is.True);
                Assert.That(raids.TryReturn(user), Is.True);
                transform.OnGlobalMoveEvent += (ref MoveEvent ev) =>
                {
                    if (ev.Sender != pack || ev.NewPosition.EntityId != raid.Home.EntityId)
                        return;
                    File.WriteAllText(Path.Combine(root!, "unloading"), "ready");
                    System.Diagnostics.Process.GetCurrentProcess().Kill();
                };
            });
            await pair.RunSeconds(6);
            Assert.Fail("Cargo never reached the hub");
        }
        else if (phase != "unloaded")
        {
            await pair.RunSeconds(6);
            var map = server.EntMan.GetComponent<TransformComponent>(user).MapUid!.Value;
            Assert.That(server.EntMan.HasComponent<PveRaidMapComponent>(map), Is.True);
            Assert.That(files.DirectoryEntries(directory).Count(f => f.EndsWith(".sav")), Is.EqualTo(2));
            if (phase == "start")
            {
                await server.WaitPost(() => stacks.SetCount(hands.GetActiveItem(user)!.Value, 1));
                File.WriteAllText(Path.Combine(root!, "landed"), "ready");
                System.Diagnostics.Process.GetCurrentProcess().Kill();
            }
            // An interrupted cleanup must not resurrect the unremoved half of a settled raid.
            var snapshots = files.DirectoryEntries(directory).Where(f => f.EndsWith(".sav")).ToArray();
            var stale = directory / snapshots[0];
            var snapshot = files.ReadAllText(stale);
            await server.WaitPost(() => server.System<MobStateSystem>().ChangeMobState(user, MobState.Dead));
            await pair.RunTicksSync(5);
            Assert.That(server.EntMan.EntityExists(map), Is.False);
            files.WriteAllText(stale, snapshot);
        }
        await pair.CleanReturnAsync();
    }

    [TestCase(false, false, "free")]
    [TestCase(true, false, "free")]
    [TestCase(false, true, "disk")]
    [TestCase(false, false, "ambush")]
    [TestCase(false, true, "ambush")]
    [TestCase(false, false, "lv624")]
    [TestCase(false, false, "hive")]
    public async Task JoinStaging(bool late, bool casualties, string contract)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings
        {
            Destructive = true,
            InLobby = true,
            // Clear the pool's command-line override (Empty) before loading the profile.
            Map = string.Empty,
        });
        var server = pair.Server;
        var ticker = server.System<GameTicker>();
        var host = server.ResolveDependency<IConsoleHost>();
        var maps = server.ResolveDependency<IGameMapManager>();
        var cfg = server.ResolveDependency<IConfigurationManager>();
        var stations = server.System<StationSystem>();
        // The integration console turns WriteError into an assertion before the host logs it.
        async Task Reject(string command, string error, params string[] args)
        {
            await server.WaitAssertion(() =>
            {
                var shell = new ConsoleShell(host, pair.Player!, false);
                Assert.That(() => host.AvailableCommands[command].Execute(shell, string.Join(" ", args), args),
                    Throws.TypeOf<AssertionException>().With.Message.Contains(Loc.GetString(error)));
            });
        }

        var windows = pair.Client.ResolveDependency<IUserInterfaceManager>();
        LobbyGui LobbyScreen() => (LobbyGui) windows.ActiveScreen!;
        await pair.SetJobPriority(Rifleman, JobPriority.Never);
        await server.WaitPost(() =>
        {
            server.System<PveRaidSystem>().TrainingEnabled = contract is not ("lv624" or "hive");
            using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "pve.toml"));
            cfg.LoadFromTomlStream(file);
            ticker.SetGamePreset(cfg.GetCVar(CCVars.GameLobbyDefaultPreset));
        });
        // The pool connected before loading pve.toml. Both editor paths validate on the client.
        if (late || contract == "lv624")
        {
            await server.WaitPost(() =>
            {
                cfg.SetCVar(CCVars.AllowRussianNames, cfg.GetCVar(CCVars.AllowRussianNames));
                cfg.SetCVar(CCVars.ICHumansOnly, cfg.GetCVar(CCVars.ICHumansOnly));
            });
            await pair.RunTicksSync(10);
        }
        if (contract == "lv624")
        {
            const string russianName = "Семён Ёлкин-Соловьёв";
            await pair.Client.WaitAssertion(() =>
            {
                var clientCfg = pair.Client.ResolveDependency<IConfigurationManager>();
                Assert.That(clientCfg.GetCVar(CCVars.AllowRussianNames), Is.True);
                Assert.That(clientCfg.GetCVar(CCVars.ICHumansOnly), Is.True);
                var preferences = pair.Client.ResolveDependency<Content.Client.Lobby.IClientPreferencesManager>();
                var selected = preferences.Preferences!.SelectedCharacterIndex;
                var current = (HumanoidCharacterProfile) preferences.Preferences.Characters[selected];
                var look = new HumanoidCharacterAppearance("HumanHairMohawk", Color.Maroon,
                    "HumanFacialHairFullbeard", Color.Brown, Color.Green, SkinColor.HumanSkinTone(65),
                    [new("ScarEyeLeft", 1)]);
                // Exercise a pre-Waypoint profile whose original species cannot use a human eye scar.
                preferences.UpdateCharacter(current.WithSpecies("Reptilian").WithName(russianName + "<>").WithAge(41)
                    .WithSex(Sex.Male).WithCharacterAppearance(look), selected);
                var updated = (HumanoidCharacterProfile) preferences.Preferences.Characters[selected];
                Assert.That(updated.Name, Is.EqualTo(russianName));
                Assert.That(updated.Species, Is.EqualTo(SharedHumanoidAppearanceSystem.DefaultSpecies));
                Assert.That(updated.Appearance.Markings.Any(m => m.MarkingId == "ScarEyeLeft"), Is.True, "Client validation");
            });
            await pair.RunTicksSync(10);
            var savedProfile = server.ResolveDependency<Content.Server.Preferences.Managers.IServerPreferencesManager>()
                .GetPreferences(pair.Client.User!.Value).SelectedCharacter!;
            Assert.That(savedProfile.Name, Is.EqualTo(russianName));
            Assert.That(((HumanoidCharacterProfile) savedProfile).Appearance.Markings.Any(m => m.MarkingId == "ScarEyeLeft"),
                Is.True, "Server validation");
            // Test clients are guests. Exercise persistent character slots with a separate account.
            var characterDb = server.ResolveDependency<IServerDbManager>();
            var profileOwner = new Robust.Shared.Network.NetUserId(Guid.NewGuid());
            await characterDb.InitPrefsAsync(profileOwner, ((HumanoidCharacterProfile) savedProfile).WithName("John Smith"), default);
            var specialist = ((HumanoidCharacterProfile) savedProfile).WithTraining(new(PveClass.Specialist, PveSpecialization.Scout));
            await characterDb.SaveCharacterSlotAsync(profileOwner, specialist, 0);
            var reloaded = await characterDb.GetPlayerPreferencesAsync(profileOwner, default);
            Assert.That(reloaded!.SelectedCharacter!.Name, Is.EqualTo(russianName));
            Assert.That(((HumanoidCharacterProfile) reloaded.SelectedCharacter).Training, Is.EqualTo(specialist.Training));
            Assert.That(((HumanoidCharacterProfile) reloaded.SelectedCharacter).Appearance.Markings.Any(m => m.MarkingId == "ScarEyeLeft"),
                Is.True, "Character database round trip");
        }
        HumanoidCharacterProfile selectedProfile = null!;
        bool previewHelmet = false;
        var lobby = pair.Client.System<ClientGameTicker>();
        await pair.RunTicksSync(10);
        await pair.Client.WaitAssertion(() =>
        {
            var screen = LobbyScreen();
            Assert.That(screen.ObserveButton.VisibleInTree || screen.JoinXenoButton.VisibleInTree ||
                        screen.JoinFaxResponderButton.VisibleInTree, Is.False, "Waypoint has no alternate role picker");
            Assert.That(screen.ReadyButton.Text, Is.EqualTo("Я готов"));
            Assert.That(screen.OptionsButton.Text, Is.EqualTo("Настройки"));
            Assert.That(screen.LeaveButton.Text, Is.EqualTo("Выйти"));
            Assert.That(lobby.ServerInfoBlob, Does.Not.Contain("Rifleman"));
            if (late)
            {
                var prefs = pair.Client.ResolveDependency<Content.Client.Lobby.IClientPreferencesManager>();
                var current = (HumanoidCharacterProfile) prefs.Preferences!.SelectedCharacter!;
                Assert.That(pair.Client.ResolveDependency<IConfigurationManager>().GetCVar(CCVars.ICHumansOnly), Is.True);
                var legacy = current.WithSpecies("Arachnid").WithSex(Sex.Unsexed);
                prefs.UpdateCharacter(legacy.WithJobPriority(Rifleman, JobPriority.Never), prefs.Preferences.SelectedCharacterIndex);
                var normalized = (HumanoidCharacterProfile) prefs.Preferences.SelectedCharacter!;
                Assert.That(normalized.Species, Is.EqualTo(SharedHumanoidAppearanceSystem.DefaultSpecies));
                Assert.That(normalized.Sex, Is.Not.EqualTo(Sex.Unsexed));
            }
            Press(screen.CharacterPreview.CharacterSetupButton);
        });
        await pair.RunTicksSync(4);
        await pair.Client.WaitAssertion(() =>
        {
            var setup = Controls(LobbyScreen()).OfType<CharacterSetupGui>().Single();
            Assert.That(setup.VisibleInTree, Is.True);
            var tabs = Controls(setup).OfType<HumanoidProfileEditor>().Single();
            Assert.That(Controls(tabs).OfType<TabContainer>().First().GetTabVisible(1), Is.False);
            var save = Controls(tabs).OfType<Button>().Single(b => b.VisibleInTree && b.Text == "Сохранить");
            Assert.That(save.Disabled, Is.True, "Opening the editor must not change the character");
            Assert.That(Controls(tabs).OfType<Button>().Any(b => b.VisibleInTree && b.Text == "Санитар Госпиталя"), Is.True);
            if (late)
            {
                Button Choice(string text) => Controls(tabs).OfType<Button>().Single(b => b.Text == text);
                Assert.That(Choice("Снайпер").VisibleInTree, Is.False);
                Press(Choice("Специалист по оружию"));
                Assert.That(tabs.Profile!.Training.Class, Is.EqualTo(PveClass.Specialist));
                Press(Choice("Разведчик"));
                Assert.That(tabs.Profile.Training.Specialization, Is.EqualTo(PveSpecialization.Scout));
                Press(Choice("Снайпер"));
                Assert.That(tabs.Profile.Training, Is.EqualTo(new PveTraining(PveClass.Specialist, PveSpecialization.Sniper)));
                Assert.That(Choice("Специалист по оружию").Pressed, Is.True);
                Press(Controls(tabs).OfType<Button>().Single(b => b.Text == "Сбросить"));
                Assert.That(tabs.Profile!.Training, Is.EqualTo(new PveTraining(PveClass.Rifleman)));
                Assert.That(Choice("Снайпер").VisibleInTree, Is.False);
                Press(Controls(tabs).OfType<Button>().Single(b => b.Text == "Боевой инженер"));
                Press(Controls(tabs).OfType<Button>().Single(b => b.Text == "Случайный персонаж"));
                Assert.That(tabs.Profile!.Species, Is.EqualTo(SharedHumanoidAppearanceSystem.DefaultSpecies));
                Assert.That(tabs.Profile.Sex, Is.Not.EqualTo(Sex.Unsexed));
                Assert.That(tabs.Profile.Training, Is.EqualTo(new PveTraining(PveClass.Engineer)));
                Assert.That(tabs.Profile!.JobPriorities.GetValueOrDefault(Rifleman), Is.EqualTo(JobPriority.Never));
                Press(save);
                Assert.That(save.Disabled, Is.True);
            }
            selectedProfile = tabs.Profile!;
            previewHelmet = pair.Client.System<Content.Client.Inventory.ClientInventorySystem>()
                .TryGetSlotEntity(tabs.PreviewDummy, "head", out _);
            Press(setup.CloseButton);
        });
        await pair.RunTicksSync(5);
        await pair.Client.WaitAssertion(() => Press(LobbyScreen().ReadyButton));
        await pair.RunTicksSync(10);
        Assert.That(lobby.AreWeReady, Is.True);
        if (late)
        {
            await Reject("toggleready", "shell-argument-must-be-boolean", "invalid");
            Assert.That(lobby.AreWeReady, Is.True);
            await pair.Client.WaitAssertion(() =>
            {
                Assert.That(LobbyScreen().ReadyButton.Text, Is.EqualTo("Отменить готовность"));
                Press(LobbyScreen().ReadyButton);
            });
            await pair.RunTicksSync(10);
            Assert.That(lobby.AreWeReady, Is.False);
        }
        // The pool starts the default lobby before pve.toml disables voting.
        var votes = server.ResolveDependency<IVoteManager>();
        await server.WaitPost(() =>
        {
            foreach (var vote in votes.ActiveVotes.ToArray())
                vote.Cancel();
            votes.Update();
        });
        var peers = await server.AddDummySessions(late ? 0 : 4);
        PveTraining[] classes = contract switch
        {
            "free" when !late => [new(PveClass.Engineer), new(PveClass.Corpsman),
                new(PveClass.Specialist, PveSpecialization.Sniper), new(PveClass.Specialist, PveSpecialization.Scout)],
            "disk" => [new(PveClass.Specialist, PveSpecialization.Grenadier),
                new(PveClass.Specialist, PveSpecialization.Demolitionist), new(PveClass.Specialist, PveSpecialization.Pyro),
                new(PveClass.Engineer)],
            _ => [],
        };
        if (!late)
        {
            await pair.RunTicksSync(5);
            foreach (var peer in peers)
                await pair.SetJobPriority(Rifleman, JobPriority.Never, peer.UserId);
            var prefs = server.ResolveDependency<Content.Server.Preferences.Managers.IServerPreferencesManager>();
            await server.WaitPost(() =>
            {
                for (var i = 0; i < classes.Length; i++)
                {
                    var account = peers[i].UserId;
                    var profile = (HumanoidCharacterProfile) prefs.GetPreferences(account).SelectedCharacter!;
                    prefs.SetProfile(account, 0, profile.WithTraining(classes[i])).GetAwaiter().GetResult();
                }
                ticker.ToggleReadyAll(true);
            });
        }
        await pair.WaitCommand("startround");
        await server.WaitAssertion(() =>
        {
            Assert.That(ticker.RunLevel, Is.EqualTo(GameRunLevel.InRound));
            Assert.That(ticker.CurrentPreset?.ID, Is.EqualTo("RMCPvE"));
            Assert.That(maps.GetSelectedMap()?.ID, Is.EqualTo("RMCPvEStaging"));
            Assert.That(server.System<CMDistressSignalRuleSystem>().SelectedPlanetMapName, Is.Null);
            Assert.That(server.EntMan.Count<CMDistressSignalRuleComponent>(), Is.Zero);
            Assert.That(server.EntMan.Count<RMCPlanetComponent>(), Is.Zero);
            Assert.That(cfg.GetCVar(RMCCVars.RMCXenoJoinEnabled), Is.False);
            if (late)
            {
                Assert.That(pair.Player!.AttachedEntity, Is.Null);
                var hive = server.EntMan.SpawnEntity("CMXenoHive", MapCoordinates.Nullspace);
                var queue = server.System<LarvaQueueSystem>();
                var user = pair.Player!.UserId;
                queue.AddToLarvaQueueFront((hive, server.EntMan.GetComponent<HiveComponent>(hive)), user);
                Assert.That(queue.IsAlreadyQueued(user, hive), Is.False);
                server.EntMan.DeleteEntity(hive);
            }
        });
        if (late)
        {
            Assert.That(lobby.DisallowedLateJoin, Is.False);
            var station = lobby.StationNames.Keys.Single();
            Assert.That(lobby.JobsAvailable[station].Keys, Is.EquivalentTo(new[] { Rifleman }));
            await Reject("joingame", "shell-invalid-entity-id", Rifleman.Id, "invalid");
            await Reject("joingame", "cmd-addrole-role-not-found", "UnknownJob", station.ToString());
            await pair.WaitClientCommand($"joingame CMDoctor {station}");
            await server.WaitAssertion(() => Assert.That(pair.Player!.AttachedEntity, Is.Null));
            await pair.Client.WaitAssertion(() =>
            {
                Assert.That(LobbyScreen().ReadyButton.Text, Is.EqualTo("Войти в хаб"));
                Press(LobbyScreen().ReadyButton);
            });
            await pair.RunTicksSync(12);
            await pair.Client.WaitAssertion(() => Assert.That(windows.WindowRoot.Children
                .OfType<Content.Client.LateJoin.LateJoinGui>().Any(w => w.IsOpen), Is.False));
        }
        if (late || contract == "lv624")
        {
            await pair.RunTicksSync(5);
            var spawned = pair.ToClientUid(pair.Player!.AttachedEntity!.Value);
            await pair.Client.WaitAssertion(() =>
            {
                var body = pair.Client.EntMan.GetComponent<HumanoidAppearanceComponent>(spawned);
                var profile = selectedProfile;
                Assert.That(body.Sex, Is.EqualTo(profile.Sex));
                Assert.That(body.Age, Is.EqualTo(profile.Age));
                Assert.That(body.SkinColor.ToHex(), Is.EqualTo(profile.Appearance.SkinColor.ToHex()));
                Assert.That(body.EyeColor, Is.EqualTo(profile.Appearance.EyeColor));
                if (!late)
                {
                    var markings = body.MarkingSet.GetForwardEnumerator().ToList();
                    Assert.That(markings.Single(m => m.MarkingId == "HumanHairMohawk").MarkingColors[0], Is.EqualTo(Color.Maroon));
                    Assert.That(markings.Single(m => m.MarkingId == "HumanFacialHairFullbeard").MarkingColors[0], Is.EqualTo(Color.Brown));
                    Assert.That(markings.Any(m => m.MarkingId == "ScarEyeLeft"), Is.True);
                }
                Assert.That(previewHelmet, Is.EqualTo(pair.Client.System<Content.Client.Inventory.ClientInventorySystem>()
                    .TryGetSlotEntity(spawned, "head", out _)), "Lobby helmet must match the actual Waypoint spawn");
            });
        }
        if (contract == "free")
        {
            await pair.RunTicksSync(5);
            await pair.Client.WaitAssertion(() =>
            {
                Assert.That(pair.Client.ResolveDependency<IConfigurationManager>().GetCVar(RMCCVars.RMCNewToJobPopup), Is.True);
                Assert.That(windows.WindowRoot.Children.OfType<Content.Client._RMC14.NewPlayer.NewToJobPopup>(), Is.Empty);
                Assert.That(Controls(windows.ActiveScreen!).OfType<Button>().Any(b =>
                    b.Text is "Waypoint · Свернуть" or "Waypoint · Показать маршрут"), Is.False);
            });
        }
        await server.WaitAssertion(() =>
        {
            var player = pair.Player!;
            Assert.That(player.AttachedEntity, Is.Not.Null);
            var body = player.AttachedEntity!.Value;
            Assert.That(server.EntMan.GetComponent<HumanoidAppearanceComponent>(body).Species, Is.EqualTo(SharedHumanoidAppearanceSystem.DefaultSpecies));
            var legacy = HumanoidCharacterProfile.DefaultWithSpecies("Reptilian");
            legacy.EnsureValid(player, IoCManager.Instance!);
            Assert.That(legacy.Species, Is.EqualTo(SharedHumanoidAppearanceSystem.DefaultSpecies));
            Assert.That(HumanoidCharacterProfile.Random().Species, Is.EqualTo(SharedHumanoidAppearanceSystem.DefaultSpecies));
            Assert.That(stations.GetOwningStation(body), Is.EqualTo(stations.GetStations().Single()));
            Assert.That(server.EntMan.GetComponent<TransformComponent>(body).MapID, Is.EqualTo(ticker.DefaultMap));
            Assert.That(server.System<MindSystem>().TryGetMind(player.UserId, out var mind, out _), Is.True);
            Assert.That(server.System<JobSystem>().MindTryGetJobId(mind, out var job), Is.True);
            Assert.That(job, Is.EqualTo(Rifleman));
            Assert.That(server.EntMan.GetComponent<PveClassComponent>(body).Training.Class,
                Is.EqualTo(late ? PveClass.Engineer : PveClass.Rifleman));

            var damage = server.System<DamageableSystem>();
            var hit = new DamageSpecifier { DamageDict = { ["Blunt"] = 5 } };
            var health = server.EntMan.GetComponent<DamageableComponent>(body);
            var initial = health.TotalDamage;
            var targetDummy = FindItems("PveRangeTarget", server.System<SharedMapSystem>().GetMap(ticker.DefaultMap)).First();
            damage.TryChangeDamage(targetDummy, hit, ignoreResistances: true);
            Assert.That(server.EntMan.GetComponent<DamageableComponent>(targetDummy).TotalDamage > 0, Is.True);
            damage.TryChangeDamage(body, hit, ignoreResistances: true);
            Assert.That(health.TotalDamage, Is.EqualTo(initial));
            var staminaSystem = server.System<RMCStaminaSystem>();
            var stamina = server.EntMan.GetComponent<RMCStaminaComponent>(body);
            var initialStamina = stamina.Current;
            staminaSystem.DoStaminaDamage(body, 5, visual: false);
            Assert.That(stamina.Current, Is.EqualTo(initialStamina));
            var disarm = new DisarmAttemptEvent(body, body);
            server.EntMan.EventBus.RaiseLocalEvent(body, ref disarm);
            Assert.That(disarm.Cancelled, Is.True);

            if (late)
            {
                var mapSystem = server.System<SharedMapSystem>();
                var transform = server.System<SharedTransformSystem>();
                var home = server.EntMan.GetComponent<TransformComponent>(body).Coordinates;
                var other = server.EntMan.SpawnEntity("CMMobHuman", home);
                var strip = server.System<StrippableSystem>();
                var target = server.EntMan.GetComponent<StrippableComponent>(body);
                Assert.That(strip.TryOpenStrippingUi(other, (body, target), true), Is.False);
                var inventory = server.System<InventorySystem>();
                Assert.That(inventory.CanUnequip(body, "id", out _), Is.True);
                Assert.That(inventory.CanUnequip(other, body, "id", out var reason), Is.False);
                Assert.That(reason, Is.EqualTo("rmc-pve-hub-personal-gear"));
                var pull = new BeingPulledAttemptEvent(other, body);
                server.EntMan.EventBus.RaiseLocalEvent(body, pull);
                Assert.That(pull.Cancelled, Is.True);

                var storage = server.System<StorageSystem>();
                var pack = server.EntMan.SpawnEntity("CMBackpackMarine", home);
                var bag = server.EntMan.GetComponent<StorageComponent>(pack);
                Assert.That(storage.CanInteract(other, (pack, bag)), Is.True);
                // JobCMRifleman includes a mandatory satchel before starting gear.
                Assert.That(inventory.TryUnequip(body, "back"), Is.True);
                Assert.That(inventory.TryEquip(body, pack, "back"), Is.True);
                Assert.That(storage.CanInteract(body, (pack, bag)), Is.True);
                Assert.That(storage.CanInteract(other, (pack, bag)), Is.False);

                var triggers = server.System<TriggerSystem>();
                var grenade = server.EntMan.SpawnEntity("CMGrenadeHighExplosive", home);
                Assert.That(storage.Insert(pack, grenade, out _, out var denied, user: other), Is.False);
                Assert.That(bag.Container.ContainedEntities, Is.Empty);
                Assert.That(storage.CanInsert(pack, grenade, other, out denied), Is.False);
                Assert.That(denied, Is.EqualTo("rmc-pve-hub-personal-gear"));
                triggers.StartTimer((grenade, null), body);
                Assert.That(server.EntMan.HasComponent<ActiveTimerTriggerComponent>(grenade), Is.False);
                Assert.That(triggers.Trigger(grenade, body), Is.False);
                server.System<ExplosionSystem>().TriggerExplosive(grenade);
                Assert.That(server.EntMan.IsQueuedForDeletion(grenade), Is.False);

                var raids = server.System<PveRaidSystem>();
                var hub = mapSystem.GetMap(ticker.DefaultMap);
                Assert.That(raids.TryEnd(hub), Is.False);
                Assert.That(raids.TryStart(hub, out var first), Is.True);
                Assert.That(raids.TryStart(hub, out var second), Is.True);
                Assert.That(first, Is.Not.EqualTo(second));
                var landing = new EntityCoordinates(first, 8.5f, 8.5f);
                var cargo = server.EntMan.SpawnEntity("CMBackpackMarine", new EntityCoordinates(second, 8.5f, 8.5f));
                transform.SetCoordinates(grenade, landing);
                triggers.StartTimer((grenade, null), body);
                Assert.That(server.EntMan.HasComponent<ActiveTimerTriggerComponent>(grenade), Is.True);
                transform.SetCoordinates(grenade, home);
                Assert.That(triggers.Trigger(grenade, body), Is.False);
                Assert.That(server.EntMan.IsQueuedForDeletion(grenade), Is.False);
                server.EntMan.DeleteEntity(grenade);
                transform.SetCoordinates(body, landing);
                transform.SetCoordinates(other, landing);
                Assert.That(storage.CanInteract(other, (pack, bag)), Is.True);
                pull = new BeingPulledAttemptEvent(other, body);
                server.EntMan.EventBus.RaiseLocalEvent(body, pull);
                Assert.That(pull.Cancelled, Is.False);
                damage.TryChangeDamage(body, hit, ignoreResistances: true);
                Assert.That(health.TotalDamage > initial, Is.True);
                staminaSystem.DoStaminaDamage(body, 5, visual: false);
                Assert.That(stamina.Current, Is.LessThan(initialStamina));
                disarm = new DisarmAttemptEvent(body, body);
                server.EntMan.EventBus.RaiseLocalEvent(body, ref disarm);
                Assert.That(disarm.Cancelled, Is.False);
                Assert.That(raids.TryEnd(first), Is.False);
                transform.SetCoordinates(body, home);
                Assert.That(storage.CanInteract(other, (pack, bag)), Is.False);
                Assert.That(raids.TryEnd(first), Is.True);
                Assert.That(raids.TryEnd(first), Is.False);
                Assert.That(server.EntMan.EntityExists(other), Is.False);
                Assert.That(server.EntMan.EntityExists(cargo), Is.True);
                Assert.That(raids.TryEnd(second), Is.True);
                Assert.That(server.EntMan.EntityExists(cargo), Is.False);
                Assert.That(mapSystem.GetMap(ticker.DefaultMap), Is.EqualTo(hub));
                Assert.That(player.AttachedEntity, Is.EqualTo(body));
                Assert.That(inventory.TryGetSlotEntity(body, "back", out var returned), Is.True);
                Assert.That(returned, Is.EqualTo(pack));
                Assert.That(ticker.RunLevel, Is.EqualTo(GameRunLevel.InRound));
                staminaSystem.DoStaminaDamage(body, -5, visual: false);
                Assert.That(stamina.Current, Is.EqualTo(initialStamina));
                var mixed = new DamageSpecifier { DamageDict = { ["Blunt"] = -5, ["Heat"] = 5 } };
                damage.TryChangeDamage(body, mixed, ignoreResistances: true);
                Assert.That(health.TotalDamage, Is.EqualTo(initial));
                return;
            }

            var roles = server.System<GhostRoleSystem>();
            var coords = server.EntMan.GetComponent<TransformComponent>(body).Coordinates;
            foreach (var proto in new[] { "CMXenoLesserDrone", "HiveCoreXeno", "HivePylonXeno" })
            {
                var uid = server.EntMan.SpawnEntity(proto, coords);
                var role = server.EntMan.GetComponent<GhostRoleComponent>(uid);
                Assert.That(roles.GhostRoles.Any(r => r.Owner == uid), Is.False, proto);
                cfg.SetCVar(RMCCVars.RMCXenoJoinEnabled, true);
                roles.RegisterGhostRole((uid, role));
                Assert.That(roles.GhostRoles.Any(r => r.Owner == uid), Is.True, proto);
                cfg.SetCVar(RMCCVars.RMCXenoJoinEnabled, false);
                Assert.That(roles.Takeover(player, role.Identifier, out _), Is.False, proto);
                server.EntMan.DeleteEntity(uid);
            }
        });
        EntityUid[] FindItems(string prototype, EntityUid map)
        {
            var matches = new System.Collections.Generic.List<EntityUid>();
            var items = server.EntMan.AllEntityQueryEnumerator<MetaDataComponent, TransformComponent>();
            while (items.MoveNext(out var uid, out var meta, out var xform))
            {
                if (meta.EntityPrototype?.ID == prototype && xform.MapUid == map)
                    matches.Add(uid);
            }
            return matches.ToArray();
        }

        var hubMap = server.System<SharedMapSystem>().GetMap(ticker.DefaultMap);
        void CheckClimate(string area, EntityUid floor, EntityUid person)
        {
            var atmos = server.System<AtmosphereSystem>();
            var turf = server.System<TurfSystem>();
            var grid = server.EntMan.GetComponent<MapGridComponent>(floor);
            var map = server.EntMan.GetComponent<TransformComponent>(floor).MapUid;
            var count = 0;
            var low = float.MaxValue;
            var high = float.MinValue;
            var minPressure = float.MaxValue;
            var maxPressure = float.MinValue;
            foreach (var tile in server.System<SharedMapSystem>().GetAllTiles(floor, grid))
            {
                if (turf.IsSpace(tile) || turf.IsTileBlocked(tile, CollisionGroup.MobMask))
                    continue;
                var air = atmos.GetTileMixture(floor, map, tile.GridIndices);
                if (air == null)
                    continue;
                count++;
                minPressure = Math.Min(minPressure, air.Pressure);
                maxPressure = Math.Max(maxPressure, air.Pressure);
                low = Math.Min(low, air.Temperature);
                high = Math.Max(high, air.Temperature);
            }
            var temperature = server.EntMan.GetComponent<TemperatureComponent>(person);
            var body = temperature.CurrentTemperature - Atmospherics.T0C;
            var local = atmos.GetContainingMixture(person);
            TestContext.Out.WriteLine($"PvE climate: {area}: {count} tiles, air {low - Atmospherics.T0C:F2}..{high - Atmospherics.T0C:F2} C, " +
                $"pressure {minPressure:F2}..{maxPressure:F2} kPa, local {local?.Pressure:F2} kPa, body {body:F2} C");
            Assert.That(count, Is.Positive, area);
            Assert.That(low, Is.EqualTo(Atmospherics.T20C).Within(0.5f), area);
            Assert.That(high, Is.EqualTo(Atmospherics.T20C).Within(0.5f), area);
            Assert.That(minPressure, Is.GreaterThan(90f), area);
            Assert.That(maxPressure, Is.LessThan(110f), area);
            Assert.That(local?.Temperature, Is.EqualTo(Atmospherics.T20C).Within(0.5f), area);
            Assert.That(local?.Pressure, Is.InRange(90f, 110f), area);
            Assert.That(body, Is.EqualTo(Atmospherics.NormalBodyTemperature).Within(0.5f), area);
            var alerts = server.System<Content.Shared.Alert.AlertsSystem>();
            Assert.That(alerts.IsShowingAlert(person, temperature.HotAlert), Is.False, area);
            Assert.That(alerts.IsShowingAlert(person, temperature.ColdAlert), Is.False, area);
        }
        void BoardAtHub(EntityUid member)
        {
            var floor = server.EntMan.GetComponent<TransformComponent>(member).ParentUid;
            server.System<SharedTransformSystem>().SetCoordinates(member, new EntityCoordinates(floor, 24.5f, 24.5f));
        }
        static System.Collections.Generic.IEnumerable<Control> Controls(Control parent)
        {
            foreach (var child in parent.Children)
            {
                yield return child;
                foreach (var nested in Controls(child))
                    yield return nested;
            }
        }
        Content.Client._RMCPvE.PveTerminalWindow PanelWindow() => windows.WindowRoot.Children
            .OfType<Content.Client._RMCPvE.PveTerminalWindow>().Single(w => w.IsOpen);

        string?[] PanelLabels() => Controls(PanelWindow().Contents).OfType<Label>()
            .Where(c => c.VisibleInTree).Select(c => c.Text).ToArray();

        void Click(string text)
        {
            var button = Controls(PanelWindow().Contents).OfType<Button>().Single(b => b.VisibleInTree && b.Text == text);
            Press(button);
        }

        static void Press(Button button)
        {
            Assert.That(button.VisibleInTree && !button.Disabled, Is.True, button.Text);
            var center = button.GlobalPixelPosition + button.PixelSize / 2;
            foreach (var state in new[] { BoundKeyState.Down, BoundKeyState.Up })
            {
                var args = new GUIBoundKeyEventArgs(EngineKeyFunctions.UIClick, state,
                    new ScreenCoordinates(center, WindowId.Main), true, default, default);
                var handler = typeof(BaseButton).GetMethod($"KeyBind{state}",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
                handler.Invoke(button, [args]);
            }
        }

        async Task<BoundUserInterface> OpenPanel(EntityUid terminal)
        {
            await pair.RunTicksSync(10);
            await server.WaitAssertion(() => Assert.That(server.System<ActivatableUISystem>()
                .InteractUI(pair.Player!.AttachedEntity!.Value, terminal), Is.True));
            await pair.RunTicksSync(15);
            var clientId = pair.ToClientUid(terminal);
            var ui = pair.Client.EntMan.GetComponent<UserInterfaceComponent>(clientId);
            await pair.Client.WaitAssertion(() =>
            {
                var window = PanelWindow();
                Assert.That(window.Title, Does.StartWith("WAYPOINT"));
                var buttons = Controls(window.Contents).OfType<Button>().Where(button => button.VisibleInTree)
                    .Select(button => button.Text).ToArray();
                Assert.That(buttons, Is.Not.Empty, "Panel must populate before the first click");
                Assert.That(buttons, Does.Not.Contain("Обновить"));
                Assert.That(buttons.Any(text => text?.Contains("Учебная зона") == true), Is.False);
            });
            return ui.ClientOpenInterfaces[PveTerminalKey.Main];
        }

        async Task Select(BoundUserInterface panel, string action, string value = "")
        {
            await pair.Client.WaitPost(() => panel.SendMessage(new PveSelect(action, value)));
            await pair.RunTicksSync(12);
        }

        async Task CheckMap(EntityUid user, string expected)
        {
            void Toggle()
            {
                var action = new OpenTacticalMapActionEvent { Performer = user };
                server.EntMan.EventBus.RaiseLocalEvent(user, action);
            }
            await server.WaitPost(Toggle);
            await pair.RunSeconds(1);
            var pos = server.EntMan.GetComponent<TransformComponent>(user);
            var grid = pair.ToClientUid(pos.GridUid!.Value);
            var marine = pair.ToClientUid(user);
            await pair.Client.WaitAssertion(() =>
            {
                var maps = pair.Client.System<Content.Client._RMC14.TacticalMap.TacticalMapSystem>();
                Assert.That(maps.TryGetViewer(marine, out var channels, out var live), Is.True);
                Assert.That(live, Is.True);
                var options = new System.Collections.Generic.List<Content.Client._RMC14.TacticalMap.TacticalMapMapOption>();
                maps.CollectMaps(channels, options);
                Assert.That(options, Has.Count.EqualTo(1), "Other deployments must remain private");
                Assert.That(options[0].Name, Is.EqualTo(expected));
                Assert.That(options[0].Map, Is.EqualTo(grid));
                var control = Controls(windows.WindowRoot)
                    .OfType<Content.Client._RMC14.TacticalMap.Controls.TacticalMapControl>().Single(c => c.VisibleInTree);
                var window = Controls(windows.WindowRoot)
                    .OfType<Content.Client._RMC14.TacticalMap.UI.TacticalMapWindow>().Single(w => w.VisibleInTree);
                Assert.That(window.Position.X + window.Width, Is.LessThanOrEqualTo(windows.WindowRoot.Width));
                Assert.That(window.Position.Y + window.Height, Is.LessThanOrEqualTo(windows.WindowRoot.Height));
                Assert.That(control.MapEntity, Is.EqualTo(grid));
                Assert.That(control.SelfIndices, Is.EqualTo(pos.LocalPosition.Floored()));
                Assert.That(control.TryGetTileFlags(pos.LocalPosition.Floored(), out _), Is.True);
                if (expected == "Waypoint")
                    Assert.That(control.TryGetTileFlags(new Vector2i(63, 23), out _), Is.True);
                if (expected == "LV-624")
                {
                    Assert.That(control.GetAreaInfo(new Vector2i(7, 10)).AreaLabel, Is.EqualTo("Высадка"));
                    Assert.That(control.GetAreaInfo(new Vector2i(-51, -6)).AreaLabel, Is.EqualTo("Фермы"));
                    Assert.That(control.GetAreaInfo(new Vector2i(-16, -52)).AreaLabel, Is.EqualTo("Госпиталь"));
                    Assert.That(control.GetAreaInfo(new Vector2i(96, -28)).AreaLabel, Is.EqualTo("Буровая"));

                    foreach (var tile in new Vector2i[] { new(42, -29), new(7, 13), new(70, -7), new(22, -7), new(54, -24),
                                 new(-60, 25), new(107, 27), new(-60, -60), new(107, -60) })
                    {
                        Assert.That(control.TryGetTileFlags(tile, out _), Is.True);
                        Assert.That(control.GetAreaInfo(tile).AreaLabel, Is.Null, $"Don't reveal {tile}");
                    }
                }
            });
            await server.WaitPost(Toggle);
            await pair.RunTicksSync(5);
        }

        // LV-624 streams under a shared 4 ms wall-clock budget. Cold simultaneous loads
        // extend the fall; a fixed number of simulated seconds is not a landing signal.
        async Task WaitForLanding(params (EntityUid Marine, EntityUid Map)[] flights)
        {
            bool Falling(EntityUid marine) => server.EntMan.HasComponent<SkyFallingComponent>(marine) ||
                                             server.EntMan.HasComponent<ParaDroppingComponent>(marine);
            for (var seconds = 0; seconds < 15 * flights.Length && flights.Any(f => Falling(f.Marine)); seconds++)
                await pair.RunSeconds(1);
            foreach (var (marine, map) in flights)
            {
                var flight = server.EntMan.GetComponent<PveRaidMapComponent>(map);
                Assert.That(flight.Placement, Is.EqualTo(-1), flight.Quest.ID);
                Assert.That(Falling(marine), Is.False, $"Landing timed out for {marine}");
                Assert.That(server.EntMan.GetComponent<TransformComponent>(marine).MapUid, Is.EqualTo(map));
            }
        }

        var kits = FindItems("CMFirstAidKitFilled", hubMap).Length;
        var files = server.ResolveDependency<IResourceManager>().UserData;
        var directory = new ResPath($"/pve-stash/{pair.Player!.UserId.UserId:N}");
        Assert.That(files.IsDir(directory), Is.False);
        async Task ClosePanels()
        {
            // Drain the previous counter's network messages before teleporting out of UI range.
            await pair.Client.WaitPost(() =>
            {
                foreach (var window in windows.WindowRoot.Children.OfType<Content.Client._RMCPvE.PveTerminalWindow>().ToArray())
                    window.Close();
            });
            await pair.RunTicksSync(5);
        }

        async Task<BoundUserInterface> Visit(string prototype, int offset = -1)
        {
            await ClosePanels();
            var terminal = FindItems(prototype, hubMap).First();
            var xf = server.EntMan.GetComponent<TransformComponent>(terminal);
            await server.WaitPost(() => server.System<SharedTransformSystem>().SetCoordinates(pair.Player!.AttachedEntity!.Value,
                new EntityCoordinates(xf.ParentUid, xf.LocalPosition.X, xf.LocalPosition.Y + offset)));
            return await OpenPanel(terminal);
        }
        if (!late)
        {
            EntityUid tape = default, relay = default, extraTape = default, copy = default;
            Assert.That(peers.All(p => p.AttachedEntity != null), Is.True);
            if (classes.Length > 0)
            {
                var marines = peers.Select(p => p.AttachedEntity!.Value).Prepend(pair.Player!.AttachedEntity!.Value).ToArray();
                await server.WaitAssertion(() => CheckClasses(pair, marines, [new(PveClass.Rifleman), ..classes]));
                // Exercise the real shop window and search for each assigned specialty.
                var buyer = marines[0];
                var profile = server.EntMan.GetComponent<PveClassComponent>(buyer);
                var original = profile.Training;
                var originalPosition = server.EntMan.GetComponent<TransformComponent>(buyer).Coordinates;
                void SetTraining(PveTraining chosen)
                {
                    profile.Training = chosen;
                    server.EntMan.Dirty(buyer, profile);
                }
                try
                {
                    foreach (var chosen in classes.Where(c => c.Class == PveClass.Specialist))
                    {
                        await server.WaitPost(() => SetTraining(chosen));
                        await Visit("PveArms", -2);
                        await pair.Client.WaitAssertion(() => Click("Снаряжение"));
                        await pair.RunTicksSync(3);
                        await pair.Client.WaitAssertion(() =>
                        {
                            var controls = Controls(PanelWindow().Contents);
                            var tabs = controls.OfType<Button>().Where(b => b.VisibleInTree).ToArray();
                            foreach (var spec in Enum.GetValues<PveSpecialization>().Where(s => s != PveSpecialization.None))
                            {
                                var caption = Loc.GetString($"rmc-pve-class-{spec}");
                                Assert.That(tabs.Any(b => b.Text == caption), Is.EqualTo(spec == chosen.Specialization), caption);
                                if (spec == chosen.Specialization)
                                    Assert.That(tabs.Single(b => b.Text == caption).Pressed, Is.True);
                            }
                            var search = controls.OfType<LineEdit>().Single(c => c.VisibleInTree);
                            var scout = chosen.Specialization == PveSpecialization.Scout;
                            search.SetText(scout ? "CMArmorM45" : "RMCArmorM3Scout", invokeEvent: true);
                            Assert.That(controls.OfType<EntityPrototypeView>().Any(c => c.VisibleInTree), Is.False);
                            search.SetText("CMArmorM3Light", invokeEvent: true);
                            Assert.That(controls.OfType<EntityPrototypeView>().Count(c => c.VisibleInTree), Is.EqualTo(1));
                        });
                        await ClosePanels();
                    }
                }
                finally
                {
                    await server.WaitPost(() =>
                    {
                        SetTraining(original);
                        server.System<SharedTransformSystem>().SetCoordinates(buyer, originalPosition);
                    });
                    await pair.RunTicksSync(5);
                }
            }
            if (contract == "disk")
                await CheckPartyRadio(pair, peers);
            var assault = contract == "hive";
            if (assault)
            {
                var passenger = pair.Player!.AttachedEntity!.Value;
                await server.WaitAssertion(() => CheckClimate("Waypoint start",
                    server.EntMan.GetComponent<TransformComponent>(passenger).GridUid!.Value, passenger));
                await pair.RunSeconds(30);
                await server.WaitAssertion(() => CheckClimate("Waypoint",
                    server.EntMan.GetComponent<TransformComponent>(passenger).GridUid!.Value, passenger));
            }
            var colony = contract == "lv624" || assault;
            BoundUserInterface? operations = null;
            if (colony)
            {
                var user = pair.Player!.AttachedEntity!.Value;
                var deckHands = server.System<SharedHandsSystem>();
                Assert.That(FindItems("PveArms", hubMap), Has.Length.EqualTo(1));
                foreach (var removed in new[] { "PveAmmo", "PveMods", "PveGear" })
                    Assert.That(FindItems(removed, hubMap), Is.Empty);
                if (!assault)
                {
                    await CheckRecreation(pair, peers[0], id => FindItems(id, hubMap));
                    TestContext.Out.WriteLine("PvE recreation: arcade combat and two-player chess move passed");
                    var liaison = await Visit("PveLiaison", -2);
                    await Select(liaison, "job", "chip");
                    await pair.Client.WaitAssertion(() => Click(Loc.GetString("pve-job-offer", ("pay", "$300"))));
                    await pair.RunTicksSync(12);
                    await pair.Client.WaitAssertion(() => Assert.That(PanelLabels(), Does.Contain(
                        Loc.GetString("pve-job-active", ("title", Loc.GetString("pve-job-tape"))))));
                    var dispatcher = await Visit("PveDispatcher", 2);
                    await Select(dispatcher, "job", "relay");
                    var journal = server.System<PveStashSystem>();
                    Assert.That(journal.Accepted(pair.Player!.UserId.UserId, "personal-relay"), Is.True);
                    Assert.That(journal.Accepted(peers[0].UserId.UserId, "personal-tape"), Is.False);
                }
                else
                {
                    // Existing players can be past the fork when the new story is installed.
                    var account = pair.Player!.UserId.UserId;
                    var history = new ResPath($"/pve-quests/{account:N}");
                    var saved = server.System<PveStashSystem>();
                    foreach (var id in new[] { "tape", "chip", "sample", "relay", "filter", "valve" })
                    {
                        saved.AcceptJob(account, $"personal-{id}");
                        saved.CompleteJob(account, $"personal-{id}");
                    }
                    var liaison = await Visit("PveLiaison", -2);
                    await Select(liaison, "job", "copy");
                    Assert.That(saved.Accepted(account, "personal-copy"), Is.False);
                    await Select(liaison, "job", "ledger");
                    Assert.That(saved.Accepted(account, "personal-ledger"), Is.True);
                    saved.AcceptJob(account, "personal-cell");
                    var dispatcher = await Visit("PveDispatcher", 2);
                    await pair.Client.WaitAssertion(() => Assert.That(PanelLabels(), Does.Contain(
                        Loc.GetString("pve-job-active", ("title", Loc.GetString("pve-job-cell"))))));
                    saved.CompleteJob(account, "personal-cell");
                    await Select(dispatcher, "job", "beacon");
                    Assert.That(saved.Accepted(account, "personal-beacon"), Is.False);
                    saved.CompleteJob(account, "personal-ledger");
                    await Select(dispatcher, "job", "beacon");
                    Assert.That(saved.Accepted(account, "personal-beacon"), Is.False);
                    await pair.Client.WaitAssertion(() => Assert.That(PanelLabels(), Does.Contain(Loc.GetString("pve-job-locked"))));
                    files.WriteAllText(history / "relay.dat", Guid.NewGuid().ToString("N"));
                    await Select(dispatcher, "job", "beacon");
                    Assert.That(saved.Accepted(account, "personal-beacon"), Is.True);
                    await ClosePanels();
                    files.Delete(history);
                    TestContext.Out.WriteLine("PvE branch: legacy receipts, join and operation gate passed");
                }

                foreach (var (terminal, item, dy) in new[]
                         {
                             ("PveArms", "RMCWeaponRifleM54CStripped", -2), ("PveFood", "CMMRE", -2), ("PveMed", "CMGauze10", -2),
                         })
                {
                    var panel = await Visit(terminal, dy);
                    if (terminal == "PveArms")
                    {
                        await pair.Client.WaitAssertion(() =>
                        {
                            var tabs = Controls(PanelWindow().Contents).OfType<Button>().Where(b => b.VisibleInTree).ToArray();
                            Assert.That(tabs.Any(b => b.Text == "Снайпер"), Is.False);
                            Assert.That(tabs.Any(b => b.Text == "Стрелок"), Is.False);
                            Press(tabs.Single(b => b.Text == "Винтовки"));
                        });
                        await pair.RunTicksSync(3);
                        await pair.Client.WaitAssertion(() => Assert.That(Controls(PanelWindow().Contents).OfType<Button>()
                            .Any(b => b.VisibleInTree && b.Text == "Купить  $900"), Is.True));
                        await pair.Client.WaitAssertion(() => Click("Снаряжение"));
                        await pair.RunTicksSync(3);
                        await pair.Client.WaitAssertion(() =>
                        {
                            // Filtering attaches only matching previews. Enumerate the live tree after each change.
                            var controls = Controls(PanelWindow().Contents);
                            var search = controls.OfType<LineEdit>().Single(c => c.VisibleInTree);
                            int Offers() => controls.OfType<Button>().Count(b => b.VisibleInTree && b.Text == "Взять");
                            var initial = Offers();
                            Assert.That(controls.OfType<EntityPrototypeView>().Count(v => !v.VisibleInTree), Is.AtMost(1),
                                "Only the starter kit may have a hidden preview");
                            Assert.That(initial, Is.Positive);
                            search.SetText("рюкзак", invokeEvent: true);
                            Assert.That(Offers(), Is.EqualTo(1));
                            search.SetText("backpack", invokeEvent: true);
                            Assert.That(Offers(), Is.EqualTo(1));
                            search.SetText("Связь и карта", invokeEvent: true);
                            Assert.That(Offers(), Is.EqualTo(1));
                            search.SetText("неизвестный предмет", invokeEvent: true);
                            Assert.That(Offers(), Is.Zero);
                            Assert.That(controls.OfType<Label>().Any(l => l.VisibleInTree && l.Text == "Ничего не найдено"), Is.True);
                            search.SetText("", invokeEvent: true);
                            Assert.That(Offers(), Is.EqualTo(initial));
                        });
                        await pair.Client.WaitAssertion(() => Click("Боеприпасы"));
                        await pair.RunTicksSync(3);
                        await pair.Client.WaitAssertion(() => Assert.That(Controls(PanelWindow().Contents).OfType<Button>()
                            .Any(b => b.VisibleInTree && b.Text == "M54C" && b.Pressed), Is.True));
                        foreach (var extra in new[] { "CMBeltMarine", "CMMagazineRifleM54C" })
                        {
                            await Select(panel, "issue", extra);
                            await server.WaitAssertion(() =>
                            {
                                var issued = deckHands.GetActiveItem(user)!.Value;
                                var issuedInfo = server.EntMan.GetComponent<MetaDataComponent>(issued);
                                Assert.That(issuedInfo.EntityPrototype?.ID, Is.EqualTo(extra));
                                Assert.That(issuedInfo.EntityName, Does.Match("[А-Яа-яЁё]"), extra);
                                Assert.That(Loc.GetString("comp-storage-cant-drop", ("entity", issued)),
                                    Is.EqualTo($"Не получается выпустить из рук: {issuedInfo.EntityName}."));
                                Assert.That(Loc.GetString("comp-hands-examine", ("user", user), ("items", issuedInfo.EntityName)),
                                    Does.Match("^(Он|Она|Они|Оно) держит в руках "));
                                if (extra == "CMBeltMarine")
                                {
                                    var slots = server.System<InventorySystem>();
                                    Assert.That(slots.TryGetSlotEntity(user, "jumpsuit", out _), Is.False);
                                    Assert.That(slots.TryEquip(user, issued, "belt"), Is.True);
                                    Assert.That(slots.TryUnequip(user, "belt"), Is.True);
                                }
                                else
                                    Assert.That(deckHands.TryDrop(user, issued), Is.True);
                            });
                        }
                    }
                    await Select(panel, "issue", "RMCSpaceCash1000");
                    Assert.That(deckHands.GetActiveItem(user), Is.Null, "Do not accept arbitrary prototypes");
                    if (terminal == "PveMed")
                    {
                        await server.WaitPost(() => server.System<Content.Server.Temperature.Systems.TemperatureSystem>()
                            .ForceChangeTemperature(user, Atmospherics.T0C + 40f));
                        await Select(panel, "heal");
                        await server.WaitAssertion(() => CheckClimate("Waypoint treatment",
                            server.EntMan.GetComponent<TransformComponent>(user).GridUid!.Value, user));
                    }
                    await Select(panel, "issue", item);
                    await server.WaitAssertion(() =>
                    {
                        var held = deckHands.GetActiveItem(user)!.Value;
                        Assert.That(server.EntMan.GetComponent<MetaDataComponent>(held).EntityPrototype?.ID, Is.EqualTo(item));
                        Assert.That(deckHands.TryDrop(user, held), Is.True);
                    });
                }
                await server.WaitAssertion(() =>
                {
                    var inventory = server.System<InventorySystem>();
                    if (!inventory.TryGetSlotEntity(user, "ears", out _))
                    {
                        var radio = server.EntMan.SpawnEntity("CMHeadsetAlpha", server.EntMan.GetComponent<TransformComponent>(user).Coordinates);
                        Assert.That(inventory.TryEquip(user, radio, "ears"), Is.True);
                    }
                    Assert.That(server.EntMan.HasComponent<TacticalMapUserComponent>(user), Is.True);
                });
                await CheckMap(user, "Waypoint");
                // Cards use pve-stock-*; hands and examine use the entity's resolved name and description.
                var clientText = pair.Client.ResolveDependency<ILocalizationManager>();
                var serverText = server.ResolveDependency<ILocalizationManager>();
                static void CheckStockText(ILocalizationManager language)
                {
                    var ids = PveRaidSystem.Supplies.Values.SelectMany(rows => rows).Select(row => row.Id).Distinct().ToArray();
                    static bool Russian(string value) => value.Any(c => c is >= 'А' and <= 'я' or 'ё' or 'Ё');
                    foreach (var id in ids)
                    {
                        var text = language.GetEntityData(id);
                        Assert.That(Russian(text.Name), Is.True, $"{id} name: {text.Name}");
                        Assert.That(Russian(text.Desc), Is.True, $"{id} description: {text.Desc}");
                    }
                    TestContext.Out.WriteLine($"PvE localization: {ids.Length} Russian item names and descriptions");
                }
                await pair.Client.WaitAssertion(() =>
                {
                    CheckStockText(clientText);
                    Assert.That(clientText.GetString("rmc-health-analyzer-blood-volume", ("percent", "80%"), ("amount", "400")),
                        Is.EqualTo("80%, 400 сл"));
                    Assert.That(clientText.GetString("item-component-on-examine-size", ("size", "маленький")),
                        Is.EqualTo("Размер предмета: [bold]маленький[/bold]."));
                    foreach (var key in new[] { "ui-escape-options", "ui-lobby-options-button", "hud-chatbox-select-channel-Local",
                                 "game-hud-open-inventory-menu-button-tooltip", "ui-options-function-rmc-cycle-fire-mode",
                                 "rmc-health-analyzer-title", "rmc-health-analyzer-advice-defib", "rmc-storage-limit-max-mags",
                                 "cm-gun-no-ammo-message", "humanoid-profile-editor-appearance-tab", "species-name-human" })
                        Assert.That(clientText.GetString(key), Does.Match("[А-Яа-яЁё]"), key);
                });
                await server.WaitAssertion(() => CheckStockText(serverText));
                // Every paid item must be accepted back, never for more than it cost.
                await server.WaitAssertion(() =>
                {
                    foreach (var (_, id, price) in PveRaidSystem.Supplies.Values.SelectMany(x => x))
                    {
                        Assert.That(Loc.TryGetString($"pve-stock-{id}", out _), Is.True, id);
                        Assert.That(Loc.TryGetString($"pve-stock-{id}.details", out _), Is.True, id);
                        if (price == 0)
                            continue;
                        var goods = server.EntMan.SpawnEntity(id, server.EntMan.GetComponent<TransformComponent>(user).Coordinates);
                        Assert.That(server.System<PveStashSystem>().Supported(goods), Is.True, id);
                        Assert.That(server.System<PveRaidSystem>().ResaleValue(goods), Is.InRange(1, price - 1), id);
                        server.EntMan.DeleteEntity(goods);
                    }
                });
                int Cash() => server.System<PveStashSystem>().Cash(user).Sum(c => c.Comp.Count);
                EntityUid Held(string id) => deckHands.EnumerateHeld(user).Single(x =>
                    server.EntMan.GetComponent<MetaDataComponent>(x).EntityPrototype?.ID == id);
                var medic = await Visit("PveMed", -2);
                await server.WaitPost(() =>
                {
                    var kit = server.EntMan.SpawnEntity("CMFirstAidKitFilled", server.EntMan.GetComponent<TransformComponent>(user).Coordinates);
                    Assert.That(deckHands.TryPickup(user, kit), Is.True);
                });
                string ActiveSale(int price) => $"{server.EntMan.GetNetEntity(deckHands.GetActiveItem(user)!.Value)}:{price}";
                await Select(medic, "sell", ActiveSale(500));
                Assert.That(Cash(), Is.EqualTo(500));
                await pair.Client.WaitAssertion(() => Click("Аптечки"));
                await pair.RunTicksSync(4);
                await pair.Client.WaitAssertion(() => Click("По бюджету"));
                await pair.RunTicksSync(4);
                await pair.Client.WaitAssertion(() =>
                {
                    var controls = Controls(PanelWindow().Contents);
                    Assert.That(controls.OfType<EntityPrototypeView>().Any(c => c.VisibleInTree), Is.False);
                    Assert.That(controls.OfType<Label>().Any(l => l.VisibleInTree && l.Text == "Нет товаров по бюджету"), Is.True);
                    Click("Сбросить");
                    Assert.That(controls.OfType<Button>().Any(b => b.VisibleInTree && b.Disabled && b.Text == "Купить  $1000"), Is.True);
                });
                await pair.Client.WaitAssertion(() => Assert.That(PanelLabels(), Does.Contain("Не хватает $500")));
                await Select(medic, "issue", "CMFirstAidKitFilled");
                Assert.That(Cash(), Is.EqualTo(500), "Do not sell on credit");
                Assert.That(deckHands.EnumerateHeld(user).Count(), Is.EqualTo(1));
                var mods = await Visit("PveArms", -2);
                await pair.Client.WaitAssertion(() => Click("Комплекты"));
                await pair.RunTicksSync(3);
                await pair.Client.WaitAssertion(() =>
                {
                    var buttons = Controls(PanelWindow().Contents).OfType<Button>().Where(b => b.VisibleInTree).ToArray();
                    Assert.That(buttons.Count(b => b.Text == "Взять бесплатно"), Is.EqualTo(1));
                    Assert.That(buttons.Count(b => b.Text == "Сохранить текущее"), Is.EqualTo(3));
                    Assert.That(buttons.Count(b => b.Text == "Состав и цена"), Is.EqualTo(3));
                    Assert.That(buttons.Any(b => b.Text == "Взять"), Is.False);
                    Click("Обвесы");
                });
                await pair.RunTicksSync(3);
                var display = pair.Client.ResolveDependency<IConfigurationManager>();
                var scale = display.GetCVar(Robust.Shared.CVars.DisplayUIScale);
                foreach (var factor in new[] { 1f, 1.5f })
                {
                    await pair.Client.WaitPost(() => display.SetCVar(Robust.Shared.CVars.DisplayUIScale, factor));
                    await pair.RunTicksSync(4);
                    await pair.Client.WaitAssertion(() =>
                    {
                        var window = PanelWindow();
                        window.Measure(new System.Numerics.Vector2(1280, 720) / factor);
                        window.Arrange(UIBox2.FromDimensions(window.Position, window.DesiredSize));
                        var controls = Controls(window.Contents).Where(c => c.VisibleInTree).ToArray();
                        var view = controls.OfType<ScrollContainer>().Single(c => Controls(c).OfType<EntityPrototypeView>().Any());
                        var icon = controls.OfType<EntityPrototypeView>().First();
                        Assert.That(view.Height, Is.GreaterThanOrEqualTo(icon.Height + 6));
                        Assert.That(icon.Height, Is.Positive);
                        Assert.That(icon.GlobalPosition.Y + icon.Height, Is.LessThanOrEqualTo(view.GlobalPosition.Y + view.Height));
                        foreach (var button in controls.OfType<Button>())
                            Assert.That(button.GlobalPosition.X + button.Width, Is.LessThanOrEqualTo(window.GlobalPosition.X + window.Width + 1), button.Text);
                    });
                }
                await pair.Client.WaitPost(() => display.SetCVar(Robust.Shared.CVars.DisplayUIScale, scale));
                await pair.RunTicksSync(5);
                await pair.Client.WaitAssertion(() => Click("Ствол"));
                await pair.RunTicksSync(3);
                await pair.Client.WaitAssertion(() =>
                {
                    var controls = Controls(PanelWindow().Contents);
                    var search = controls.OfType<LineEdit>().Single(c => c.VisibleInTree);
                    search.SetText("Прицелы", invokeEvent: true);
                    Assert.That(controls.OfType<EntityPrototypeView>().Count(c => c.VisibleInTree), Is.EqualTo(7));
                    search.SetText("", invokeEvent: true);
                    Assert.That(controls.OfType<EntityPrototypeView>().Count(c => c.VisibleInTree), Is.EqualTo(6));
                });
                await pair.Client.WaitAssertion(() => Click("Прицелы"));
                await pair.RunTicksSync(4);
                var notes = deckHands.EnumerateHeld(user).Single();
                await server.WaitPost(() => Assert.That(deckHands.TryDrop(user, notes), Is.True));
                await Select(mods, "issue", "RMCAttachmentS5RedDotSight");
                await server.WaitAssertion(() =>
                {
                    Assert.That(deckHands.EnumerateHeld(user), Is.Empty, "Dropped bills cannot pay for a stale offer");
                    Assert.That(deckHands.TryPickup(user, notes), Is.True);
                    Assert.That(Cash(), Is.EqualTo(500));
                });
                await Select(mods, "issue", "RMCAttachmentS5RedDotSight");
                Assert.That(Cash(), Is.EqualTo(400));
                await pair.Client.WaitAssertion(() =>
                {
                    Assert.That(PanelLabels(), Does.Contain("Руки заняты"));
                    Assert.That(Controls(PanelWindow().Contents).OfType<Button>()
                        .Where(b => b.VisibleInTree && b.Text?.StartsWith("Купить") == true).All(b => b.Disabled), Is.True);
                });
                await server.WaitPost(() =>
                {
                    var sight = Held("RMCAttachmentS5RedDotSight");
                    foreach (var hand in deckHands.EnumerateHands(user).ToArray())
                    {
                        deckHands.TrySetActiveHand(user, hand);
                        if (deckHands.GetActiveItem(user) == sight)
                            break;
                    }
                });
                await Select(mods, "sell", "stale");
                Assert.That(Cash(), Is.EqualTo(400));
                await Select(mods, "sell", ActiveSale(50));
                Assert.That(Cash(), Is.EqualTo(450));
                // A second stack in the backpack can pay; the dropped one must stay intact.
                await server.WaitPost(() =>
                {
                    Assert.That(server.System<InventorySystem>().TryGetSlotEntity(user, "back", out var pack), Is.True);
                    var pos = server.EntMan.GetComponent<TransformComponent>(user).Coordinates;
                    var spare = server.System<Content.Server.Stack.StackSystem>().Split(notes, 100, pos);
                    Assert.That(server.System<StorageSystem>().Insert(pack!.Value, spare!.Value, out _, out _), Is.True);
                    Assert.That(deckHands.TryDrop(user, notes), Is.True);
                    Assert.That(Cash(), Is.EqualTo(100));
                });
                await Select(mods, "issue", "RMCAttachmentS5RedDotSight");
                await Select(mods, "issue", "RMCAttachmentS5RedDotSight");
                await server.WaitAssertion(() =>
                {
                    Assert.That(deckHands.EnumerateHeld(user), Is.EqualTo(new[] { Held("RMCAttachmentS5RedDotSight") }));
                    Assert.That(Cash(), Is.Zero);
                    Assert.That(deckHands.TryPickupAnyHand(user, notes), Is.True);
                    Assert.That(Cash(), Is.EqualTo(350));
                    server.EntMan.DeleteEntity(Held("RMCAttachmentS5RedDotSight"));
                });
                await pair.RunTicksSync(38);
                await pair.Client.WaitAssertion(() => Click("Снаряжение"));
                await pair.RunTicksSync(3);
                await pair.Client.WaitAssertion(() => Click("Подсумки"));
                await pair.RunTicksSync(3);
                await pair.Client.WaitAssertion(() =>
                {
                    var controls = Controls(PanelWindow().Contents);
                    var search = controls.OfType<LineEdit>().Single(c => c.VisibleInTree);
                    var pouches = PveRaidSystem.Supplies[PveService.Gear].Count(s => s.Category == "Подсумки" &&
                        PveClassEquipment.RequiredTraining(s.Id) is null or { Class: PveClass.Rifleman });
                    Assert.That(pouches, Is.GreaterThanOrEqualTo(12));
                    Assert.That(controls.OfType<EntityPrototypeView>().Count(c => c.VisibleInTree), Is.EqualTo(pouches));
                    search.SetText("RMCPouchShotgunLarge", invokeEvent: true);
                    Assert.That(controls.OfType<EntityPrototypeView>().Count(c => c.VisibleInTree), Is.EqualTo(1));
                    search.SetText("", invokeEvent: true);
                });
                await pair.Client.WaitAssertion(() => Click("Купить  $90"));
                await pair.RunTicksSync(12);
                await server.WaitAssertion(() =>
                {
                    var bought = Held("RMCPouchMagazineLarge");
                    Assert.That(Cash(), Is.EqualTo(260));
                    Assert.That(server.EntMan.GetComponent<StorageComponent>(bought).StoredItems, Is.Empty);
                    server.EntMan.DeleteEntity(bought);
                    foreach (var item in deckHands.EnumerateHeld(user).ToArray())
                        server.EntMan.DeleteEntity(item);
                });
                await Reject("pveraid", "cmd-pveraid-failed", "contract", "sweep");
                await Reject("pveraid", "cmd-pveraid-failed", "contract", "disk");
                await Reject("pveraid", "cmd-pveraid-failed", "contract", "free");
                await Reject("pveraid", "cmd-pveraid-failed", "contract", "ambush");
                operations = await Visit("PveBriefingTable", assault ? 2 : -1);
                if (!assault)
                {
                    Assert.That(host.AvailableCommands.ContainsKey("pveorder"), Is.True);
                    await Reject("pveraid", "cmd-pveraid-failed", "contract", "blackout");
                    var admins = server.ResolveDependency<Content.Server.Administration.Managers.IAdminManager>();
                    await server.WaitPost(() =>
                    {
                        if (admins.HasAdminFlag(pair.Player!, Content.Shared.Administration.AdminFlags.Fun))
                            admins.DeAdmin(pair.Player!);
                    });
                    await Reject("pveorder", "pve-order-denied", "open", "blackout");
                    await pair.Client.WaitAssertion(() => Assert.That(PanelLabels(), Does.Not.Contain("Срочно")));
                    await pair.WaitCommand("pveorder open lifeline");
                    await Reject("pveraid", "cmd-pveraid-failed", "contract", "lifeline");
                    await pair.WaitCommand("pveorder open blackout");
                    await pair.RunSeconds(2);
                    await pair.Client.WaitAssertion(() => Click("Срочно"));
                    await pair.RunTicksSync(3);
                    await pair.Client.WaitAssertion(() => Click("Принять: Без прожекторов"));
                    await pair.RunTicksSync(12);
                    await pair.WaitClientCommand("pveraid ready");
                    await pair.RunSeconds(2);
                    await pair.Client.WaitAssertion(() => Assert.That(PanelLabels(), Does.Contain("Отряд   ·   готовы 1 из 1")));
                    await pair.WaitCommand("pveorder close lifeline");
                    await pair.WaitCommand("pveorder close blackout");
                    await pair.RunSeconds(2);
                    await pair.Client.WaitAssertion(() =>
                    {
                        Assert.That(PanelLabels(), Does.Not.Contain("Срочно"));
                        Assert.That(PanelLabels(), Does.Contain("Отряд   ·   готовы 0 из 1"));
                    });
                    await Reject("pveraid", "cmd-pveraid-failed", "contract", "blackout");
                    TestContext.Out.WriteLine("PvE order: admin only, live offer accepted, withdrawal cleared readiness");
                }
                await pair.Client.WaitAssertion(() =>
                {
                    var controls = Controls(PanelWindow().Contents).ToArray();
                    Assert.That(controls.OfType<Label>().Any(l => l.Text is "Эвакуация" or "Высадка"), Is.False);
                    Assert.That(PanelLabels(), Does.Contain("Ночные рейсы   ·   $350"));
                    Assert.That(PanelLabels(), Does.Contain("Карта доступна"));
                    foreach (var (category, caption) in new[]
                             {
                                 ("Инженерия", "Как слышно?   ·   $650"), ("Наука", "Смытые метки   ·   $650"),
                                 ("Снабжение", "На бинты   ·   $400"), ("Штурм", "Рикошет   ·   $750"),
                             })
                    {
                        Click(category);
                        Click(caption);
                        Assert.That(PanelLabels(), Does.Not.Contain("Ночные рейсы   ·   $350"));
                    }
                    Assert.That(PanelLabels(), Does.Contain("Зачистка   ·   $950"));
                    Click("Зачистка   ·   $950");
                    Assert.That(PanelLabels(), Does.Contain("Сначала: Ночные рейсы"));
                    Click("Сердце улья   ·   $700");
                });
                await pair.RunTicksSync(3);
                await pair.Client.WaitAssertion(() => Click("Принять: Сердце улья"));
                await pair.RunTicksSync(12);
                await pair.Client.WaitAssertion(() => Assert.That(Controls(PanelWindow().Contents).OfType<Label>()
                    .Any(l => l.VisibleInTree && l.Text == "Отряд   ·   готовы 0 из 1"), Is.True));
                await Select(operations, "invite", peers[0].Name);
                // The roster can overflow, but never push either squad action off the table.
                foreach (var factor in new[] { 1f, 1.5f })
                {
                    await pair.Client.WaitPost(() => display.SetCVar(Robust.Shared.CVars.DisplayUIScale, factor));
                    await pair.RunTicksSync(4);
                    await pair.Client.WaitAssertion(() =>
                    {
                        var table = PanelWindow();
                        table.Measure(new System.Numerics.Vector2(1280, 720) / factor);
                        table.Arrange(UIBox2.FromDimensions(table.Position, table.DesiredSize));
                        var controls = Controls(table.Contents).Where(c => c.VisibleInTree).ToArray();
                        var offers = controls.OfType<WrapContainer>().Single();
                        var buttons = Controls(offers).OfType<Button>().ToArray();
                        Assert.That(buttons.Length, Is.EqualTo(4));
                        foreach (var button in buttons)
                        {
                            Assert.That(button.GlobalPosition.X + button.Width, Is.LessThanOrEqualTo(offers.GlobalPosition.X + offers.Width + 1));
                            Assert.That(button.GlobalPosition.Y + button.Height, Is.LessThanOrEqualTo(offers.GlobalPosition.Y + offers.Height + 1));
                        }
                        var roster = controls.OfType<ScrollContainer>().Single(c => Controls(c).OfType<Label>()
                            .Any(l => l.Text?.StartsWith("Отряд   ·   готовы", StringComparison.Ordinal) == true));
                        Assert.That(roster.Height, Is.GreaterThanOrEqualTo(38));
                        foreach (var caption in new[] { "Готов к высадке", "Покинуть отряд" })
                        {
                            var action = controls.OfType<Button>().Single(b => b.Text == caption);
                            Assert.That(action.Height, Is.GreaterThanOrEqualTo(31), caption);
                            Assert.That(action.GlobalPosition.Y, Is.GreaterThanOrEqualTo(roster.GlobalPosition.Y + roster.Height - 1));
                            Assert.That(action.GlobalPosition.Y + action.Height, Is.LessThanOrEqualTo(
                                table.Contents.GlobalPosition.Y + table.Contents.Height + 1), caption);
                        }
                    });
                }
                await pair.Client.WaitPost(() => display.SetCVar(Robust.Shared.CVars.DisplayUIScale, scale));
                await pair.RunTicksSync(4);
            }
            else
                await pair.WaitClientCommand($"pveraid invite {peers[0].Name}");
            await Reject("pveraid", "cmd-pveraid-failed", "drop");
            var leader = pair.Player!;
            var team = peers.Take(3).Prepend(leader).Select(p => p.AttachedEntity!.Value).ToArray();
            var raids = server.System<PveRaidSystem>();
            var transform = server.System<SharedTransformSystem>();
            var homes = team.Select(uid => server.EntMan.GetComponent<TransformComponent>(uid).Coordinates).ToArray();
            void EquipMarine(EntityUid marine, string? suit)
            {
                var gear = server.System<InventorySystem>();
                Assert.That(gear.SpawnItemInSlot(marine, "jumpsuit", "JumpsuitMarine"), Is.True);
                if (suit != null)
                    Assert.That(gear.SpawnItemInSlot(marine, "outerClothing", suit), Is.True);
            }
            void Order(int i, params string[] args) => host.AvailableCommands["pveraid"].Execute(
                new ConsoleShell(host, peers[i], false), string.Join(" ", args), args);
            await server.WaitPost(() =>
            {
                Order(0, "join", leader.Name);
                Order(0, "ready");
            });
            for (var i = 1; i < 3; i++)
            {
                await pair.WaitClientCommand($"pveraid invite {peers[i].Name}");
                await server.WaitPost(() =>
                {
                    Order(i, "join", leader.Name);
                    Order(i, "ready");
                });
            }
            await Reject("pveraid", "cmd-pveraid-failed", "invite", peers[3].Name);
            if (!colony)
            {
                await server.WaitPost(() =>
                {
                    for (var i = 0; i < team.Length; i++)
                        transform.SetCoordinates(team[i], new EntityCoordinates(homes[i].EntityId, 24.5f, 22.5f + i));
                });
            }
            await pair.WaitClientCommand("pveraid ready");
            await Reject("pveraid", "cmd-pveraid-failed", "drop");
            await server.WaitPost(() =>
            {
                Order(0, "ready");
                Order(1, "ready");
                var item = server.EntMan.SpawnEntity("CMGauze1", server.EntMan.GetComponent<TransformComponent>(team[1]).Coordinates);
                Assert.That(server.System<SharedHandsSystem>().TryPickup(team[1], item), Is.True);
            });
            await Reject("pveraid", "cmd-pveraid-failed", "drop");
            await server.WaitPost(() => Order(0, "ready"));
            var recover = contract is "ambush" or "lv624";
            if (contract != "free")
            {
                if (operations != null)
                {
                    await server.WaitAssertion(() => Assert.That(raids.SquadOrder(team[1], ["contract", "lv624"]), Is.False));
                    await pair.Client.WaitAssertion(() => Click("Разведка"));
                    await pair.RunTicksSync(3);
                    await pair.Client.WaitAssertion(() => Click("Ночные рейсы   ·   $350"));
                    await pair.RunTicksSync(3);
                    await pair.Client.WaitAssertion(() => Click("Принять: Ночные рейсы"));
                    await pair.RunTicksSync(12);
                    await pair.Client.WaitAssertion(() => Assert.That(Controls(PanelWindow().Contents).OfType<Label>()
                        .Any(l => l.VisibleInTree && l.Text == "Отряд   ·   готовы 0 из 4"), Is.True));
                    if (assault)
                        await Select(operations, "contract", contract);
                }
                else
                    await pair.WaitClientCommand($"pveraid contract {contract}");
                await Reject("pveraid", "cmd-pveraid-failed", "drop");
                await server.WaitPost(() =>
                {
                    for (var i = 0; i < 3; i++)
                        Order(i, "ready");
                });
                if (operations != null)
                {
                    await pair.Client.WaitAssertion(() => Click("Готов к высадке"));
                    await pair.RunTicksSync(12);
                    await pair.Client.WaitAssertion(() => Assert.That(PanelLabels(), Does.Contain("Отряд   ·   готовы 4 из 4")));
                }
                else
                    await pair.WaitClientCommand("pveraid ready");
            }
            if (colony)
            {
                await ClosePanels();
                var console = FindItems("PveLaunch", hubMap).First();
                var overlays = pair.Client.ResolveDependency<Robust.Client.Graphics.IOverlayManager>();
                var deck = server.EntMan.GetComponent<TransformComponent>(console).ParentUid;
                await server.WaitPost(() =>
                {
                    var turf = server.System<TurfSystem>();
                    void CheckAisle(int x, int y)
                    {
                        var site = new EntityCoordinates(deck, x + 0.5f, y + 0.5f);
                        Assert.That(turf.TryGetTileRef(site, out var tile) && !turf.IsSpace(tile.Value) &&
                            !turf.IsTileBlocked(tile.Value, CollisionGroup.MobMask), Is.True, $"Waypoint aisle blocked at {site}");
                    }
                    var parcels = FindItems("PveParcel", hubMap);
                    Assert.That(parcels, Is.Not.Empty);
                    foreach (var decoration in parcels.Append(FindItems("PveWinterTree", hubMap).Single()))
                    {
                        Assert.That(server.EntMan.HasComponent<Content.Server.Holiday.Christmas.LimitedItemGiverComponent>(decoration), Is.False);
                        Assert.That(server.EntMan.HasComponent<Content.Server.Holiday.Christmas.RandomGiftComponent>(decoration), Is.False);
                        Assert.That(server.EntMan.HasComponent<Content.Server.Storage.Components.SpawnItemsOnUseComponent>(decoration), Is.False);
                        Assert.That(server.EntMan.HasComponent<Content.Shared.Item.ItemComponent>(decoration), Is.False);
                    }
                    var winterLights = FindItems("PveWaypointWideLight", hubMap);
                    Assert.That(winterLights, Is.Not.Empty);
                    foreach (var lamp in FindItems("PveWaypointWallLight", hubMap).Concat(winterLights))
                    {
                        var mount = server.EntMan.GetComponent<TransformComponent>(lamp);
                        var light = server.EntMan.GetComponent<Robust.Server.GameObjects.PointLightComponent>(lamp);
                        var source = mount.LocalPosition + mount.LocalRotation.RotateVec(light.Offset);
                        Assert.That(mount.Anchored, Is.True);
                        CheckAisle((int)source.X, (int)source.Y);
                    }
                    for (var y = 5; y <= 28; y++) CheckAisle(24, y);
                    for (var y = 25; y <= 28; y++)
                    {
                        CheckAisle(23, y);
                        CheckAisle(25, y);
                    }
                    CheckAisle(4, 7);
                    CheckAisle(11, 4);
                    CheckAisle(15, 14);
                    CheckAisle(33, 14);
                    for (var x = 22; x <= 26; x++)
                    {
                        CheckAisle(x, 2);
                        CheckAisle(x, 5);
                    }
                    for (var y = 3; y <= 4; y++)
                    {
                        CheckAisle(22, y);
                        CheckAisle(26, y);
                        for (var x = 23; x <= 25; x++)
                            Assert.That(turf.IsTileBlocked(deck, new Vector2i(x, y), CollisionGroup.MobMask), Is.True);
                    }
                    for (var y = 13; y <= 16; y++)
                    for (var x = 16; x <= 32; x++)
                        CheckAisle(x, y);
                    for (var x = 7; x <= 40; x++) CheckAisle(x, 7);
                    for (var x = 1; x <= 46; x++)
                    {
                        CheckAisle(x, 12);
                        CheckAisle(x, 13);
                        CheckAisle(x, 15);
                    }
                    for (var x = 47; x <= 78; x++)
                    {
                        CheckAisle(x, 13);
                        CheckAisle(x, 15);
                    }
                    for (var y = 15; y <= 21; y++) CheckAisle(63, y);
                    for (var x = 46; x <= 77; x++) CheckAisle(x, 7);
                    for (var x = 46; x <= 69; x++) CheckAisle(x, 21);
                    for (var x = 69; x <= 77; x++) CheckAisle(x, 22);
                    for (var y = 7; y <= 29; y++) CheckAisle(40, y);
                    for (var y = 7; y <= 20; y++) CheckAisle(7, y);
                    for (var x = 8; x <= 13; x++) CheckAisle(x, 4);
                    for (var x = 18; x <= 30; x++) CheckAisle(x, 9);
                    for (var x = 35; x <= 45; x++) CheckAisle(x, 6);
                    transform.SetCoordinates(team[0], new EntityCoordinates(deck, 24.5f, 24.5f));
                });
                var launch = await OpenPanel(console);
                await pair.Client.WaitAssertion(() =>
                {
                    var labels = PanelLabels();
                    Assert.That(labels, Does.Contain("Готовы 4 из 4"));
                    Assert.That(labels, Does.Contain("В проходе 1 из 4"));
                    Assert.That(labels.Count(text => text == "Вне прохода"), Is.EqualTo(3));
                    Assert.That(labels.Count(text => text == "Готов"), Is.EqualTo(4));
                    Assert.That(Controls(PanelWindow().Contents).OfType<Button>().Single(b => b.Text == "Начать высадку").Disabled, Is.True);
                });
                await Select(launch, "launch");
                await Reject("pveraid", "cmd-pveraid-failed", "drop");
                Assert.That(server.EntMan.HasComponent<SkyFallingComponent>(team[0]), Is.False);
                await pair.Client.WaitAssertion(() => Assert.That(
                    overlays.HasOverlay<Content.Client._RMCPvE.PveDepartureOverlay>(), Is.False));
                await server.WaitPost(() =>
                {
                    for (var i = 1; i < team.Length; i++)
                        transform.SetCoordinates(team[i], new EntityCoordinates(deck, 22.5f + i, 23.5f));
                });
                await pair.RunTicksSync(38);
                await pair.Client.WaitAssertion(() =>
                {
                    Assert.That(PanelLabels(), Does.Contain("В проходе 4 из 4"));
                    Click("Начать высадку");
                });
                await pair.RunTicksSync(12);
                await pair.Client.WaitAssertion(() =>
                {
                    Assert.That(overlays.HasOverlay<Content.Client._RMCPvE.PveDepartureOverlay>(), Is.True);
                    var fall = pair.Client.EntMan.GetComponent<SkyFallingComponent>(pair.ToClientUid(team[0]));
                    Assert.That(fall.OriginalScale, Is.Null, "Do not animate a fall through the deck");
                });
            }
            else if (contract == "free")
            {
                // A second crew can cancel before dispatch. Ready again is not a new order.
                await server.WaitAssertion(() =>
                {
                    var other = peers[3].AttachedEntity!.Value;
                    BoardAtHub(other);
                    Order(3, "contract", "disk");
                    Order(3, "ready");
                    host.AvailableCommands["pveraid"].Execute(new ConsoleShell(host, leader, false), "drop", ["drop"]);
                    Order(3, "drop");
                    Assert.That(server.EntMan.Count<PveRaidMapComponent>(), Is.EqualTo(1));
                    Assert.That(() => Order(3, "drop"), Throws.TypeOf<AssertionException>()
                        .With.Message.Contains(Loc.GetString("cmd-pveraid-failed")));
                    Order(3, "unready");
                    Order(3, "ready");
                });
                await pair.RunTicksSync(3);
                await server.WaitAssertion(() =>
                {
                    Assert.That(server.EntMan.Count<PveRaidMapComponent>(), Is.EqualTo(1));
                    Assert.That(server.EntMan.HasComponent<SkyFallingComponent>(peers[3].AttachedEntity!.Value), Is.False);
                    Order(3, "leave");
                    TestContext.Out.WriteLine("PvE flights: rejected duplicate, cancelled before dispatch");
                });
            }
            else
                await pair.WaitClientCommand("pveraid drop");

            async Task MeasureTicks(string phase, int seconds)
            {
                var period = server.Timing.TickPeriod.TotalMilliseconds;
                var samples = new double[(int) Math.Ceiling(seconds * 1000 / period)];
                for (var i = 0; i < samples.Length; i++)
                {
                    var gc = GC.GetTotalPauseDuration();
                    var start = System.Diagnostics.Stopwatch.GetTimestamp();
                    await server.WaitRunTicks(1);
                    samples[i] = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    if (samples[i] > period)
                        TestContext.Out.WriteLine($"PvE ticks {phase} #{i}: {samples[i]:F2} ms, GC {(GC.GetTotalPauseDuration() - gc).TotalMilliseconds:F2} ms");
                    await pair.Client.WaitRunTicks(1);
                }
                Array.Sort(samples);
                TestContext.Out.WriteLine($"PvE ticks {phase}: {samples.Length} ticks, budget {period:F2} ms, " +
                    $"p95 {samples[(samples.Length - 1) * 95 / 100]:F2} ms, max {samples[^1]:F2} ms, over {samples.Count(x => x > period)}");
            }

            EntityUid foreignJournal = default;
            EntityUid parallel = default;
            var solo = peers[3].AttachedEntity!.Value;
            if (colony)
            {
                await server.WaitPost(() =>
                {
                    if (assault)
                        CoverGun(pair, solo);
                    BoardAtHub(solo);
                    Order(3, "contract", assault ? "lv624" : "hive");
                    Order(3, "ready");
                    var timer = System.Diagnostics.Stopwatch.StartNew();
                    Assert.That(raids.TryDeploy(solo, out parallel), Is.True);
                    TestContext.Out.WriteLine($"PvE parallel deployment: {timer.Elapsed.TotalMilliseconds:F2} ms");
                    Assert.That(server.EntMan.GetComponent<PveRaidMapComponent>(parallel).Placement, Is.Zero);
                    Assert.That(FindItems("CMWallReinforced", parallel), Is.Empty);
                });
            }
            var targets = team.Select(uid => server.EntMan.GetComponent<SkyFallingComponent>(uid).TargetCoordinates!.Value).ToArray();
            var root = targets[0].EntityId;
            Assert.That(targets.All(t => t.EntityId == root), Is.True);
            Assert.That(targets.Distinct().Count(), Is.EqualTo(4));
            if (colony)
            {
                TestContext.Out.WriteLine($"PvE ticks server GC: {System.Runtime.GCSettings.IsServerGC}");
                await MeasureTicks("overlap", 6);
                await WaitForLanding((team[0], root), (solo, parallel));
                var overlays = pair.Client.ResolveDependency<Robust.Client.Graphics.IOverlayManager>();
                await pair.Client.WaitAssertion(() => Assert.That(
                    overlays.HasOverlay<Content.Client._RMCPvE.PveDepartureOverlay>(), Is.False));
            }
            else
                await pair.RunSeconds(6);
            if (colony)
            {
                await server.WaitAssertion(() => CheckSquad(pair, team));
                await server.WaitAssertion(() => CheckClimate("LV-624", root, team[0]));
                await CheckMap(team[0], "LV-624");
                var manager = server.EntMan;
                var catalog = server.ResolveDependency<IPrototypeManager>();
                var turf = server.System<TurfSystem>();
                EntityCoordinates Site(int x, int y) => new(root, x + 0.5f, y + 0.5f);
                TransformComponent Pos(EntityUid id) => manager.GetComponent<TransformComponent>(id);
                EntityUid scout = default;
                EntityUid wing = default;
                await server.WaitAssertion(() =>
                {
                    void Walkable(int x, int y)
                    {
                        Assert.That(turf.TryGetTileRef(Site(x, y), out var tile) && !turf.IsSpace(tile.Value) &&
                            !turf.IsTileBlocked(tile.Value, CollisionGroup.MobMask), Is.True, $"Route blocked at {x},{y}");
                    }
                    foreach (var member in team)
                    {
                        Assert.That(Pos(member).GridUid, Is.EqualTo(root));
                        Assert.That(turf.TryGetTileRef(Pos(member).Coordinates, out var tile) && !turf.IsSpace(tile.Value), Is.True);
                    }
                    for (var y = 3; y <= 14; y++) Walkable(8, y);
                    for (var x = 7; x <= 9; x++)
                        Assert.That(turf.IsTileBlocked(root, new Vector2i(x, 15), CollisionGroup.MobMask), Is.True,
                            "Keep the landing zone clear until the Alamo has arrived");
                    var roof = manager.GetComponent<RoofComponent>(root);
                    var grid = manager.GetComponent<MapGridComponent>(root);
                    var roofs = server.System<SharedRoofSystem>();
                    for (var y = 16; y <= 31; y++)
                    for (var x = 0; x <= 15; x++)
                    {
                        Assert.That(turf.TryGetTileRef(Site(x, y), out var pad) && !turf.IsSpace(pad.Value),
                            Is.True, $"Open space on Alamo pad at {x},{y}");
                        Assert.That(roofs.IsRooved((root, grid, roof), new Vector2i(x, y)), Is.True);
                        if (x is 0 or 15 || y == 31)
                            Assert.That(turf.IsTileBlocked(root, new Vector2i(x, y), CollisionGroup.MobMask), Is.True);
                    }
                    // A clear doorway alone does not guarantee a route from the drop zone.
                    var reachable = new HashSet<Vector2i> { new(8, 3) };
                    var pending = new Queue<Vector2i>(reachable);
                    Vector2i[] steps = [new(1, 0), new(-1, 0), new(0, 1), new(0, -1)];
                    while (pending.TryDequeue(out var from))
                    {
                        foreach (var step in steps)
                        {
                            var next = from + step;
                            if (next.X is <= -64 or >= 111 || next.Y is <= -64 or >= 31 || reachable.Contains(next))
                                continue;
                            if (turf.TryGetTileRef(Site(next.X, next.Y), out var tile) && !turf.IsSpace(tile.Value) &&
                                !turf.IsTileBlocked(tile.Value, CollisionGroup.MobMask))
                            {
                                reachable.Add(next);
                                pending.Enqueue(next);
                            }
                        }
                    }
                    Vector2i[] rooms =
                    [
                        new(-51, -6), new(-33, -7), new(-49, 16), new(-25, 14), new(-51, -30), new(-32, -30),
                        new(-45, -53), new(-17, -53), new(3, -54), new(23, -53), new(45, -54), new(66, -53),
                        new(93, -52), new(96, -28), new(98, -6), new(96, 16), new(26, 23), new(51, 23),
                    ];
                    foreach (var room in rooms)
                    {
                        Assert.That(reachable.Contains(room), Is.True, $"No path to {room}");
                        Assert.That(roofs.IsRooved((root, grid, roof), room), Is.True, $"Missing roof at {room}");
                    }
                    foreach (var tentType in new[] { "RMCPropTentMedical", "RMCPropTentCommand", "RMCPropTentSupply", "RMCPropTentSmall" })
                    foreach (var tent in FindItems(tentType, root))
                    {
                        var entrance = Pos(tent).LocalPosition.Floored() + new Vector2i(0, -1);
                        Assert.That(reachable.Contains(entrance), Is.True, $"No path to {tentType} at {entrance}");
                    }
                    for (var x = -58; x <= 106; x++) Walkable(x, 3);
                    for (var x = -55; x <= -13; x++) Walkable(x, -22);
                    for (var x = -60; x <= 105; x++) Walkable(x, -40);
                    for (var x = 17; x <= 82; x++) Walkable(x, 17);
                    for (var y = -40; y <= 17; y++) Walkable(82, y);
                    for (var y = 13; y <= 22; y++)
                    {
                        Walkable(-11, y);
                        Walkable(36, y);
                    }
                    for (var x = 68; x <= 82; x++) Walkable(x, -15);
                    for (var x = 45; x <= 67; x++) Walkable(x, -15);
                    for (var y = -15; y <= 3; y++) Walkable(66, y);
                    for (var y = -40; y <= 3; y++)
                    {
                        Walkable(22, y);
                        Walkable(45, y);
                    }
                    for (var x = 22; x <= 45; x++) Walkable(x, -29);
                    Assert.That(FindItems("RMCWeaponRifleM54CStripped", root), Has.Length.EqualTo(4));
                    foreach (var pool in catalog.EnumeratePrototypes<PveSalvagePrototype>())
                    {
                        foreach (var cell in pool.Sites)
                            Assert.That(reachable.Contains(cell), Is.True, $"No path to salvage at {cell}");
                        var id = pool.ID;
                        var finds = FindItems(id, root);
                        Assert.That(finds, Has.Length.EqualTo(pool.Count), id);
                        Assert.That(finds.All(uid => server.System<PveStashSystem>().Supported(uid)), Is.True, id);
                    }
                    Assert.That(manager.GetComponent<PveRaidMapComponent>(root).Quest.ID, Is.EqualTo(contract));
                    Assert.That(FindItems("RMCPvEFlightLog", parallel), Has.Length.EqualTo(assault ? 1 : 0));
                    foreach (var def in catalog.EnumeratePrototypes<PveObjectivePrototype>())
                    foreach (var spot in def.Sites)
                    {
                        var cell = spot.Floored();
                        if (def.Kind == PveObjectiveKind.Extract)
                            Assert.That(reachable.Contains(cell), Is.True, $"No path to {def.ID} at {cell}");
                        else
                            Assert.That(steps.Any(step => reachable.Contains(cell + step)), Is.True, $"No approach to {def.ID} at {cell}");
                        if (def.Kind == PveObjectiveKind.Defend)
                            for (var x = 2; x <= 6; x++)
                                Assert.That(reachable.Contains(cell + new Vector2i(x, -4)), Is.True, $"Blocked wave at {cell}");
                    }
                    if (!assault)
                    {
                        var diskSites = catalog.EnumeratePrototypes<PveObjectivePrototype>().Single(p => p.ID == "ArchiveLog").Sites;
                        Assert.That(diskSites.Count, Is.GreaterThan(1));
                        Assert.That(diskSites, Does.Contain(Pos(FindItems("RMCPvEFlightLog", root).Single()).LocalPosition));
                    }
                    var hive = manager.GetComponent<PveRaidMapComponent>(root);
                    Assert.That(FindItems("CMWallReinforced", root), Has.Length.EqualTo(450));
                    Assert.That(FindItems("CMWallReinforced", parallel), Has.Length.EqualTo(450));
                    Assert.That(hive.Patrols.Count, Is.EqualTo(34));
                    var navigation = server.System<Content.Server.NPC.Pathfinding.PathfindingSystem>();
                    foreach (var sector in new[] { root, parallel })
                    {
                        var left = navigation.GetPoly(new EntityCoordinates(sector, 7.5f, 10.5f));
                        var right = navigation.GetPoly(new EntityCoordinates(sector, 8.5f, 10.5f));
                        Assert.That(left, Is.Not.Null);
                        Assert.That(right, Is.Not.Null);
                        Assert.That(left!.Neighbors.Count(node => node == right), Is.EqualTo(1), "Landing route crosses a navigation chunk boundary");
                        Assert.That(right!.Neighbors.Count(node => node == left), Is.EqualTo(1));
                        Assert.That(left.Neighbors, Does.Not.Contain(left));
                    }
                    Assert.That(FindItems("RMCPvERunner", root), Has.Length.EqualTo(18));
                    foreach (var (caste, squadCount, soloCount) in new[]
                             {
                                 ("RMCPvEDrone", 5, 3), ("RMCPvESpitter", 4, 2), ("RMCPvEDefender", 5, 2), ("RMCPvEHunter", 2, 1),
                             })
                    {
                        var guards = FindItems(caste, root);
                        Assert.That(guards, Has.Length.EqualTo(squadCount), caste);
                        Assert.That(guards.Count(uid => Pos(uid).LocalPosition.X is >= 48 and < 79 && Pos(uid).LocalPosition.Y >= -32), Is.EqualTo(2), caste);
                        Assert.That(FindItems(caste, parallel), Has.Length.EqualTo(soloCount), caste);
                        Assert.That(FindItems(caste, hubMap), Is.Empty, caste);
                    }
                    Assert.That(Pos(FindItems("RMCPvEBroodCore", root).Single()).Coordinates, Is.EqualTo(Site(70, -7)));
                    Assert.That(FindItems("XenoNest", root), Has.Length.EqualTo(14));
                    for (var y = -64; y <= 31; y++)
                    {
                        Assert.That(turf.IsTileBlocked(root, new Vector2i(-64, y), CollisionGroup.MobMask), Is.True);
                        Assert.That(turf.IsTileBlocked(root, new Vector2i(111, y), CollisionGroup.MobMask), Is.True);
                    }
                    for (var x = -64; x <= 111; x++)
                    {
                        Assert.That(turf.IsTileBlocked(root, new Vector2i(x, -64), CollisionGroup.MobMask), Is.True);
                        Assert.That(turf.IsTileBlocked(root, new Vector2i(x, 31), CollisionGroup.MobMask), Is.True);
                    }
                    Assert.That(Pos(solo).MapUid, Is.EqualTo(parallel));
                    Assert.That(parallel, Is.Not.EqualTo(root));
                    Assert.That(manager.GetComponent<PveRaidMapComponent>(parallel).Patrols, Has.Count.EqualTo(19));
                    Assert.That(hive.Contact, Is.Null);
                    foreignJournal = FindItems("PveFieldJournal", parallel).Single();
                    transform.SetCoordinates(foreignJournal, Site(8, 8));
                    scout = hive.Patrols[0].Mob;
                    wing = hive.Patrols[1].Mob;
                    Assert.That(Pos(scout).Coordinates, Is.Not.EqualTo(Site(22, 3)));
                    Assert.That(FindItems("RMCPvERunner", hubMap), Is.Empty);
                });
                FixedPoint2 ClawDamage(EntityUid uid) => manager.GetComponent<DamageableComponent>(uid).Damage.DamageDict.GetValueOrDefault("Slash");
                var before = ClawDamage(team[0]);
                EntityUid crossing = default;
                await server.WaitPost(() =>
                {
                    crossing = manager.SpawnEntity("RMCPvEDrone", Site(21, -5));
                    server.System<Content.Server.NPC.HTN.HTNSystem>().SetHTNEnabled((crossing,
                        manager.GetComponent<Content.Server.NPC.HTN.HTNComponent>(crossing)), false);
                    transform.SetCoordinates(scout, Site(22, -5));
                    transform.SetCoordinates(wing, Site(22, -20));
                    transform.SetCoordinates(team[0], Site(19, -5));
                    manager.GetComponent<PveRaidMapComponent>(root).NextScan = default;
                });
                await pair.RunSeconds(1);
                await server.WaitAssertion(() =>
                {
                    var hive = manager.GetComponent<PveRaidMapComponent>(root);
                    Assert.That(hive.Contact, Is.Not.Null);
                    var neighbor = manager.GetComponent<PveRaidMapComponent>(parallel);
                    Assert.That(neighbor.Contact, Is.Null);
                    Assert.That(neighbor.Patrols.All(p => Pos(p.Mob).MapUid == parallel &&
                        !manager.HasComponent<NPCMeleeCombatComponent>(p.Mob)), Is.True);
                    Assert.That(manager.GetComponent<NPCMeleeCombatComponent>(scout).Target, Is.EqualTo(team[0]));
                    var actions = server.System<Content.Shared.Actions.SharedActionsSystem>();
                    var leap = actions.GetAction(manager.GetComponent<PveHunterComponent>(scout).Ability);
                    Assert.That(actions.ValidAction(leap!.Value), Is.False, "A clear three-tile pounce spends the native cooldown");
                    Assert.That(manager.GetComponent<Content.Shared._RMC14.Xenonids.Leap.XenoLeapComponent>(scout).LastHit,
                        Is.EqualTo(team[0]), "The leap must reach the marine past a friendly drone");
                    Assert.That(manager.GetComponent<DamageableComponent>(crossing).TotalDamage, Is.EqualTo(FixedPoint2.Zero));
                    Assert.That(manager.HasComponent<Content.Shared._RMC14.Xenonids.Leap.LeapIncapacitatedComponent>(crossing), Is.False);
                    manager.DeleteEntity(crossing);
                    Assert.That(manager.HasComponent<NPCMeleeCombatComponent>(wing), Is.False);
                    Assert.That(manager.GetComponent<NPCSteeringComponent>(wing).Coordinates, Is.EqualTo(hive.Contact!.Value));
                });
                await pair.RunSeconds(2);
                await server.WaitPost(() =>
                {
                    var received = ClawDamage(team[0]) - before;
                    TestContext.Out.WriteLine($"PvE claws: patrol after pounce in 3s: {received}");
                    Assert.That(received >= 20, Is.True, $"Runner barely scratched a marine after pouncing: {received}");
                    Assert.That(Pos(wing).LocalPosition.Y, Is.GreaterThan(-18), "A second patrol must actually approach the report");
                    transform.SetCoordinates(team[0], targets[0]);
                });
                await pair.RunSeconds(1);
                await server.WaitAssertion(() =>
                {
                    var report = manager.GetComponent<PveRaidMapComponent>(root).Contact;
                    Assert.That(report.HasValue && report.Value.Position.Y < 0, Is.True, "Keep the last sighting, not the hidden marine");
                    Assert.That(manager.HasComponent<NPCMeleeCombatComponent>(scout), Is.False);
                });
                await server.ResolveDependency<IServerDbManager>().UpdatePlayerRecordAsync(peers[3].UserId,
                    peers[3].Name, System.Net.IPAddress.Loopback, null);
                await server.WaitPost(() => server.System<MobStateSystem>().ChangeMobState(solo, MobState.Dead));
                await MeasureTicks("wipe", 9);
                await server.WaitAssertion(() =>
                {
                    Assert.That(manager.EntityExists(parallel), Is.False);
                    Assert.That(manager.Count<PveRaidMapComponent>(), Is.EqualTo(1));
                    Assert.That(FindItems("RMCPvERunner", parallel), Is.Empty);
                    Assert.That(manager.GetComponent<PveRaidMapComponent>(root).Contact, Is.Null);
                    Assert.That(manager.GetComponent<NPCSteeringComponent>(wing).Coordinates.Position.Y, Is.LessThan(-10));
                    // The metal wall between these cells must block a report even at close range.
                    transform.SetCoordinates(scout, Site(19, -2));
                    transform.SetCoordinates(team[0], Site(19, 2));
                    Assert.That(server.System<Content.Server.Interaction.InteractionSystem>().InRangeUnobstructed(
                        scout, team[0], 8f, CollisionGroup.Opaque), Is.False);
                    transform.SetCoordinates(wing, Site(22, -20));
                    Assert.That(manager.GetComponent<PveHunterComponent>(scout).Ambush, Is.Null, "Teleporting makes no step");
                });
                void Step(bool enabled) => server.System<SharedMoverController>().SetVelocityDirection(
                    (team[0], manager.GetComponent<InputMoverComponent>(team[0])), Direction.East, 0, enabled);
                await server.WaitPost(() => Step(true));
                await pair.RunTicksSync(2);
                await server.WaitPost(() =>
                {
                    Step(false);
                    transform.SetCoordinates(team[0], targets[0]);
                });
                await pair.RunSeconds(1);
                await server.WaitAssertion(() =>
                {
                    Assert.That(manager.GetComponent<PveRaidMapComponent>(root).Contact, Is.Null);
                    Assert.That(manager.HasComponent<NPCMeleeCombatComponent>(scout), Is.False);
                    Assert.That(manager.GetComponent<PveHunterComponent>(wing).Ambush, Is.Null);
                    var intercept = manager.GetComponent<PveHunterComponent>(scout).Ambush;
                    Assert.That(intercept, Is.Not.Null);
                    Assert.That(intercept!.Value.Position.X, Is.EqualTo(21.5f).Within(0.1f));
                    Assert.That(intercept.Value.Position.Y, Is.EqualTo(2.5f).Within(0.1f));
                    Assert.That(manager.GetComponent<NPCSteeringComponent>(scout).Coordinates, Is.EqualTo(intercept.Value),
                        "Intercept ahead of the audible step, not the marine's new position");
                });
                await pair.RunSeconds(3);
                await server.WaitAssertion(() =>
                {
                    Assert.That(manager.GetComponent<PveHunterComponent>(scout).Ambush, Is.Null);
                    Assert.That(manager.GetComponent<NPCSteeringComponent>(scout).Coordinates.Position.X, Is.EqualTo(22.5f),
                        "Resume the scout's original north-south patrol");
                });

                var spitter = FindItems("RMCPvESpitter", root).Single(uid => Pos(uid).LocalPosition.Y > 0);
                var victim = team[1];
                var wounds = manager.GetComponent<DamageableComponent>(victim).Damage;
                var acidBefore = wounds.DamageDict.GetValueOrDefault("Heat");
                var core = FindItems("RMCPvEBroodCore", root).Single();
                var magazines = FindItems("CMMagazineRifleM54CExt", root).Length;
                var apMags = FindItems("CMMagazineRifleM54CAP", root).Length;
                await server.WaitPost(() =>
                {
                    EquipMarine(victim, "CMArmorM3Heavy");
                    transform.SetCoordinates(spitter, Site(66, 3));
                    transform.SetCoordinates(victim, Site(62, 3));
                    manager.GetComponent<PveRaidMapComponent>(root).NextScan = default;
                    server.System<DamageableSystem>().TryChangeDamage(core,
                        new DamageSpecifier { DamageDict = { ["Blunt"] = 250 } }, ignoreResistances: true);
                });
                await pair.RunSeconds(1);
                await server.WaitAssertion(() =>
                {
                    var hunter = manager.GetComponent<PveHunterComponent>(spitter);
                    Assert.That(hunter.Aiming, Is.True);
                    Assert.That(manager.HasComponent<NPCMeleeCombatComponent>(spitter), Is.False);
                    var burn = manager.GetComponent<DamageableComponent>(victim).Damage.DamageDict.GetValueOrDefault("Heat") - acidBefore;
                    TestContext.Out.WriteLine($"PvE claws: spitter acid vs heavy: {burn}");
                    Assert.That(burn >= 5, Is.True, $"Spit at four tiles vs heavy M3: {burn} heat");
                    Assert.That(manager.EntityExists(core), Is.False);
                    Assert.That(manager.GetComponent<PveRaidMapComponent>(root).Objectives.Single(g => g.Bonus == 0).Count, Is.EqualTo(assault ? 1 : 0));
                    Assert.That(FindItems("CMMagazineRifleM54CExt", root), Has.Length.EqualTo(magazines + 2));
                    Assert.That(FindItems("CMMagazineRifleM54CAP", root), Has.Length.EqualTo(apMags + 1));
                    transform.SetCoordinates(victim, targets[1]);

                    // Use the same light attack on a fellow xeno and an armored marine.
                    var melee = server.System<SharedMeleeWeaponSystem>();
                    var castes = new[] { "RMCPvERunner", "RMCPvEDrone", "RMCPvEDefender", "RMCPvESpitter", "RMCPvEHunter" };
                    for (var i = 0; i < castes.Length; i++)
                    {
                        var attacker = manager.SpawnEntity(castes[i], Site(8, 9));
                        var ally = manager.SpawnEntity(castes[(i + 1) % castes.Length], Site(8, 8));
                        server.System<SharedCombatModeSystem>().SetInCombatMode(attacker, true);
                        var injury = manager.GetComponent<DamageableComponent>(ally);
                        var prior = injury.TotalDamage;
                        Assert.That(melee.AttemptLightAttack(attacker, attacker, manager.GetComponent<MeleeWeaponComponent>(attacker), ally), Is.True);
                        Assert.That(injury.TotalDamage, Is.EqualTo(prior), $"{castes[i]} clawed another caste");
                        manager.DeleteEntity(attacker);
                        manager.DeleteEntity(ally);
                    }
                    TestContext.Out.WriteLine("PvE claws: no friendly damage across all five castes");
                    foreach (var caste in castes)
                    {
                        var previous = FixedPoint2.New(100);
                        foreach (var suit in new[] { null, "CMArmorM3Light", "CMArmorM3Medium", "CMArmorM3Heavy" })
                        {
                            var marine = manager.SpawnEntity("CMMobHuman", Site(8, 8));
                            EquipMarine(marine, suit);
                            var xeno = manager.SpawnEntity(caste, Site(8, 9));
                            server.System<SharedCombatModeSystem>().SetInCombatMode(xeno, true);
                            Assert.That(melee.AttemptLightAttack(xeno, xeno, manager.GetComponent<MeleeWeaponComponent>(xeno), marine), Is.True, caste);
                            var slash = ClawDamage(marine);
                            TestContext.Out.WriteLine($"PvE claws: {caste} vs {suit ?? "uniform"}: {slash}");
                            Assert.That(slash >= (suit == null ? 15 : 4) && slash < previous, Is.True, $"{caste} vs {suit ?? "uniform"}: {slash} slash");
                            previous = slash;
                            manager.DeleteEntity(xeno);
                            manager.DeleteEntity(marine);
                        }
                    }
                });
                if (assault)
                {
                    await CheckRooms(pair, root, team);
                    await CheckResin(pair, root);
                    await CheckSpitter(pair, root, team);
                    await CheckTactics(pair, root, team);
                    await CheckFireRescue(pair, root, team);
                    await CheckAbduction(pair, root, team);
                    await CheckDefender(pair, root, team[1]);
                    TestContext.Out.WriteLine("PvE tactics: resin, pursuit, physical recovery and nest delivery passed");
                }
            }
            if (contract == "ambush")
            {
                await server.WaitAssertion(() =>
                {
                    Assert.That(FindItems("RMCWeaponRifleM54CStripped", root), Has.Length.EqualTo(4));
                    Assert.That(FindItems("RMCPvERunner", root), Is.Empty);
                    // The squad takes the ambush without firing back before testing evacuation.
                    foreach (var member in team)
                        EquipMarine(member, "CMArmorM3Heavy");
                });
                await pair.RunSeconds(7);
                await server.WaitAssertion(() =>
                {
                    CheckClimate("training, M3 heavy", root, team[0]);
                    Assert.That(FindItems("RMCPvERunner", root), Has.Length.EqualTo(4));
                    Assert.That(server.EntMan.GetComponent<PveRaidMapComponent>(root).Patrols, Has.Count.EqualTo(4),
                        "Ambush runners must belong to this operation's coordinator");
                    Assert.That(FindItems("RMCPvERunner", hubMap), Is.Empty);
                });
                await pair.RunSeconds(5);
                await server.WaitAssertion(() =>
                {
                    var hits = team.Select(uid => server.EntMan.GetComponent<DamageableComponent>(uid)
                        .Damage.DamageDict.GetValueOrDefault("Slash")).ToArray();
                    TestContext.Out.WriteLine($"PvE claws: ambush vs heavy squad: {string.Join(", ", hits)}");
                    Assert.That(hits.Any(damage => damage >= 4), Is.True, "Runners must injure armored marines");
                });
            }
            await server.WaitPost(() =>
            {
                Assert.That(team.All(uid => server.EntMan.GetComponent<TransformComponent>(uid).MapUid == root), Is.True);
                Assert.That(FindItems("RMCPvEFlightLog", root), Has.Length.EqualTo(contract == "free" || assault ? 0 : 1));
                if (colony && !assault)
                {
                    var tapes = FindItems("PveSalvageTape", root);
                    tape = tapes[0];
                    extraTape = tapes[1];
                    relay = FindItems("PveSalvageRelay", root).First();
                    copy = FindItems("PveSalvageCopy", root).First();
                    Assert.That(server.System<InventorySystem>().TryGetSlotEntity(team[0], "back", out var pack), Is.True);
                    foreach (var find in new[] { tape, extraTape, relay, copy })
                    {
                        transform.SetCoordinates(team[0], server.EntMan.GetComponent<TransformComponent>(find).Coordinates);
                        Assert.That(server.System<StorageSystem>().PlayerInsertEntityInWorld(pack!.Value, team[0], find), Is.True);
                    }
                    var original = FindItems("RMCPvEFlightLog", root).Single();
                    transform.SetCoordinates(team[0], server.EntMan.GetComponent<TransformComponent>(original).Coordinates);
                    Assert.That(server.System<SharedHandsSystem>().TryPickup(team[0], original), Is.True);
                    Assert.That(raids.TryCall(team[0]), Is.False);
                    transform.SetCoordinates(team[0], new EntityCoordinates(root, 8.5f, 14.5f));
                }
                if (assault)
                    transform.SetCoordinates(team[0], new EntityCoordinates(root, 8.5f, 14.5f));
                transform.SetCoordinates(team[1], new EntityCoordinates(root, 8.5f, 14.5f));
                if (!colony)
                    Assert.That(raids.TryCall(team[1]), Is.True);
            });
            var operation = server.EntMan.GetComponent<PveRaidMapComponent>(root);
            if (assault)
            {
                await server.WaitPost(() => server.System<MobStateSystem>().ChangeMobState(
                    FindItems("RMCPvEDrone", root).First(), MobState.Dead));
                await pair.RunSeconds(1);
            }
            // Fallen hunters leave the active patrol; their bodies remain on LV-624 for sampling.
            var enemies = operation.Patrols.Select(p => p.Mob).ToArray();
            if (colony)
                await Select(await OpenPanel(FindItems("PveCall", root).Single()), "flight");
            await pair.RunSeconds(3);
            if (colony)
            {
                var carrier = team[0];
                await server.WaitAssertion(() => Assert.That(server.System<TurfSystem>().IsTileBlocked(
                    root, new Vector2i(8, 15), CollisionGroup.MobMask), Is.False, "Ramp should be open"));
                void Board(bool enabled) => server.System<SharedMoverController>().SetVelocityDirection(
                    (carrier, server.EntMan.GetComponent<InputMoverComponent>(carrier)), Direction.North, 0, enabled);
                await server.WaitPost(() => Board(true));
                await pair.RunSeconds(2);
                await server.WaitPost(() => Board(false));
            }
            await server.WaitPost(() =>
            {
                var ship = server.EntMan.GetComponent<PveRaidMapComponent>(root).Alamo!.Value;
                if (colony)
                    Assert.That(server.EntMan.GetComponent<TransformComponent>(team[0]).ParentUid, Is.EqualTo(ship));
                if (casualties && contract == "disk")
                    server.EntMan.SpawnEntity("RMCPvEFlightLog", new EntityCoordinates(ship, 0.5f, -3.5f));
                if (contract == "ambush")
                    transform.SetCoordinates(FindItems("RMCPvEFlightLog", root).Single(), new EntityCoordinates(ship, 0.5f, -3.5f));
                for (var i = colony ? 1 : 0; i < (casualties ? 2 : team.Length); i++)
                {
                    if (i == 3)
                        Assert.That(raids.TryReturn(team[0]), Is.False);
                    transform.SetCoordinates(team[i], new EntityCoordinates(ship, i % 2 + 0.5f, -3.5f + i / 2));
                }
                if (colony)
                    transform.SetCoordinates(team[0], new EntityCoordinates(ship, 0.5f, -2.5f));
                else if (!casualties)
                {
                    if (contract == "free")
                    {
                        var home = server.EntMan.GetComponent<TransformComponent>(solo).Coordinates;
                        transform.SetCoordinates(solo, new EntityCoordinates(ship, 1.5f, -2.5f));
                        Assert.That(raids.TryReturn(solo), Is.False);
                        Assert.That(raids.TryReturn(team[2]), Is.False, "A passenger from another flight is not cargo");
                        transform.SetCoordinates(solo, home);
                    }
                    Assert.That(raids.TryReturn(team[2]), Is.True);
                }
            });
            EntityUid medicalCarrier = default;
            if (colony)
            {
                var ship = operation.Alamo!.Value;
                var bay = new EntityCoordinates(ship, 0.5f, -2.5f);
                await server.WaitPost(() =>
                {
                    transform.SetCoordinates(team[3], targets[3]);
                    transform.SetCoordinates(foreignJournal, bay);
                    if (!assault)
                    {
                        var disk = operation.Objectives.Single(g => g.Bonus == 0).Items.Single();
                        Assert.That(server.System<SharedHandsSystem>().TryDrop(team[0], disk), Is.True);
                        transform.SetCoordinates(disk, targets[0]);
                        server.EntMan.SpawnEntity("RMCPvEFlightLog", bay);
                    }
                });
                await server.WaitAssertion(() => CheckClimate("Alamo docked", ship, team[0]));
                await OpenPanel(FindItems("PveReturn", root).Single());
                await pair.Client.WaitAssertion(() =>
                {
                    Assert.That(PanelLabels(), Does.Contain("В проходе 3 из 4"));
                    Assert.That(PanelLabels(), Does.Contain(assault ? "Ядро уничтожено" : "Красного диска нет на борту"));
                    Assert.That(PanelLabels(), Does.Contain(assault ? "$700 каждому" : "Без выплаты"));
                    Assert.That(Controls(PanelWindow().Contents).OfType<Button>().Single(b => b.Text == "Вернуться на Waypoint").Disabled, Is.True);
                });
                await server.WaitPost(() =>
                {
                    medicalCarrier = BoardPatient(pair, ship, team, assault);
                    if (!assault)
                        transform.SetCoordinates(operation.Objectives.Single(g => g.Bonus == 0).Items.Single(), bay);
                });
                await pair.RunTicksSync(38);
                await pair.Client.WaitAssertion(() =>
                {
                    var labels = PanelLabels();
                    Assert.That(labels, Does.Contain("На борту 4 из 4"));
                    Assert.That(labels, Does.Contain(assault ? "В стазисе" : "На носилках"));
                    Assert.That(labels, Does.Contain(assault ? "Ядро уничтожено" : "Красный диск на борту"));
                    Assert.That(labels, Does.Contain(assault ? "$700 каждому" : "$350 каждому"));
                    Assert.That(labels, Does.Contain("+$150 · Журнал инженера не на борту"), "The other raid's original must not pay");
                    if (assault)
                        Assert.That(labels, Does.Contain("+$200 · Убито дронов · 1/2"));
                    Click("Вернуться на Waypoint");
                });
                await pair.RunTicksSync(12);
            }
            if (casualties)
            {
                // Dummy sessions skip the login handshake that records accounts before mid-round joins.
                var db = server.ResolveDependency<IServerDbManager>();
                foreach (var peer in peers.Skip(1).Take(2))
                    await db.UpdatePlayerRecordAsync(peer.UserId, peer.Name, System.Net.IPAddress.Loopback, null);
                await server.WaitPost(() => server.System<MobStateSystem>().ChangeMobState(team[2], MobState.Dead));
                await server.RemoveDummySession(peers[2]);
                await pair.RunSeconds(2);
                await server.WaitAssertion(() =>
                {
                    Assert.That(server.System<MobStateSystem>().IsDead(team[2]), Is.True);
                    Assert.That(FindItems("PveCasualtyTag", root), Has.Length.EqualTo(1), "One physical tag per fallen squadmate");
                    Assert.That(raids.TryReturn(team[0]), Is.False);
                });
                var rejoined = await server.AddDummySession(peers[2].Name);
                await pair.RunTicksSync(5);
                Assert.That(rejoined.AttachedEntity, Is.EqualTo(team[3]));
                await server.RemoveDummySession(rejoined);
                await pair.RunSeconds(32);
                await server.WaitAssertion(() =>
                {
                    CheckClimate("Alamo", operation.Alamo!.Value, team[0]);
                    if (contract == "disk")
                    {
                        var spot = new EntityCoordinates(operation.Alamo!.Value, 0.5f, -2.5f);
                        medicalCarrier = server.EntMan.SpawnEntity("CMBodyBag", spot);
                        transform.SetCoordinates(team[2], spot);
                        Assert.That(server.System<Content.Shared.Storage.EntitySystems.SharedEntityStorageSystem>()
                            .Insert(team[2], medicalCarrier), Is.True);
                    }
                    Assert.That(raids.TryReturn(team[0]), Is.True,
                        "A casualty and a disconnected teammate must not trap the crew");
                });
            }
            Assert.That(enemies.Any(id => server.EntMan.EntityExists(id)), Is.False);
            Assert.That(operation.Patrols, Is.Empty);
            Assert.That(operation.Contact, Is.Null);
            Assert.That(operation.AmbushAt, Is.Null);
            var transitMap = operation.Transit!.Value;
            var dropship = operation.Alamo!.Value;
            await server.WaitAssertion(() => CheckClimate("Alamo transit", dropship, team[0]));
            if (colony)
                await MeasureTicks("return", 6);
            else
                await pair.RunSeconds(6);
            await server.WaitAssertion(() =>
            {
                Assert.That(server.EntMan.EntityExists(root), Is.False);
                CheckClimate("Waypoint return", server.EntMan.GetComponent<TransformComponent>(team[0]).GridUid!.Value, team[0]);
                Assert.That(server.EntMan.EntityExists(transitMap), Is.False);
                Assert.That(server.EntMan.EntityExists(dropship), Is.False);
                if (colony)
                {
                    Assert.That(server.System<MobStateSystem>().IsAlive(team[3]), Is.True);
                    var landed = server.EntMan.GetComponent<TransformComponent>(team[3]);
                    CheckClimate("Waypoint medevac", landed.GridUid!.Value, team[3]);
                    Assert.That(Vector2.Distance(landed.LocalPosition, new Vector2(40.5f, 19.5f)), Is.LessThan(1.5f));
                    Assert.That(server.EntMan.GetComponent<TransformComponent>(medicalCarrier).MapUid, Is.EqualTo(hubMap));
                    Assert.That(server.EntMan.GetComponent<Content.Shared.Foldable.FoldableComponent>(medicalCarrier).IsFolded, Is.True);
                    Assert.That(server.System<Content.Shared.Buckle.SharedBuckleSystem>().IsBuckled(team[3]), Is.False);
                }
                Assert.That(server.EntMan.Count<PveRaidMapComponent>(), Is.Zero);
                Assert.That(FindItems("CMFirstAidKitFilled", hubMap), Has.Length.EqualTo(kits));
                foreach (var session in peers.Prepend(leader))
                {
                    var personal = new ResPath($"/pve-stash/{session.UserId.UserId:N}");
                    var paid = (assault || recover) && session != peers[3] &&
                        (!casualties || session == leader || session == peers[0]);
                    var wipeClaim = assault && session == peers[3];
                    var bodyPay = contract == "disk" && session == leader;
                    Assert.That(files.IsDir(personal) && files.DirectoryEntries(personal).Any(), Is.EqualTo(paid || wipeClaim || bodyPay), session.Name);
                    if (bodyPay)
                        Assert.That(files.ReadAllText(personal / files.DirectoryEntries(personal).Single()), Does.Contain("count: 200"));
                    if (wipeClaim)
                        Assert.That(files.ReadAllText(personal / files.DirectoryEntries(personal).Single()), Does.Contain("count: 175"));
                    if (paid)
                        Assert.That(files.DirectoryEntries(personal).Single(), Does.EndWith(".yml"));
                    Assert.That(files.Exists(new ResPath($"/pve-quests/{session.UserId.UserId:N}/{contract}.dat")),
                        Is.EqualTo(paid), session.Name);
                }
                if (casualties)
                {
                    if (contract == "disk")
                    {
                        foreach (var id in new[] { medicalCarrier, team[2] })
                            Assert.That(server.EntMan.GetComponent<TransformComponent>(id).MapUid, Is.EqualTo(hubMap));
                        Assert.That(server.System<MobStateSystem>().IsDead(team[2]), Is.True);
                        Assert.That(operation.Patient, Is.Null);
                    }
                    else
                        Assert.That(server.EntMan.EntityExists(team[2]), Is.False);
                    Assert.That(server.EntMan.EntityExists(team[3]), Is.False);
                    Assert.That(peers[1].AttachedEntity, Is.Null);
                    Assert.That(server.System<MindSystem>().TryGetMind(peers[2].UserId, out _, out _), Is.False);
                }
                foreach (var member in team.Take(casualties ? 2 : team.Length))
                {
                    Assert.That(server.EntMan.GetComponent<TransformComponent>(member).MapID, Is.EqualTo(ticker.DefaultMap));
                    Assert.That(raids.SquadOrder(member, ["status"]), Is.True);
                }
                Assert.That(raids.SquadOrder(team[1], ["contract", "free"]), Is.False);
                Assert.That(raids.TryDeploy(team[0], out _), Is.False, "Confirm readiness again after returning");
                Assert.That(raids.SquadOrder(team[0], ["contract", "sweep"]), Is.EqualTo(contract == "lv624"));
            });
            if (contract == "lv624")
            {
                var buyer = team[0];
                var hand = server.System<SharedHandsSystem>();
                var journal = server.System<PveStashSystem>();
                int Earnings() => journal.Cash(buyer).Sum(b => b.Comp.Count);
                var initialCash = Earnings();
                await server.WaitAssertion(() =>
                {
                    Assert.That(server.System<InventorySystem>().TryGetSlotEntity(buyer, "back", out var pack), Is.True);
                    var inventory = server.EntMan.GetComponent<StorageComponent>(pack!.Value);
                    foreach (var find in new[] { tape, extraTape, relay, copy })
                        Assert.That(inventory.StoredItems.ContainsKey(find), Is.True);
                    Assert.That(hand.TryPickup(buyer, tape), Is.True);
                });
                var giver = await Visit("PveLiaison", -2);
                var token = $"tape:{server.EntMan.GetNetEntity(tape)}";
                await Select(giver, "submit", $"tape:{server.EntMan.GetNetEntity(extraTape)}");
                Assert.That(hand.GetActiveItem(buyer), Is.EqualTo(tape));
                await pair.Client.WaitAssertion(() => Click(Loc.GetString("pve-job-submit", ("pay", "$300"))));
                await pair.RunTicksSync(12);
                Assert.That(Earnings(), Is.EqualTo(initialCash + 300));
                Assert.That(server.EntMan.EntityExists(tape), Is.False);
                Assert.That(journal.Completed(leader.UserId.UserId, "personal-tape"), Is.True);
                await pair.Client.WaitAssertion(() =>
                {
                    var offers = Controls(PanelWindow().Contents).OfType<Button>().Where(b => b.VisibleInTree && !b.Disabled);
                    Assert.That(offers.Count(b => b.Text?.StartsWith("Выбрать:") == true), Is.EqualTo(2), "Вейл предлагает выбор после сдачи кассеты");
                    Click(Loc.GetString("pve-job-choose", ("title", Loc.GetString("pve-job-copy")), ("pay", "$350")));
                });
                await pair.RunTicksSync(12);
                await Select(giver, "submit", token);
                Assert.That(Earnings(), Is.EqualTo(initialCash + 300));
                await Select(giver, "job", "chip");
                Assert.That(journal.Accepted(leader.UserId.UserId, "personal-copy"), Is.True);
                Assert.That(journal.Accepted(leader.UserId.UserId, "personal-chip"), Is.False);
                Assert.That(journal.Accepted(leader.UserId.UserId, "personal-relay"), Is.True);
                await server.WaitAssertion(() =>
                {
                    foreach (var slotName in hand.EnumerateHands(buyer).ToArray())
                    {
                        hand.TrySetActiveHand(buyer, slotName);
                        if (hand.GetActiveItem(buyer) == null)
                            break;
                    }
                    Assert.That(hand.TryPickup(buyer, extraTape), Is.True);
                });
                var counter = await Visit("PveArms", -2);
                var sale = $"{server.EntMan.GetNetEntity(extraTape)}:90";
                await pair.Client.WaitAssertion(() =>
                    Press(Controls(PanelWindow().Contents).OfType<Button>().Single(b =>
                        b.VisibleInTree && b.Text?.StartsWith("Продать: кассета диспетчерской", StringComparison.OrdinalIgnoreCase) == true)));
                await pair.RunTicksSync(12);
                await Select(counter, "sell", sale);
                Assert.That(Earnings(), Is.EqualTo(initialCash + 390));
                Assert.That(server.EntMan.EntityExists(extraTape), Is.False);
                Assert.That(server.EntMan.EntityExists(relay), Is.True);
                TestContext.Out.WriteLine("PvE salvage: two tapes from one bag, $300 order + $90 sale, replay denied");
                await server.WaitAssertion(() =>
                {
                    foreach (var held in hand.EnumerateHeld(buyer).ToArray())
                        Assert.That(hand.TryDrop(buyer, held), Is.True);
                    Assert.That(hand.TryPickup(buyer, copy), Is.True);
                });
                giver = await Visit("PveLiaison", -2);
                await Select(giver, "submit", $"copy:{server.EntMan.GetNetEntity(copy)}");
                Assert.That(Earnings(), Is.EqualTo(350));
                await Select(giver, "job", "chip");
                await Select(giver, "job", "sample");
                await Select(giver, "job", "witness");
                Assert.That(journal.Accepted(leader.UserId.UserId, "personal-chip"), Is.False);
                Assert.That(journal.Accepted(leader.UserId.UserId, "personal-sample"), Is.False);
                Assert.That(journal.Accepted(leader.UserId.UserId, "personal-witness"), Is.True);
                TestContext.Out.WriteLine("PvE branch: copy chosen and paid, chip and sample locked, witness active");
                await pair.Client.WaitPost(() => PanelWindow().Close());
                await pair.RunTicksSync(5);
            }
            if (contract == "free")
                await CheckSquadSuccession(pair, team);
            if (casualties)
            {
                var missing = await server.AddDummySession(peers[2].Name);
                await pair.RunTicksSync(5);
                Assert.That(missing.UserId, Is.EqualTo(peers[2].UserId));
                Assert.That(missing.AttachedEntity, Is.Null);
                Assert.That(ticker.PlayerGameStatuses[missing.UserId], Is.EqualTo(PlayerGameStatus.NotReadyToPlay));
            }
        }
        EntityUid? backpack = null;
        EntityUid loot = default;
        ItemStorageLocation slot = default;
        if (late)
        {
            var raids = server.System<PveRaidSystem>();
            EntityUid marine = default;
            EntityUid destination = default;
            EntityUid disk = default;
            await Reject("pveraid", "cmd-pveraid-failed", "drop");
            await server.WaitPost(() => BoardAtHub(pair.Player!.AttachedEntity!.Value));
            await pair.WaitClientCommand("pveraid contract disk");
            await pair.WaitClientCommand("pveraid ready");
            await pair.WaitClientCommand("pveraid drop");
            await server.WaitPost(() =>
            {
                marine = pair.Player!.AttachedEntity!.Value;
                Assert.That(server.System<InventorySystem>().TryGetSlotEntity(marine, "back", out backpack), Is.True);
                var fall = server.EntMan.GetComponent<SkyFallingComponent>(marine);
                destination = fall.TargetCoordinates!.Value.EntityId;
                Assert.That(server.EntMan.HasComponent<PveRaidMapComponent>(destination), Is.True);
                Assert.That(raids.TryDeploy(marine, out _), Is.False);
                Assert.That(raids.TryEnd(destination), Is.False);
                Assert.That(raids.TryReturn(marine), Is.False);
            });
            await pair.RunSeconds(2);
            await server.WaitAssertion(() =>
            {
                Assert.That(server.EntMan.GetComponent<TransformComponent>(marine).MapUid, Is.EqualTo(destination));
                Assert.That(server.EntMan.HasComponent<ParaDroppingComponent>(marine), Is.True);
            });
            await pair.RunSeconds(4);
            await server.WaitPost(() =>
            {
                var items = server.EntMan.AllEntityQueryEnumerator<StackComponent, TransformComponent>();
                while (items.MoveNext(out var uid, out var stack, out var xform))
                {
                    if (xform.MapUid != destination || stack.StackTypeId != "CMGauze")
                        continue;

                    Assert.That(loot, Is.EqualTo(default(EntityUid)));
                    loot = uid;
                }

                var stacks = server.System<SharedStackSystem>();
                Assert.That(stacks.GetCount(loot), Is.EqualTo(10));
                stacks.SetCount(loot, 3);
                var bag = backpack!.Value;
                var storage = server.System<StorageSystem>();
                Assert.That(storage.PlayerInsertEntityInWorld(bag, marine, loot), Is.True);
                slot = server.EntMan.GetComponent<StorageComponent>(bag).StoredItems[loot];
                var logs = FindItems("RMCPvEFlightLog", destination);
                Assert.That(logs, Has.Length.EqualTo(1), "Expected a physical flight log in the contract sector");
                disk = logs.Single();
                var point = server.EntMan.GetComponent<TransformComponent>(disk).Coordinates;
                server.System<SharedTransformSystem>().SetCoordinates(marine, point);
                Assert.That(storage.PlayerInsertEntityInWorld(bag, marine, disk), Is.True);
            });
            await Reject("pvestash", "cmd-pvestash-failed", "list");
            await server.WaitAssertion(() => Assert.That(raids.TryReturn(marine), Is.False,
                "A marine on the ground must board the Alamo before extraction."));
            await Reject("pveraid", "cmd-pveraid-failed", "call");
            var mover = server.System<SharedMoverController>();
            void Walk(bool enabled) => mover.SetVelocityDirection(
                (marine, server.EntMan.GetComponent<InputMoverComponent>(marine)), Direction.North, 0, enabled);
            await server.WaitPost(() => server.System<SharedTransformSystem>().SetCoordinates(marine,
                new EntityCoordinates(destination, 8.5f, 14.5f)));
            await pair.WaitClientCommand("pveraid call");
            await Reject("pveraid", "cmd-pveraid-failed", "call");
            await pair.RunSeconds(3);
            await Reject("pveraid", "cmd-pveraid-failed", "return");
            var alamo = server.EntMan.GetComponent<PveRaidMapComponent>(destination).Alamo!.Value;
            await server.WaitPost(() => Walk(true));
            await pair.RunSeconds(1);
            await server.WaitPost(() => Walk(false));
            await server.WaitAssertion(() =>
            {
                var aboard = server.EntMan.GetComponent<TransformComponent>(marine);
                Assert.That(aboard.GridUid, Is.EqualTo(alamo), $"Failed to walk through the aft ramp: {aboard.Coordinates}");
                Assert.That(aboard.LocalPosition.Y, Is.GreaterThan(-4));
            });
            EntityUid parcel = default;
            EntityUid gauze = default;
            EntityUid stowed = default;
            EntityUid leftBehind = default;
            EntityUid lostCargo = default;
            await server.WaitPost(() =>
            {
                var bay = new EntityCoordinates(alamo, 0.5f, -3.5f);
                parcel = server.EntMan.SpawnEntity("CMBackpackMarine", bay);
                gauze = server.EntMan.SpawnEntity("CMGauze10", bay);
                Assert.That(server.System<StorageSystem>().Insert(parcel, gauze, out _, out _), Is.True);
                var lockers = server.EntMan.AllEntityQueryEnumerator<StorageComponent, TransformComponent>();
                while (lockers.MoveNext(out var uid, out _, out var transform))
                {
                    if (transform.GridUid != alamo || server.EntMan.GetComponent<MetaDataComponent>(uid).EntityPrototype?.ID != "RMCDropshipStorageCompartment")
                        continue;

                    stowed = server.EntMan.SpawnEntity("CMGauze1", bay);
                    Assert.That(server.System<StorageSystem>().Insert(uid, stowed, out _, out _), Is.True);
                    break;
                }
                Assert.That(stowed, Is.Not.EqualTo(default(EntityUid)));
                leftBehind = server.EntMan.SpawnEntity("CMGauze1", new EntityCoordinates(destination, 8.5f, 15.5f));
                lostCargo = server.EntMan.SpawnEntity("CMGauze1", new EntityCoordinates(alamo, 0.5f, -2.5f));
            });
            await pair.WaitClientCommand("pveraid return");
            EntityUid transit = default;
            await server.WaitAssertion(() =>
            {
                var passenger = server.EntMan.GetComponent<TransformComponent>(marine);
                Assert.That(passenger.GridUid, Is.EqualTo(alamo), "Stay aboard during the return flight");
                transit = passenger.MapUid!.Value;
                Assert.That(transit, Is.Not.EqualTo(destination));
                Assert.That(passenger.MapID, Is.Not.EqualTo(ticker.DefaultMap));
                Assert.That(server.EntMan.GetComponent<TransformComponent>(parcel).GridUid, Is.EqualTo(alamo));
                Assert.That(raids.TryEnd(destination), Is.False);
                Assert.That(server.EntMan.EntityExists(disk), Is.True);
                Assert.That(FindItems("CMFirstAidKitFilled", hubMap), Has.Length.EqualTo(kits));
            });
            await Reject("pveraid", "cmd-pveraid-failed", "return");
            await server.WaitPost(() =>
            {
                Assert.That(server.EntMan.GetComponent<PveRaidMapComponent>(destination).Cargo, Does.Contain(lostCargo));
                server.EntMan.DeleteEntity(lostCargo);
            });
            await pair.RunSeconds(6);
            await server.WaitAssertion(() =>
            {
                Assert.That(server.EntMan.HasComponent<ParaDroppingComponent>(marine), Is.False);
                Assert.That(server.EntMan.HasComponent<ParaDroppableComponent>(marine), Is.False);
                Assert.That(server.EntMan.EntityExists(destination), Is.False);
                Assert.That(server.EntMan.EntityExists(alamo), Is.False);
                Assert.That(server.EntMan.EntityExists(transit), Is.False);
                Assert.That(server.EntMan.EntityExists(leftBehind), Is.False);
                Assert.That(server.EntMan.EntityExists(disk), Is.False);
                Assert.That(FindItems("CMFirstAidKitFilled", hubMap), Has.Length.EqualTo(kits));
                Assert.That(server.EntMan.GetComponent<TransformComponent>(stowed).MapID, Is.EqualTo(ticker.DefaultMap));
                Assert.That(server.System<SharedStackSystem>().GetCount(stowed), Is.EqualTo(1));
                Assert.That(server.EntMan.GetComponent<TransformComponent>(parcel).MapID, Is.EqualTo(ticker.DefaultMap));
                Assert.That(server.EntMan.GetComponent<StorageComponent>(parcel).Container.ContainedEntities,
                    Is.EqualTo(new[] { gauze }));
                Assert.That(server.System<SharedStackSystem>().GetCount(gauze), Is.EqualTo(10));
                Assert.That(server.EntMan.GetComponent<TransformComponent>(marine).MapID, Is.EqualTo(ticker.DefaultMap));
                Assert.That(pair.Player!.AttachedEntity, Is.EqualTo(marine));
                Assert.That(server.System<InventorySystem>().TryGetSlotEntity(marine, "back", out var gear), Is.True);
                Assert.That(gear, Is.EqualTo(backpack));
                Assert.That(server.EntMan.GetComponent<StorageComponent>(gear!.Value).Container.ContainedEntities,
                    Is.EqualTo(new[] { loot }));
            });
        }
        var hands = server.System<SharedHandsSystem>();
        var solutions = server.System<SharedSolutionContainerSystem>();
        var kitId = "";
        EntityUid KitItem(EntityUid kit, string proto) => server.EntMan.GetComponent<StorageComponent>(kit)
            .Container.ContainedEntities.Single(uid => server.EntMan.GetComponent<MetaDataComponent>(uid).EntityPrototype?.ID == proto);
        try
        {
            if (late || contract is "lv624" or "hive" or "ambush")
            {
                var player = pair.Player!.AttachedEntity!.Value;
                var expected = contract == "hive" ? 700 : 350;
                var key = Path.GetFileNameWithoutExtension(files.DirectoryEntries(directory).Single());
                var locker = FindItems("PveLocker", hubMap).First();
                await server.WaitPost(() =>
                {
                    foreach (var held in hands.EnumerateHeld(player).ToArray())
                        Assert.That(hands.TryDrop(player, held), Is.True);
                    var position = server.EntMan.GetComponent<TransformComponent>(locker);
                    server.System<SharedTransformSystem>().SetCoordinates(player,
                        new EntityCoordinates(position.ParentUid, position.LocalPosition.X, position.LocalPosition.Y - 1));
                });
                await OpenPanel(locker);
                await pair.Client.WaitAssertion(() =>
                {
                    var search = Controls(PanelWindow().Contents).OfType<LineEdit>().Single(c => c.VisibleInTree);
                    search.SetText($"Наличные · ${expected}", invokeEvent: true);
                    Click("Забрать");
                });
                await pair.RunTicksSync(8);
                await Reject("pvestash", "cmd-pvestash-failed", "take", key);
                await server.WaitAssertion(() =>
                {
                    var cash = server.System<PveStashSystem>().Cash(player).Single();
                    Assert.That(cash.Comp.Count, Is.EqualTo(expected));
                    if (late || contract == "ambush")
                        server.EntMan.DeleteEntity(cash.Owner);
                    Assert.That(files.DirectoryEntries(directory), Is.Empty);
                });
                await pair.Client.WaitPost(() => PanelWindow().Close());
                await pair.RunTicksSync(5);
                if (contract is "lv624" or "hive")
                {
                    var shop = await Visit("PveArms", -2);
                    var bills = server.System<PveStashSystem>().Cash(player).Single();
                    var smgs = FindItems("WeaponSMGM63", hubMap).Length;
                    await server.WaitPost(() => Assert.That(hands.TryDrop(player, bills.Owner), Is.True));
                    // Send the old paid offer before the next panel refresh.
                    await Select(shop, "issue", "WeaponSMGM63");
                    await server.WaitAssertion(() =>
                    {
                        Assert.That(FindItems("WeaponSMGM63", hubMap), Has.Length.EqualTo(smgs));
                        Assert.That(hands.EnumerateHeld(player), Is.Empty);
                        Assert.That(bills.Comp.Count, Is.EqualTo(expected));
                        Assert.That(hands.TryPickup(player, bills.Owner), Is.True);
                    });
                    await Select(shop, "issue", "WeaponSMGM63");
                    await server.WaitAssertion(() =>
                    {
                        Assert.That(server.System<PveStashSystem>().Cash(player).Sum(b => b.Comp.Count), Is.EqualTo(expected - 350));
                        Assert.That(hands.EnumerateHeld(player).Any(item =>
                            server.EntMan.GetComponent<MetaDataComponent>(item).EntityPrototype?.ID == "WeaponSMGM63"), Is.True);
                    });
                    if (contract == "hive")
                    {
                        var gun = hands.EnumerateHeld(player).Single(item =>
                            server.EntMan.GetComponent<MetaDataComponent>(item).EntityPrototype?.ID == "WeaponSMGM63");
                        await server.WaitAssertion(() =>
                        {
                            foreach (var hand in hands.EnumerateHands(player).ToArray())
                            {
                                hands.TrySetActiveHand(player, hand);
                                if (hands.GetActiveItem(player) == gun)
                                    break;
                            }
                            Assert.That(hands.GetActiveItem(player), Is.EqualTo(gun));
                        });
                        await pair.RunTicksSync(38);
                        await pair.Client.WaitAssertion(() =>
                        {
                            var policy = Controls(PanelWindow().Contents).OfType<Button>().SingleOrDefault(button =>
                                button.VisibleInTree && button.Text?.StartsWith("Застраховать") == true);
                            Assert.That(policy, Is.Not.Null, "Insure the actual gun in the active hand before takeoff");
                            Assert.That(policy!.Text, Does.Contain("$35").And.Contain("$175"));
                            Press(policy);
                        });
                        await pair.RunTicksSync(10);
                        await Select(shop, "insure", $"{server.EntMan.GetNetEntity(gun)}:35");
                        Assert.That(server.System<PveStashSystem>().Cash(player).Sum(b => b.Comp.Count), Is.EqualTo(315));
                        await ClosePanels();
                        await RecoverCrew(pair, peers[0], gun, FindItems, WaitForLanding);
                    }
                    else
                        await ClosePanels();
                }
            }
            if (contract == "lv624")
            {
                var user = pair.Player!.AttachedEntity!.Value;
                var raids = server.System<PveRaidSystem>();
                var transform = server.System<SharedTransformSystem>();
                await server.WaitPost(() =>
                {
                    Assert.That(raids.SquadOrder(user, ["leave"]), Is.True);
                    foreach (var held in hands.EnumerateHeld(user).ToArray())
                        Assert.That(hands.TryDrop(user, held), Is.True);
                    BoardAtHub(user);
                });

                var recruit = peers[1];
                var novice = recruit.AttachedEntity!.Value;
                var firstSweep = Guid.Empty;
                foreach (var (mentoring, finish) in new[] { (false, false), (false, true), (true, false), (true, true) })
                {
                    if (mentoring && !finish)
                    {
                        await server.WaitAssertion(() => PrepareMentorSweep(pair, recruit, files));
                        await Visit("PveBriefingTable");
                        await pair.Client.WaitAssertion(() => Click("Вступить"));
                        await pair.RunTicksSync(12);
                        await pair.Client.WaitAssertion(() => Assert.That(PanelLabels(), Does.Contain("Зачистка   ·   $250")));
                        await ClosePanels();
                    }
                    var commander = mentoring ? novice : user;
                    EntityUid sector = default;
                    await server.WaitAssertion(() =>
                    {
                        BoardAtHub(user);
                        if (mentoring)
                        {
                            var deck = server.EntMan.GetComponent<TransformComponent>(user).ParentUid;
                            transform.SetCoordinates(novice, new EntityCoordinates(deck, 24.5f, 23.5f));
                            Assert.That(raids.SquadOrder(novice, ["ready"]), Is.True);
                        }
                        else
                            Assert.That(raids.SquadOrder(user, ["contract", "sweep"]), Is.True);
                        Assert.That(raids.SquadOrder(user, ["ready"]), Is.True);
                        Assert.That(raids.TryDeploy(commander, out sector), Is.True);
                    });
                    if (mentoring)
                        await WaitForLanding((user, sector), (novice, sector));
                    else
                        await WaitForLanding((user, sector));
                    var mission = server.EntMan.GetComponent<PveRaidMapComponent>(sector);
                    await server.WaitPost(() =>
                    {
                        var runners = FindItems("RMCPvERunner", sector);
                        Assert.That(mission.Objectives.Count(g => g.Bonus > 0), Is.EqualTo(2));
                        Assert.That(runners, Has.Length.EqualTo(mentoring ? 15 : 11));
                        var mobs = server.System<MobStateSystem>();
                        foreach (var runner in runners.Take(finish ? 3 : 2))
                            mobs.ChangeMobState(runner, MobState.Dead);
                        var core = FindItems("RMCPvEBroodCore", sector).Single();
                        server.System<DamageableSystem>().TryChangeDamage(core,
                            new DamageSpecifier { DamageDict = { ["Blunt"] = 250 } }, ignoreResistances: true);
                        transform.SetCoordinates(user, new EntityCoordinates(sector, 8.5f, 14.5f));
                        Assert.That(raids.TryCall(user), Is.True);
                    });
                    await pair.RunSeconds(3);
                    await server.WaitPost(() =>
                    {
                        Assert.That(mission.Objectives.Where(g => g.Bonus == 0).Select(g => g.Count), Is.EqualTo(new[] { finish ? 3 : 2, 1 }));
                        var cabin = new EntityCoordinates(mission.Alamo!.Value, 0.5f, -2.5f);
                        transform.SetCoordinates(user, cabin);
                        if (mentoring)
                            transform.SetCoordinates(novice, new EntityCoordinates(cabin.EntityId, 1.5f, -3.5f));
                        transform.SetCoordinates(FindItems("PveFieldJournal", sector).Single(), cabin);
                    });
                    await OpenPanel(FindItems("PveReturn", sector).Single());
                    await pair.Client.WaitAssertion(() =>
                    {
                        Assert.That(PanelLabels(), Does.Contain(finish ? "Три бегуна убиты · 3/3" : "Убито бегунов · 2/3"));
                        Assert.That(PanelLabels(), Does.Contain("Ядро уничтожено"));
                        Assert.That(PanelLabels(), Does.Contain(!finish ? "Без выплаты" : mentoring ? "$250 вам" : "$1150 каждому"));
                        Click("Вернуться на Waypoint");
                    });
                    await pair.RunSeconds(7);
                    Assert.That(mission.Payout, Is.EqualTo(finish ? 1150 : 0));
                    if (mentoring)
                    {
                        await CheckMentorSweep(pair, recruit, files, mission, firstSweep, finish);
                        continue;
                    }
                    await server.WaitAssertion(() =>
                    {
                        if (finish)
                            firstSweep = mission.ReserveId;
                        Assert.That(files.DirectoryEntries(directory).Count(), Is.EqualTo(finish ? 1 : 0));
                        Assert.That(raids.SquadOrder(user, ["contract", "sweep"]), Is.EqualTo(!finish));
                    });
                }

                var interact = server.System<Content.Server.Interaction.InteractionSystem>();
                var deaths = server.System<MobStateSystem>();
                EntityCoordinates At(EntityUid uid) => server.EntMan.GetComponent<TransformComponent>(uid).Coordinates;
                foreach (var (order, amount) in new (string, int)[]
                         {
                             ("tags", 700), ("recorder", 550), ("hunt", 450), ("armor", 750), ("power", 500),
                             ("relay", 1100), ("flora", 450), ("tissue", 650), ("supply", 400), ("broadcast", 1150),
                             ("lifeline", 1650), ("blackout", 950),
                         })
                {
                    TestContext.Out.WriteLine($"PvE deploying: {order}");
                    if (order is "blackout" or "lifeline")
                        await pair.WaitCommand($"pveorder open {order}");
                    EntityUid sector = default;
                    await server.WaitAssertion(() =>
                    {
                        BoardAtHub(user);
                        Assert.That(raids.SquadOrder(user, ["contract", order]), Is.True, order);
                        Assert.That(raids.SquadOrder(user, ["ready"]), Is.True);
                        Assert.That(raids.TryDeploy(user, out sector), Is.True, order);
                    });
                    await WaitForLanding((user, sector));
                    var mission = server.EntMan.GetComponent<PveRaidMapComponent>(sector);
                    if (order is "blackout" or "lifeline")
                        await pair.WaitCommand($"pveorder close {order}");
                    if (order == "tags")
                    {
                        await Reject("pvegm", "pve-order-denied", "add", sector.ToString(), "RunnerPatrol");
                        await CheckGm(pair, sector);
                        TestContext.Out.WriteLine("PvE GM: dispatch, revoke, patrol progress and replay protection passed");
                    }
                    var goals = mission.Objectives.Where(g => g.Bonus == 0).ToArray();
                    var issued = goals.First().Tool;
                    await server.WaitAssertion(() =>
                    {
                        if (issued is { } tool)
                        {
                            transform.SetCoordinates(user, At(tool));
                            Assert.That(hands.TryPickup(user, tool), Is.True, order);
                        }
                        foreach (var goal in goals)
                        {
                            var def = goal.Definition;
                            if (def.Kind == PveObjectiveKind.Extract)
                            {
                                Assert.That(goal.Items.Select(At).Distinct().Count(), Is.EqualTo(order == "tags" ? 3 : 1));
                                continue;
                            }
                            Assert.That(goal.Targets.Count, Is.GreaterThanOrEqualTo(def.Count), order);
                            foreach (var target in goal.Targets.Take(def.Count).ToArray())
                            {
                                if (def.Kind == PveObjectiveKind.Eliminate)
                                {
                                    deaths.ChangeMobState(target, MobState.Dead);
                                    continue;
                                }
                                var spot = At(target);
                                if (def.Kind == PveObjectiveKind.Sample)
                                {
                                    transform.SetCoordinates(target, new EntityCoordinates(sector, 7.5f, 6.5f));
                                    spot = At(target);
                                    interact.InteractUsing(user, issued!.Value, target, spot);
                                    Assert.That(goal.Items, Is.Empty, "Live animals are not specimens");
                                    deaths.ChangeMobState(target, MobState.Dead);
                                    Assert.That(goal.Items, Is.Empty, "A kill is not a collected sample");
                                }
                                else if (issued is { } remote)
                                {
                                    var beforeUse = (goal.Count, goal.Items.Count, goal.Started);
                                    interact.InteractUsing(user, remote, target, spot);
                                    Assert.That((goal.Count, goal.Items.Count, goal.Started), Is.EqualTo(beforeUse),
                                        $"A remote interaction changed {order}");
                                }
                                var hint = Loc.GetString(def.Task!.Value);
                                Assert.That(server.EntMan.GetComponent<MetaDataComponent>(target).EntityDescription,
                                    Is.EqualTo(hint), order);
                                Assert.That(Loc.GetString(mission.Quest.Briefing), Does.Contain(hint), order);
                                var side = def.Kind is PveObjectiveKind.Relay or PveObjectiveKind.Defend ? 1 : -1;
                                transform.SetCoordinates(user, spot.Offset(new System.Numerics.Vector2(0, side)));
                                if (order == "supply")
                                {
                                    Assert.That(hands.TryDrop(user, issued!.Value), Is.True);
                                    var copy = server.EntMan.SpawnEntity("PveFieldPack", At(user));
                                    Assert.That(hands.TryPickup(user, copy), Is.True);
                                    interact.InteractUsing(user, copy, target, spot);
                                    Assert.That(goal.Count, Is.Zero, "A lookalike is not the sealed shipment");
                                    server.EntMan.DeleteEntity(copy);
                                    Assert.That(hands.TryPickup(user, issued.Value), Is.True);
                                }
                                if (issued is { } used)
                                    interact.InteractUsing(user, used, target, spot);
                                else
                                    interact.InteractHand(user, target);
                                if (def.Kind == PveObjectiveKind.Recover)
                                {
                                    var collected = goal.Items.Count;
                                    interact.InteractUsing(user, issued!.Value, target, spot);
                                    Assert.That(goal.Items.Count, Is.EqualTo(collected), "A site may only yield one sample");
                                }
                                if (order == "relay")
                                {
                                    Assert.That(goal.Started, Is.Not.Null);
                                    Assert.That(goal.Count, Is.Zero);
                                    Assert.That(hands.TryDrop(user, issued!.Value), Is.True);
                                    interact.InteractHand(user, target);
                                    foreach (var drone in FindItems("RMCPvEDrone", sector).Take(2))
                                        deaths.ChangeMobState(drone, MobState.Dead);
                                }
                                if (order == "power")
                                {
                                    var light = server.EntMan.GetComponent<Robust.Server.GameObjects.PointLightComponent>(target);
                                    Assert.That(light.Enabled, Is.True);
                                    Assert.That(light.Radius, Is.EqualTo(10f));
                                }
                                if (def.Kind == PveObjectiveKind.Defend)
                                {
                                    Assert.That(goal.Started, Is.Not.Null);
                                    transform.SetCoordinates(user, new EntityCoordinates(sector, 7.5f, 7.5f));
                                }
                            }
                            if (def.Product != null)
                                Assert.That(goal.Items.Count, Is.EqualTo(def.Count), order);
                            else if (def.Kind != PveObjectiveKind.Defend)
                                Assert.That(goal.Count, Is.EqualTo(def.Count), order);
                        }
                        foreach (var held in hands.EnumerateHeld(user).ToArray())
                        {
                            if (order != "supply")
                                Assert.That(hands.TryDrop(user, held), Is.True);
                        }
                    });
                    if (order is "broadcast" or "lifeline")
                    {
                        await pair.RunSeconds(2);
                        var air = goals.Single(g => g.Definition.Kind == PveObjectiveKind.Defend);
                        await server.WaitAssertion(() =>
                        {
                            Assert.That(air.Started, Is.Null, "Walking away must break transmission");
                            var radio = air.Targets.Single();
                            transform.SetCoordinates(user, At(radio).Offset(System.Numerics.Vector2.UnitY));
                            interact.InteractHand(user, radio);
                            Assert.That(air.Started, Is.Not.Null);
                            Assert.That(air.Definition.Seconds, Is.EqualTo(120));
                        });
                        // Clearing the initial patrol also earns the published combat bonuses.
                        await server.WaitPost(() =>
                        {
                            foreach (var patrol in mission.Patrols)
                                deaths.ChangeMobState(patrol.Mob, MobState.Dead);
                        });
                        var clock = server.ResolveDependency<Robust.Shared.Timing.IGameTiming>();
                        foreach (var elapsed in new[] { 10, 50, 90, 117, 120 })
                        {
                            await server.WaitAssertion(() =>
                            {
                                Assert.That(air.Started, Is.Not.Null, $"Lost radio before {elapsed}s at {At(user)}");
                                air.Started = clock.CurTime - TimeSpan.FromSeconds(elapsed);
                            });
                            await pair.RunSeconds(1);
                            await pair.RunTicksSync(3);
                            await server.WaitAssertion(() =>
                            {
                                var attackers = mission.Patrols.Where(p => deaths.IsAlive(p.Mob)).ToArray();
                                Assert.That(attackers, Has.Length.EqualTo(elapsed < 100 ? 2 : 0), $"Wave at {elapsed}s");
                                foreach (var attacker in attackers)
                                    deaths.ChangeMobState(attacker.Mob, MobState.Dead);
                            });
                            await pair.RunTicksSync(6);
                            Assert.That(air.Count, Is.EqualTo(elapsed == 120 ? 1 : 0));
                        }
                        Assert.That(mission.Objectives.Single(g => g.Definition.ID == "Acid").Count, Is.EqualTo(1));
                        Assert.That(air.Waves, Is.EqualTo(3));
                        Assert.That(air.Count, Is.EqualTo(1));
                    }
                    await pair.RunTicksSync(2);
                    await server.WaitAssertion(() =>
                    {
                        if (order == "supply")
                            Assert.That(!server.EntMan.EntityExists(issued!.Value), Is.True);
                        transform.SetCoordinates(user, new EntityCoordinates(sector, 8.5f, 14.5f));
                        Assert.That(raids.TryCall(user), Is.True);
                        var cabin = new EntityCoordinates(mission.Alamo!.Value, 0.5f, -2.5f);
                        transform.SetCoordinates(user, cabin);
                        foreach (var item in goals.SelectMany(g => g.Items))
                            transform.SetCoordinates(item, cabin);
                        if (order == "relay")
                            transform.SetCoordinates(FindItems("PveFieldJournal", sector).Single(), cabin);
                        Assert.That(raids.TryReturn(user), Is.True, order);
                    });
                    await pair.RunSeconds(7);
                    await server.WaitAssertion(() =>
                    {
                        Assert.That(mission.Payout, Is.EqualTo(amount), order);
                        Assert.That(server.EntMan.EntityExists(sector), Is.False, order);
                        Assert.That(files.Exists(new ResPath($"/pve-quests/{pair.Player!.UserId.UserId:N}/{order}.dat")), Is.True, order);
                        TestContext.Out.WriteLine($"PvE contract: {order} paid {mission.Payout}");
                    });
                }
            }
            if (late)
            {
                await server.WaitPost(() =>
                {
                    var wearer = pair.Player!.AttachedEntity!.Value;
                    Assert.That(server.System<InventorySystem>().TryUnequip(wearer, "back"), Is.True);
                    Assert.That(hands.TryPickup(wearer, backpack!.Value), Is.True);
                    Assert.That(hands.CanDrop(wearer, backpack.Value), Is.True);
                    Assert.That(server.EntMan.GetComponent<StackComponent>(loot).Count, Is.EqualTo(3));
                });
                await pair.WaitClientCommand("pvestash put");
                await server.WaitAssertion(() =>
                {
                    Assert.That(server.EntMan.EntityExists(backpack!.Value), Is.False);
                    Assert.That(server.EntMan.EntityExists(loot), Is.False);
                });
                var packFile = files.DirectoryEntries(directory).Single();
                EntityUid medkit = default;
                await server.WaitPost(() =>
                {
                    var owner = pair.Player!.AttachedEntity!.Value;
                    medkit = server.EntMan.SpawnEntity("CMFirstAidKitFilled", server.EntMan.GetComponent<TransformComponent>(owner).Coordinates);
                    Assert.That(hands.TryPickup(owner, medkit), Is.True);
                });
                var locker = FindItems("PveLocker", hubMap).First();
                await server.WaitPost(() =>
                {
                    var position = server.EntMan.GetComponent<TransformComponent>(locker);
                    server.System<SharedTransformSystem>().SetCoordinates(pair.Player!.AttachedEntity!.Value,
                        new EntityCoordinates(position.ParentUid, position.LocalPosition.X, position.LocalPosition.Y - 1));
                });
                var personal = await OpenPanel(locker);
                await Select(personal, "put");
                Assert.That(server.EntMan.EntityExists(medkit), Is.False);
                var fullId = Path.GetFileNameWithoutExtension(files.DirectoryEntries(directory).Single(file => file != packFile));
                await pair.Client.WaitAssertion(() =>
                {
                    var controls = Controls(PanelWindow().Contents).ToArray();
                    Assert.That(controls.OfType<EntityPrototypeView>().Count(), Is.EqualTo(2));
                    Assert.That(controls.OfType<Button>().Count(button => button.Text == "Забрать"), Is.EqualTo(2));
                    Assert.That(controls.OfType<Button>().Any(button => button.Text?.Contains(fullId[..6]) == true), Is.False);
                });
                await Select(personal, "take", fullId);
                await server.WaitPost(() =>
                {
                    Assert.That(hands.TryGetActiveItem(pair.Player!.AttachedEntity!.Value, out var full), Is.True);
                    medkit = full!.Value;
                    Assert.That(server.EntMan.GetComponent<StorageComponent>(medkit).StoredItems.Count, Is.EqualTo(5));
                    var pen = KitItem(medkit, "CMInaprovalineAutoInjector");
                    Assert.That(solutions.TryGetSolution(pen, "pen", out var dose, out _), Is.True);
                    solutions.SplitSolution(dose!.Value, FixedPoint2.New(30));
                    server.System<SharedStackSystem>().SetCount(KitItem(medkit, "CMOintment10"), 4);
                    server.EntMan.DeleteEntity(KitItem(medkit, "CMHealthAnalyzer"));
                });
                await pair.WaitClientCommand("pvestash put");
                Assert.That(server.EntMan.EntityExists(medkit), Is.False, "Store the partially used kit");
                kitId = Path.GetFileNameWithoutExtension(files.DirectoryEntries(directory).Single(file => file != packFile));
            }
            await server.WaitPost(() => ticker.RestartRound());
            await pair.RunTicksSync(5);
            await server.WaitAssertion(() =>
            {
                Assert.That(ticker.RunLevel, Is.EqualTo(GameRunLevel.PreRoundLobby));
                Assert.That(ticker.CurrentPreset, Is.Null);
                Assert.That(ticker.Preset?.ID, Is.EqualTo("RMCPvE"));
                Assert.That(server.System<CMDistressSignalRuleSystem>().SelectedPlanetMapName, Is.Null);
            });
            if (contract == "lv624")
            {
                var owner = pair.Player!.UserId.UserId;
                var saved = server.System<PveStashSystem>();
                Assert.That(saved.Completed(owner, "personal-tape"), Is.True);
                Assert.That(saved.Accepted(owner, "personal-tape"), Is.False);
                Assert.That(saved.Accepted(owner, "personal-relay"), Is.True);
                var jobHistory = new ResPath($"/pve-quests/{owner:N}");
                Assert.That(saved.Completed(owner, "personal-copy"), Is.True);
                Assert.That(saved.Accepted(owner, "personal-witness"), Is.True);
                files.Delete(jobHistory / "personal-copy.dat");
                files.Delete(jobHistory / "personal-witness.txt");
                files.Delete(jobHistory / "personal-tape.dat");
                files.Delete(jobHistory / "personal-relay.txt");
            }
            if (late)
            {
                var entry = files.DirectoryEntries(directory).Single(file => Path.GetFileNameWithoutExtension(file) != kitId);
                var id = Path.GetFileNameWithoutExtension(entry);
                await pair.WaitClientCommand("toggleready True");
                await pair.WaitCommand("startround");
                await pair.WaitClientCommand("pvestash list");
                await pair.WaitClientCommand($"pvestash take {kitId}");
                await server.WaitAssertion(() =>
                {
                    Assert.That(hands.TryGetActiveItem(pair.Player!.AttachedEntity!.Value, out var held), Is.True);
                    var kit = held!.Value;
                    Assert.That(server.EntMan.GetComponent<StorageComponent>(kit).StoredItems.Count, Is.EqualTo(4));
                    Assert.That(server.System<SharedStackSystem>().GetCount(KitItem(kit, "CMOintment10")), Is.EqualTo(4));
                    var pen = KitItem(kit, "CMInaprovalineAutoInjector");
                    Assert.That(solutions.TryGetSolution(pen, "pen", out _, out var solution), Is.True);
                    Assert.That(solution!.GetTotalPrototypeQuantity("CMInaprovaline"), Is.EqualTo(FixedPoint2.New(60)));
                    Assert.That(files.DirectoryEntries(directory).Single(), Is.EqualTo(entry));
                });
                await server.WaitPost(() => Assert.That(hands.TryDrop(pair.Player!.AttachedEntity!.Value), Is.True));
                await Reject("pvestash", "cmd-pvestash-failed", "take", kitId);
                await pair.WaitClientCommand($"pvestash take {id}");
                await server.WaitAssertion(() =>
                {
                    Assert.That(hands.TryGetActiveItem(pair.Player!.AttachedEntity!.Value, out var held), Is.True);
                    var pack = held!.Value;
                    var bag = server.EntMan.GetComponent<StorageComponent>(pack);
                    var item = bag.Container.ContainedEntities.Single();
                    Assert.That(server.EntMan.GetComponent<MetaDataComponent>(pack).EntityPrototype?.ID, Is.EqualTo("CMBackpackMarine"));
                    Assert.That(server.EntMan.GetComponent<MetaDataComponent>(item).EntityPrototype?.ID, Is.EqualTo("CMGauze10"));
                    Assert.That(server.System<SharedStackSystem>().GetCount(item), Is.EqualTo(3));
                    Assert.That(bag.StoredItems.Keys, Is.EqualTo(new[] { item }));
                    Assert.That(bag.StoredItems[item], Is.EqualTo(slot));
                    Assert.That(files.DirectoryEntries(directory), Is.Empty);
                });
                // Interrupt an active deployment after consuming supplies, before settlement.
                await server.WaitPost(() => BoardAtHub(pair.Player!.AttachedEntity!.Value));
                await pair.WaitClientCommand("pveraid drop");
                await pair.RunSeconds(6);
                await server.WaitPost(() =>
                {
                    var user = pair.Player!.AttachedEntity!.Value;
                    Assert.That(server.EntMan.HasComponent<PveRaidMapComponent>(server.EntMan.GetComponent<TransformComponent>(user).MapUid!.Value), Is.True);
                    Assert.That(hands.TryGetActiveItem(user, out var held), Is.True);
                    server.System<SharedStackSystem>().SetCount(KitItem(held!.Value, "CMGauze10"), 1);
                    ticker.RestartRound();
                });
                await pair.RunTicksSync(5);
                await pair.WaitClientCommand("toggleready True");
                await pair.WaitCommand("startround");
                await pair.WaitClientCommand("pvestash list");
                await pair.WaitClientCommand("pvestash list");
                Assert.That(files.DirectoryEntries(directory).ToArray(), Is.EqualTo(new[] { entry }),
                    "An interrupted raid must restore the original stash ID once");
                await pair.WaitClientCommand($"pvestash take {id}");
                await server.WaitAssertion(() =>
                {
                    Assert.That(hands.TryGetActiveItem(pair.Player!.AttachedEntity!.Value, out var held), Is.True);
                    Assert.That(server.System<SharedStackSystem>().GetCount(KitItem(held!.Value, "CMGauze10")), Is.EqualTo(3));
                });

                // A solo death has no surviving caller to close the raid.
                await server.WaitPost(() => BoardAtHub(pair.Player!.AttachedEntity!.Value));
                await pair.WaitClientCommand("pveraid drop");
                await pair.RunSeconds(6);
                var last = pair.Player!.AttachedEntity!.Value;
                var abandoned = server.EntMan.GetComponent<TransformComponent>(last).MapUid!.Value;
                Assert.That(server.EntMan.HasComponent<PveRaidMapComponent>(abandoned), Is.True);
                await server.WaitPost(() => server.System<MobStateSystem>().ChangeMobState(last, MobState.Dead));
                await pair.RunTicksSync(5);
                await server.WaitAssertion(() =>
                {
                    Assert.That(pair.Player!.AttachedEntity, Is.Null);
                    Assert.That(server.EntMan.EntityExists(abandoned), Is.False);
                    Assert.That(ticker.RunLevel, Is.EqualTo(GameRunLevel.InRound));
                });
                await pair.WaitClientCommand($"joingame {Rifleman.Id} {lobby.StationNames.Keys.Single()}");
                await server.WaitAssertion(() =>
                {
                    var replacement = pair.Player!.AttachedEntity!.Value;
                    Assert.That(replacement, Is.Not.EqualTo(last));
                    Assert.That(server.EntMan.GetComponent<TransformComponent>(replacement).MapID, Is.EqualTo(ticker.DefaultMap));
                });
                await pair.WaitClientCommand("pvestash list");
                await Reject("pvestash", "cmd-pvestash-failed", "take", id);

                // Neither ghosting out of a living body nor observing may lock a player out of the hub.
                await Reject("pveraid", "cmd-pveraid-failed", "lobby");
                await server.WaitPost(() => BoardAtHub(pair.Player!.AttachedEntity!.Value));
                await pair.WaitClientCommand("pveraid drop");
                await pair.RunSeconds(6);
                await pair.WaitClientCommand("ghost");
                await pair.RunTicksSync(5);
                await server.WaitAssertion(() =>
                {
                    Assert.That(pair.Player!.AttachedEntity, Is.Null);
                    Assert.That(server.EntMan.Count<PveRaidMapComponent>(), Is.Zero, "An abandoned body must not hold the raid open");
                });
                await pair.WaitClientCommand("observe");
                await server.WaitAssertion(() => Assert.That(
                    server.EntMan.HasComponent<Content.Shared.Ghost.GhostComponent>(pair.Player!.AttachedEntity!.Value), Is.True));
                await pair.WaitClientCommand("pveraid lobby");
                await server.WaitAssertion(() => Assert.That(pair.Player!.AttachedEntity, Is.Null));
                await pair.WaitClientCommand($"joingame {Rifleman.Id} {lobby.StationNames.Keys.Single()}");
                await server.WaitAssertion(() => Assert.That(server.EntMan.GetComponent<TransformComponent>(
                    pair.Player!.AttachedEntity!.Value).MapID, Is.EqualTo(ticker.DefaultMap)));

                // Leaving without the Alamo, even under a parachute, unloads the sector but keeps the marine deployable.
                var leaver = pair.Player!.AttachedEntity!.Value;
                var berth = server.EntMan.GetComponent<TransformComponent>(leaver).Coordinates;
                foreach (var seconds in new[] { 2, 6 })
                {
                    await server.WaitPost(() => BoardAtHub(pair.Player!.AttachedEntity!.Value));
                    await pair.WaitClientCommand("pveraid drop");
                    await pair.RunSeconds(seconds);
                    EntityUid left = default;
                    await server.WaitPost(() =>
                    {
                        left = server.EntMan.GetComponent<TransformComponent>(leaver).MapUid!.Value;
                        Assert.That(server.EntMan.HasComponent<PveRaidMapComponent>(left), Is.True);
                        Assert.That(server.EntMan.HasComponent<ParaDroppingComponent>(leaver), Is.EqualTo(seconds == 2));
                        server.System<SharedTransformSystem>().SetCoordinates(leaver, berth);
                    });
                    await pair.RunSeconds(5);
                    await server.WaitAssertion(() =>
                    {
                        Assert.That(server.EntMan.EntityExists(left), Is.False);
                        Assert.That(server.EntMan.Count<PveRaidMapComponent>(), Is.Zero);
                        Assert.That(pair.Player!.AttachedEntity, Is.EqualTo(leaver));
                        Assert.That(server.EntMan.HasComponent<ParaDroppableComponent>(leaver), Is.False);
                        Assert.That(ticker.RunLevel, Is.EqualTo(GameRunLevel.InRound));
                    });
                }
            }
        }
        finally
        {
            if (files.IsDir(directory))
                files.Delete(directory);
        }
        await pair.CleanReturnAsync();
    }
}
