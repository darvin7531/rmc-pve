using System.Numerics;
using Content.Shared.Foldable;
using Content.Shared.Ghost;
using Content.Shared.Mind.Components;
using Content.Shared.Storage.EntitySystems;
using Robust.Shared.Map;

namespace Content.Server._RMCPvE;

public sealed partial class PveRaidSystem
{
    [Dependency] private readonly SharedEntityStorageSystem _patientStorage = default!;
    [Dependency] private readonly FoldableSystem _folds = default!;

    private static readonly Vector2 MedicalBay = new(1.5f, -2.5f);

    // A mind outside the manifest would otherwise keep the transit map alive indefinitely.
    private bool HasUnlistedPassenger(PveRaidMapComponent raid, EntityUid ship)
    {
        var minds = AllEntityQuery<MindContainerComponent, TransformComponent>();
        while (minds.MoveNext(out var uid, out var mind, out var transform))
        {
            if (transform.GridUid == ship && mind.HasMind && !raid.Accounts.ContainsKey(uid) && !HasComp<GhostComponent>(uid))
                return true;
        }
        return false;
    }

    // Only the original crew can occupy the marked berth. A chair, an open bag,
    // a carried container or a stretcher on another grid is not a medical berth.
    private string? MedicalStatus(EntityUid member, EntityUid ship)
    {
        var carrier = Transform(member).ParentUid;
        if (carrier == ship || !TryComp(carrier, out FoldableComponent? fold) || fold.IsFolded ||
            Transform(carrier).ParentUid != ship ||
            Vector2.DistanceSquared(Transform(carrier).LocalPosition, MedicalBay) > 0.75f * 0.75f ||
            _mobs.IsDead(member) || Abandoned(member))
            return null;

        return MetaData(carrier).EntityPrototype?.ID switch
        {
            "CMRollerBedSpawnFolded" when _buckle.IsBuckled(member) => "stretcher",
            "CMStasisBagFolded" when _containers.TryGetContainer(carrier, SharedEntityStorageSystem.ContainerName, out var bag) &&
                bag.ContainedEntities is [var patient] && patient == member => "stasis",
            _ => null,
        };
    }

    private bool BodyInAisle(EntityUid member, EntityUid ship)
    {
        var carrier = Transform(member).ParentUid;
        if (carrier == ship)
            return InCabin(Transform(member));
        return TryComp(carrier, out FoldableComponent? fold) && !fold.IsFolded &&
               Transform(carrier).ParentUid == ship && InCabin(Transform(carrier)) &&
               (_buckle.IsBuckled(member) || _containers.TryGetContainer(carrier, SharedEntityStorageSystem.ContainerName, out var bag) &&
                   bag.ContainedEntities is [var body] && body == member);
    }

    // Detach before the ordinary manifest is sealed: neither a patient nor their
    // inventory may be serialized a second time as part of a cargo item.
    private bool UnloadCarrier(EntityUid patient, EntityCoordinates destination)
    {
        var carrier = Transform(patient).ParentUid;
        if (_buckle.IsBuckled(patient))
            _buckle.Unbuckle(patient, null);
        else if (!_patientStorage.Remove(patient, carrier))
            return false;

        _transform.SetCoordinates(patient, destination);
        return _folds.TrySetFolded(carrier, Comp<FoldableComponent>(carrier), true);
    }
}
