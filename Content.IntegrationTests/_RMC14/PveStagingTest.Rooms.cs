#nullable enable
using System;
using System.Collections.Generic;
using System.Numerics;
using Content.Server.Interaction;
using Content.Shared.Doors.Components;
using Content.Shared.Doors.Systems;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Maps;
using Content.Shared.Physics;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.UnitTesting;

namespace Content.IntegrationTests._RMC14;

public sealed partial class PveStagingTest
{
    private static async Task CheckRooms(Pair.TestPair pair, EntityUid root, EntityUid[] team)
    {
        var server = pair.Server;
        var em = server.EntMan;
        var xf = server.System<SharedTransformSystem>();
        var hands = server.System<SharedHandsSystem>();
        var interact = server.System<InteractionSystem>();
        var doors = server.System<SharedDoorSystem>();
        var turf = server.System<TurfSystem>();
        var user = team[0];
        var cards = new Dictionary<string, EntityUid>();
        var gates = new Dictionary<string, EntityUid>();
        EntityCoordinates At(EntityUid id) => em.GetComponent<TransformComponent>(id).Coordinates;
        bool Blocked(EntityUid id) => turf.IsTileBlocked(root, At(id).Position.Floored(), CollisionGroup.MobMask);
        EntityCoordinates Outside(string room) => At(gates[room]).Offset(room == "Quarters" ? Vector2.UnitY : -Vector2.UnitY);

        // Finish each visit before the next AI tick, including the return to the landing site.
        await server.WaitAssertion(() =>
        {
            var items = em.AllEntityQueryEnumerator<MetaDataComponent, TransformComponent>();
            while (items.MoveNext(out var uid, out var meta, out var pos))
            {
                if (pos.ParentUid != root || meta.EntityPrototype?.ID is not { } id || !id.StartsWith("Pve", StringComparison.Ordinal))
                    continue;
                if (id.EndsWith("Key", StringComparison.Ordinal))
                    cards.Add(id[3..^3], uid);
                if (id.EndsWith("Door", StringComparison.Ordinal) && id != "PveHangarDoor")
                    gates.Add(id[3..^4], uid);
            }
            string[] names = ["Armory", "Lab", "Vault", "Medical", "Quarters"];
            Assert.That(cards.Keys, Is.EquivalentTo(names));
            Assert.That(gates.Keys, Is.EquivalentTo(names));
            var home = At(user);
            foreach (var (room, door) in gates)
            {
                Assert.That(Blocked(door), Is.True, room);
                xf.SetCoordinates(user, Outside(room));
                Assert.That(doors.TryOpen(door, user: user), Is.False, room);
                interact.InteractHand(user, door);
                var copy = em.SpawnEntity($"Pve{room}Key", At(user));
                Assert.That(hands.TryPickup(user, copy), Is.True);
                interact.InteractUsing(user, copy, door, At(door));
                em.DeleteEntity(copy);
                Assert.That(em.GetComponent<DoorComponent>(door).NextStateChange, Is.Null, room);
            }
            foreach (var (room, card) in cards)
            {
                var desk = At(card);
                xf.SetCoordinates(user, desk.Offset(room == "Quarters" ? Vector2.UnitY : -Vector2.UnitY));
                Assert.That(interact.InRangeUnobstructed(user, card), Is.True, room);
                interact.InteractHand(user, card);
                Assert.That(hands.GetActiveItem(user), Is.EqualTo(card), room);
                var gate = gates[room];
                interact.InteractUsing(user, card, gate, At(gate));
                Assert.That(em.GetComponent<DoorComponent>(gate).NextStateChange, Is.Null, "Remote use");
                foreach (var (other, door) in gates)
                {
                    if (other == room)
                        continue;
                    xf.SetCoordinates(user, Outside(other));
                    interact.InteractUsing(user, card, door, At(door));
                    Assert.That(em.GetComponent<DoorComponent>(door).NextStateChange, Is.Null, $"{room} opened {other}");
                }
                Assert.That(hands.TryDrop(user, card), Is.True);
                xf.SetCoordinates(card, desk);
            }
            foreach (var (room, card) in cards)
            {
                var gate = gates[room];
                xf.SetCoordinates(user, At(card).Offset(room == "Quarters" ? Vector2.UnitY : -Vector2.UnitY));
                Assert.That(hands.TryPickup(user, card), Is.True);
                xf.SetCoordinates(user, Outside(room));
                Assert.That(interact.InteractUsing(user, card, gate, At(gate)), Is.True, room);
                Assert.That(em.GetComponent<DoorComponent>(gate).NextStateChange, Is.Not.Null, room);
                Assert.That(em.EntityExists(card), Is.False, "The reader keeps the card");
            }
            xf.SetCoordinates(user, home);
        });
        await pair.RunSeconds(1);
        await server.WaitAssertion(() =>
        {
            foreach (var (room, door) in gates)
            {
                Assert.That(Blocked(door), Is.False, room);
                Assert.That(doors.TryClose(door, user: user), Is.False, "Cannot lock a squadmate inside");
            }
            TestContext.Out.WriteLine("PvE rooms: five original cards opened their shutters; copies, remote use and cross-matches rejected");
        });
    }
}
