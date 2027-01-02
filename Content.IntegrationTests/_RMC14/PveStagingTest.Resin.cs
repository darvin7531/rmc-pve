#nullable enable
using System.Linq;
using Content.Server._RMCPvE;
using Content.Server.Interaction;
using Content.Server.NPC.Components;
using Content.Shared.Damage;
using Content.Shared.FixedPoint;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.UnitTesting;

namespace Content.IntegrationTests._RMC14;

public sealed partial class PveStagingTest
{
    private static async Task CheckResin(Pair.TestPair pair, EntityUid root)
    {
        var server = pair.Server;
        var em = server.EntMan;
        var raid = em.GetComponent<PveRaidMapComponent>(root);
        var xf = server.System<SharedTransformSystem>();
        var damage = server.System<DamageableSystem>();
        EntityCoordinates At(EntityUid id) => em.GetComponent<TransformComponent>(id).Coordinates;
        string? Prototype(EntityUid id) => em.GetComponent<MetaDataComponent>(id).EntityPrototype?.ID;
        var drone = raid.Patrols.First(p => Prototype(p.Mob) == "RMCPvEDrone").Mob;
        var home = At(drone);
        var wall = raid.Resin.Single(id => At(id).Equals(new EntityCoordinates(root, 63.5f, -3.5f)));
        var nest = raid.Resin.Single(id => At(id).Equals(new EntityCoordinates(root, 63.5f, -6.5f)));
        var wallDamage = em.GetComponent<DamageableComponent>(wall);
        var nestDamage = em.GetComponent<DamageableComponent>(nest);
        var hit = new DamageSpecifier { DamageDict = { ["Structural"] = 15, ["Heat"] = 15 } };
        await server.WaitPost(() =>
        {
            raid.Contact = null;
            xf.SetCoordinates(drone, new EntityCoordinates(root, 64.4f, -2.35f));
            damage.TryChangeDamage(wall, hit, ignoreResistances: true);
            raid.NextScan = default;
        });
        await server.WaitAssertion(() =>
        {
            Assert.That(Prototype(wall), Is.EqualTo("WallXenoResin"));
            Assert.That(Prototype(nest), Is.EqualTo("XenoNest"));
            Assert.That(server.System<InteractionSystem>().InRangeUnobstructed(drone, wall, 1.5f), Is.False,
                "The adjacent resin wall must block the short diagonal");
        });
        await pair.RunTicksSync(3);
        await server.WaitAssertion(() => Assert.That(wallDamage.TotalDamage, Is.EqualTo(hit.GetTotal())));
        await server.WaitPost(() =>
        {
            xf.SetCoordinates(drone, new EntityCoordinates(root, 65.5f, -3.5f));
            raid.NextScan = default;
        });
        await pair.RunTicksSync(3);
        await server.WaitAssertion(() =>
        {
            Assert.That(em.GetComponent<NPCSteeringComponent>(drone).Coordinates,
                Is.EqualTo(new EntityCoordinates(root, 64.5f, -3.5f)));
            Assert.That(wallDamage.TotalDamage, Is.EqualTo(hit.GetTotal()), "No remote repair");
        });
        await pair.RunSeconds(1);
        await server.WaitAssertion(() =>
        {
            Assert.That(At(drone).Position.X, Is.LessThanOrEqualTo(65f));
            Assert.That(hit.GetTotal() - wallDamage.TotalDamage, Is.EqualTo(FixedPoint2.New(20)), "One dose across both damage types");
        });
        await server.WaitPost(() =>
        {
            damage.SetAllDamage(wall, wallDamage, 0);
            damage.TryChangeDamage(nest, new DamageSpecifier { DamageDict = { ["Heat"] = 5 } }, ignoreResistances: true);
            xf.SetCoordinates(drone, new EntityCoordinates(root, 62.5f, -6.5f));
            raid.NextScan = default;
        });
        await pair.RunTicksSync(3);
        await server.WaitAssertion(() => Assert.That(nestDamage.TotalDamage, Is.EqualTo(FixedPoint2.New(5)),
            "Switching targets cannot bypass cooldown"));
        await pair.RunSeconds(2);
        await server.WaitPost(() => raid.NextScan = default);
        await pair.RunTicksSync(3);
        await server.WaitAssertion(() => Assert.That(nestDamage.TotalDamage, Is.EqualTo(FixedPoint2.Zero)));
        await server.WaitPost(() =>
        {
            xf.SetCoordinates(drone, home);
            raid.NextScan = default;
        });
    }
}
