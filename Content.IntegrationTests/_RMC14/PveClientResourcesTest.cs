using System;
using System.Collections.Generic;
using System.Linq;
using Content.Client._RMC14.Medical.HUD;
using Content.Client._RMC14.TacticalMap.Controls;
using Content.Client.StatusIcon;
using Content.IntegrationTests.Tests.Interaction;
using Content.Shared._RMC14.Marines.Skills;
using Content.Shared._RMC14.Medical.HUD;
using Content.Shared._RMC14.Medical.HUD.Components;
using Content.Shared._RMC14.TacticalMap;
using Content.Shared._RMCPvE;
using Content.Shared.Inventory;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.StatusIcon;
using Robust.Shared.GameObjects;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;
using Robust.UnitTesting;

namespace Content.IntegrationTests._RMC14;

public sealed class PveClientResourcesTest : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    [Test]
    public async Task ClosedChartReleased()
    {
        var deck = MapData.Grid.Owner;
        await Server.WaitAssertion(() => Server.System<Content.Server._RMC14.TacticalMap.TacticalMapSystem>()
            .ChartSector(deck, "LV-624", new() { [Vector2i.Zero] = "Высадка" }));
        await RunTicks(6);
        var grid = Pair.ToClientUid(deck);
        var cache = (System.Collections.IDictionary) typeof(TacticalMapControl).GetField("BaseCache",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        await Client.WaitAssertion(() =>
        {
            var view = new TacticalMapControl();
            UiMan.WindowRoot.AddChild(view);
            view.SetBaseMap(grid);
            Assert.That(view.GetAreaInfo(Vector2i.Zero).AreaLabel, Is.EqualTo("Высадка"));
            var original = cache[grid];
            Assert.That(original, Is.Not.Null);
            view.Orphan();
            UiMan.WindowRoot.AddChild(view);
            Assert.That(cache[grid], Is.SameAs(original));
            Assert.That(view.GetAreaInfo(Vector2i.Zero).AreaLabel, Is.EqualTo("Высадка"));
            view.Orphan();
        });
        await Server.WaitAssertion(() => SEntMan.RemoveComponent<TacticalMapComponent>(deck));
        await RunTicks(6);
        await Client.WaitAssertion(() =>
        {
            Assert.That(CEntMan.HasComponent<TacticalMapComponent>(grid), Is.False);
            Assert.That(cache.Contains(grid), Is.False, "Cache retained after closing window and deleting map");
        });
    }

    [Test]
    public async Task CorpsmanIcons()
    {
        var inventory = Server.System<InventorySystem>();
        await Server.WaitAssertion(() =>
        {
            SEntMan.EnsureComponent<PveClassComponent>(SPlayer).Training = new(PveClass.Corpsman);
            EntProtoId<SkillDefinitionComponent> skill = "RMCSkillMedical";
            Server.System<SkillsSystem>().SetSkill(SPlayer, skill, 2);
            var glasses = SEntMan.SpawnEntity("RMCGlassesMedicalHUDGlasses", SEntMan.GetCoordinates(PlayerCoords));
            Assert.That(inventory.TryEquip(SPlayer, glasses, "eyes"), Is.True);
        });
        var patient = await SpawnTarget("MobHuman");
        await Server.WaitAssertion(() =>
        {
            SEntMan.EnsureComponent<RMCHealthIconsComponent>(SEntMan.GetEntity(patient));
            SEntMan.EnsureComponent<HolocardStateComponent>(SEntMan.GetEntity(patient));
        });
        await RunTicks(6);
        var uid = CEntMan.GetEntity(patient);
        var list = new List<StatusIconData>();
        void Collect() => CEntMan.System<StatusIconSystem>().GetStatusIcons(uid, buffer: list);

        await Client.WaitAssertion(() =>
        {
            var card = CEntMan.GetComponent<HolocardStateComponent>(uid);
            var scanner = CEntMan.System<ShowHolocardIconsSystem>();
            foreach (var status in Enum.GetValues<HolocardStatus>())
            {
                card.HolocardStatus = status;
                Collect();
                var expected = status switch
                {
                    HolocardStatus.Urgent => "UrgentHolocardIcon",
                    HolocardStatus.Emergency => "EmergencyHolocardIcon",
                    HolocardStatus.Xeno => "XenoHolocardIcon",
                    HolocardStatus.Permadead => "PermaHolocardIcon",
                    _ => null,
                };
                var icons = list.OfType<HealthIconPrototype>().Select(i => i.ID);
                Assert.That(icons, Is.EquivalentTo(expected == null ? new[] { "CMHealthIconHealthy" } : new[] { "CMHealthIconHealthy", expected }));
                Assert.That(scanner.TryGetDescription((uid, card), out var text), Is.True);
                Assert.That(text, Is.Not.Null.And.Not.Empty);
            }
        });
        await Server.WaitPost(() => Server.System<MobStateSystem>().ChangeMobState(SEntMan.GetEntity(patient), MobState.Dead));
        await RunTicks(6);
        await Client.WaitAssertion(() =>
        {
            Collect();
            Assert.That(list.OfType<HealthIconPrototype>().Any(i => i.ID.StartsWith("CMHealthIconDead")), Is.True);
        });
        await Server.WaitAssertion(() => Assert.That(inventory.TryUnequip(SPlayer, "eyes"), Is.True));
        await RunTicks(6);
        await Client.WaitAssertion(() =>
        {
            Collect();
            Assert.That(list.OfType<HealthIconPrototype>(), Is.Empty);
        });
    }
}
