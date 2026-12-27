using System;
using System.Collections.Generic;
using System.Linq;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server._RMCPvE;
using Content.Shared._RMC14.Explosion;
using Content.Shared._RMC14.Sentry;
using Content.Shared._RMC14.Weapons.Ranged.IFF;
using Content.Shared._RMCPvE;
using Content.Shared.ActionBlocker;
using Content.Shared.Explosion.Components;
using Content.Shared.Stacks;
using Content.Shared.Tag;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.Containers;
using Robust.Shared.ContentPack;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;
using Robust.UnitTesting;

namespace Content.IntegrationTests._RMC14;

public sealed class PveClassEngineerTest : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";
    private static readonly ProtoId<TagPrototype> Instant = "InstantDoAfters";
    private static readonly EntProtoId<IFFFactionComponent> Marines = "FactionMarine";

    private EntityUid SpawnItem(string id) => SEntMan.SpawnEntity(id, SEntMan.GetCoordinates(PlayerCoords));

    [Test]
    public async Task EngineerStockIsDeliveredToHandAndSoldByRemainingQuantity()
    {
        var shop = Server.System<PveRaidSystem>();
        var stash = Server.System<PveStashSystem>();
        var guns = Server.System<SharedGunSystem>();
        var containers = Server.System<SharedContainerSystem>();
        var files = Server.ResolveDependency<IResourceManager>().UserData;
        var directory = new ResPath($"/pve-stash/{ServerSession.UserId.UserId:N}");
        Assert.That(files.IsDir(directory), Is.False);
        try
        {
            await Server.WaitAssertion(() =>
            {
                SEntMan.EnsureComponent<PveHubMapComponent>(MapData.MapUid);
                var role = SEntMan.EnsureComponent<PveClassComponent>(SPlayer);
                var cash = SpawnItem("RMCSpaceCash1000");
                Assert.That(HandSys.TryPickup(SPlayer, cash), Is.True);
                role.Training = new(PveClass.Rifleman);
                Assert.That(shop.Buy(SPlayer, PveService.Arms, "RMCSentry"), Is.False);
                Assert.That(shop.Buy(SPlayer, PveService.Ammo, "RMCExplosivePlastic"), Is.False);
                Assert.That(Stack.GetCount(cash), Is.EqualTo(1000));
                foreach (var specialty in new[] { PveSpecialization.Scout, PveSpecialization.Demolitionist })
                {
                    role.Training = new(PveClass.Specialist, specialty);
                    Assert.That(shop.Buy(SPlayer, PveService.Ammo, "RMCExplosivePlastic"), Is.True);
                    SEntMan.DeleteEntity(HandSys.EnumerateHeld(SPlayer).Single(held => held != cash));
                }

                foreach (var (service, _, id, price, required) in PveClassEquipment.EngineerStock)
                {
                    role.Training = required ?? default;
                    SEntMan.Dirty(SPlayer, role);
                    Stack.SetCount(cash, price + 1);
                    Assert.That(shop.Buy(SPlayer, service, id), Is.True, id);
                    Assert.That(Stack.GetCount(cash), Is.EqualTo(1), id);
                    var item = HandSys.EnumerateHeld(SPlayer).Single(held => held != cash);
                    Assert.That(SEntMan.GetComponent<MetaDataComponent>(item).EntityPrototype?.ID, Is.EqualTo(id));
                    Assert.That(stash.Supported(item), Is.True, id);
                    Assert.That(shop.ResaleValue(item), Is.EqualTo(price / 2), id);
                    if (SEntMan.HasComponent<StackComponent>(item) && Stack.GetCount(item) > 1)
                    {
                        var part = Stack.Split(item, 1, SEntMan.GetCoordinates(PlayerCoords))!.Value;
                        Assert.That(stash.Supported(part), Is.True, id);
                        Assert.That(shop.ResaleValue(part), Is.Positive, id);
                        Assert.That(shop.ResaleValue(item) + shop.ResaleValue(part), Is.EqualTo(price / 2), id);
                        SEntMan.DeleteEntity(part);
                    }
                    SEntMan.DeleteEntity(item);
                }
                SEntMan.DeleteEntity(cash);

                EntityUid Magazine(EntityUid gun) => containers.GetContainer(gun, "gun_magazine").ContainedEntities.Single();
                var turret = SpawnItem("RMCSentryFire");
                var tank = Magazine(turret);
                var full = shop.ResaleValue(turret);
                guns.SetBallisticUnspawned((tank, SEntMan.GetComponent<BallisticAmmoProviderComponent>(tank)), 25);
                var reduced = shop.ResaleValue(turret);
                Assert.That(reduced, Is.LessThan(full));
                Assert.That(HandSys.TryPickup(SPlayer, turret), Is.True);
                Assert.That(stash.Execute(SPlayer, ["put"], ServerSession, _ => { }), Is.True);
                var entries = new List<Guid>();
                Assert.That(stash.Execute(SPlayer, ["list"], ServerSession, _ => { }, (key, _, _) => entries.Add(key)), Is.True);
                Assert.That(stash.Execute(SPlayer, ["take", entries.Single().ToString("N")], ServerSession, _ => { }), Is.True);
                var restored = HandSys.GetActiveItem(SPlayer)!.Value;
                Assert.That(SEntMan.GetComponent<BallisticAmmoProviderComponent>(Magazine(restored)).Count, Is.EqualTo(25));
                Assert.That(shop.ResaleValue(restored), Is.EqualTo(reduced));
                SEntMan.EnsureComponent<ActiveTimerTriggerComponent>(Magazine(restored));
                Assert.That(stash.Supported(restored), Is.False);
                SEntMan.DeleteEntity(restored);
            });
        }
        finally
        {
            if (files.IsDir(directory))
                files.Delete(directory);
        }
    }

    [Test]
    public async Task NativeDefensesDeployOnlyInFieldAndRecognizeTheSquad()
    {
        var blocker = Server.System<ActionBlockerSystem>();
        var targeting = Server.System<SharedSentryTargetingSystem>();
        var stash = Server.System<PveStashSystem>();
        var tags = Server.System<TagSystem>();
        await Server.WaitAssertion(() =>
        {
            SEntMan.EnsureComponent<PveHubMapComponent>(MapData.MapUid);
            var role = SEntMan.EnsureComponent<PveClassComponent>(SPlayer);
            role.Training = new(PveClass.Engineer);
            SEntMan.Dirty(SPlayer, role);
            tags.AddTag(SPlayer, Instant);
            var mine = SpawnItem("RMCExplosiveClaymoreMine");
            var turret = SpawnItem("RMCSentryFire");
            var bags = SpawnItem("CMSandbagFull5");
            var plastic = SpawnItem("RMCExplosivePlastic");
            foreach (var item in new[] { turret, mine, bags, plastic, SpawnItem("RMCExplosiveBreachingCharge"), SpawnItem("CMSheetMetal") })
                Assert.That(blocker.CanUseHeldEntity(SPlayer, item), Is.False);
            InteractSys.InteractionActivate(SPlayer, bags);
            Assert.That(Stack.GetCount(bags), Is.EqualTo(5));
            Assert.That(HandSys.TryPickup(SPlayer, turret), Is.True);
            InteractSys.UseInHandInteraction(SPlayer, turret);
            Assert.That(SEntMan.GetComponent<SentryComponent>(turret).Mode, Is.EqualTo(SentryMode.Item));
            SEntMan.RemoveComponent<PveHubMapComponent>(MapData.MapUid);
            Transform.SetWorldRotation(SPlayer, Direction.East.ToAngle());
            InteractSys.UseInHandInteraction(SPlayer, turret);
            Assert.That(SEntMan.GetComponent<SentryComponent>(turret).Mode, Is.EqualTo(SentryMode.Off));
            Assert.That(stash.Supported(turret), Is.False);
            var ally = SpawnItem("MobHuman");
            SEntMan.EnsureComponent<PveClassComponent>(ally);
            var aim = SEntMan.GetComponent<SentryTargetingComponent>(turret);
            Assert.That(aim.DeployedFriendlyFactions, Does.Contain("UNMC"));
            Assert.That(targeting.IsValidTarget((turret, aim), ally), Is.False);
            Assert.That(targeting.IsValidTarget((turret, aim), SpawnItem("RMCPvERunner")), Is.True);
            Assert.That(HandSys.TryPickup(SPlayer, mine), Is.True);
            InteractSys.UseInHandInteraction(SPlayer, mine);
            var placed = SEntMan.GetComponent<RMCLandmineComponent>(mine);
            Assert.That(placed.Armed, Is.True);
            Assert.That(placed.Faction, Is.EqualTo(Marines));
            Assert.That(stash.Supported(mine), Is.False);
            SEntMan.EnsureComponent<ActiveTimerTriggerComponent>(plastic);
            Assert.That(stash.Supported(plastic), Is.False);
        });
    }
}
