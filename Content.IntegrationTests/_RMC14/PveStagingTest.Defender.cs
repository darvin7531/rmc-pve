#nullable enable
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Server._RMCPvE;
using Content.Server.NPC.Components;
using Content.Server.NPC.Systems;
using Content.Shared.Actions;
using Content.Shared.Damage;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.UnitTesting;

namespace Content.IntegrationTests._RMC14;

public sealed partial class PveStagingTest
{
    private static async Task CheckDefender(Pair.TestPair pair, EntityUid root, EntityUid marine)
    {
        var server = pair.Server;
        var em = server.EntMan;
        var raid = em.GetComponent<PveRaidMapComponent>(root);
        var xf = server.System<SharedTransformSystem>();
        var steering = server.System<NPCSteeringSystem>();
        var damage = server.System<DamageableSystem>();
        var actions = server.System<SharedActionsSystem>();
        var patrols = raid.Patrols.ToArray();
        PveHunterComponent Brain(EntityUid id) => em.GetComponent<PveHunterComponent>(id);
        EntityCoordinates At(EntityUid id) => em.GetComponent<TransformComponent>(id).Coordinates;
        var defender = patrols.First(p => Brain(p.Mob).Caste == "RMCPvEDefender");
        var spitter = patrols.First(p => Brain(p.Mob).Caste == "RMCPvESpitter");
        var guard = defender.Mob;
        var shooter = spitter.Mob;
        var home = new[] { guard, shooter, marine }.ToDictionary(id => id, At);
        var spit = actions.GetAction(Brain(shooter).Ability)!.Value;
        var armor = em.GetComponent<DamageableComponent>(guard);
        var initial = new DamageSpecifier(armor.Damage);
        var health = em.GetComponent<DamageableComponent>(marine);
        var before = new DamageSpecifier(health.Damage);
        var lane = new EntityCoordinates(root, 64.5f, 3.5f);
        var post = Brain(guard).Post;
        await server.WaitAssertion(() =>
        {
            Assert.That(actions.ValidAction(spit), Is.True);
            foreach (var (mob, _, _) in patrols)
            {
                em.RemoveComponent<NPCMeleeCombatComponent>(mob);
                steering.Unregister(mob);
            }
            raid.Patrols.Clear();
            raid.Patrols.AddRange([spitter, defender]);
            xf.SetCoordinates(marine, lane.Offset(-3 * Vector2.UnitX));
            xf.SetCoordinates(shooter, lane.Offset(2 * Vector2.UnitX));
            xf.SetCoordinates(guard, lane);
            Brain(guard).Post = lane.Position;
            raid.NextScan = default;
        });
        await pair.RunTicksSync(3);
        var heldFire = false;
        await server.WaitAssertion(() =>
        {
            heldFire = actions.ValidAction(spit);
            if (!heldFire)
                return;
            var shot = (Content.Shared._RMC14.Xenonids.Projectile.Spit.Standard.XenoSpitActionEvent) actions.GetEvent(spit.Owner)!;
            shot.Target = At(marine);
            actions.PerformAction(shooter, spit, shot, predicted: false);
            Assert.That(shot.Handled, Is.True);
        });
        await pair.RunSeconds(1);
        await server.WaitAssertion(() =>
        {
            var heat = health.Damage.DamageDict.GetValueOrDefault("Heat") - before.DamageDict.GetValueOrDefault("Heat");
            TestContext.Out.WriteLine($"PvE probe: held={heldFire}, heat={heat}, guard={armor.TotalDamage - initial.GetTotal()}");
            Assert.That(!heldFire && heat >= 5, Is.True, $"Native spit: held={heldFire}, heat={heat}, guard={armor.TotalDamage - initial.GetTotal()}");
            Assert.That(armor.TotalDamage, Is.EqualTo(initial.GetTotal()), "The defender must not take friendly fire");
            Assert.That(Vector2.Distance(At(guard).Position, lane.Position), Is.LessThan(0.65f), "Hold the firing screen");
            TestContext.Out.WriteLine($"PvE screen: native spit through defender, {heat} heat on M3, no friendly damage");
            steering.Unregister(shooter);
            steering.Unregister(guard);
            damage.SetDamage(marine, health, before);
            Brain(guard).Post = post;
            foreach (var (id, position) in home)
                xf.SetCoordinates(id, position);
            raid.Patrols.Clear();
            raid.Patrols.AddRange(patrols);
            raid.Contact = null;
            raid.NextScan = default;
        });
    }
}
