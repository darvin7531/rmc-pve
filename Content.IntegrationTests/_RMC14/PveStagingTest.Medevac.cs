#nullable enable
using Content.Server._RMCPvE;
using Content.Shared.Buckle;
using Content.Shared.Foldable;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.Storage.EntitySystems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.UnitTesting;

namespace Content.IntegrationTests._RMC14;

public sealed partial class PveStagingTest
{
    private static EntityUid BoardPatient(Pair.TestPair pair, EntityUid ship, EntityUid[] team, bool stasis)
    {
        var server = pair.Server;
        var em = server.EntMan;
        var transform = server.System<SharedTransformSystem>();
        var raids = server.System<PveRaidSystem>();
        var patient = team[3];
        var aisle = new EntityCoordinates(ship, 0.5f, -3.5f);
        var id = stasis ? "CMStasisBagFolded" : "CMRollerBedSpawnFolded";
        var carrier = em.SpawnEntity(id, aisle);
        Assert.That(server.System<FoldableSystem>().TrySetFolded(carrier, em.GetComponent<FoldableComponent>(carrier), false), Is.True);
        Assert.That(raids.TryReturn(team[0]), Is.False, "Empty carrier cannot replace a missing passenger");
        transform.SetCoordinates(patient, aisle);
        if (stasis)
            Assert.That(server.System<SharedEntityStorageSystem>().Insert(patient, carrier), Is.True);
        else
            Assert.That(server.System<SharedBuckleSystem>().TryBuckle(patient, patient, carrier, popup: false), Is.True);
        Assert.That(em.GetComponent<TransformComponent>(patient).ParentUid, Is.EqualTo(carrier));
        server.System<MobStateSystem>().ChangeMobState(patient, MobState.Critical);
        Assert.That(raids.TryReturn(team[0]), Is.False, "Move the occupied carrier onto the cross first");
        transform.SetCoordinates(carrier, new EntityCoordinates(ship, 1.5f, -2.5f));
        Assert.That(raids.TryReturn(patient), Is.False, "A patient cannot pilot the ship");
        return carrier;
    }
}
