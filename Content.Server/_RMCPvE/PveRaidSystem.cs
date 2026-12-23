using System.Numerics;
using Content.Server.Shuttles.Systems;
using Content.Shared._RMCPvE;
using Content.Shared.Doors.Systems;
using Content.Shared.Buckle;
using Content.Shared.Humanoid;
using Content.Shared.Maps;
using Content.Shared.Mind.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.ParaDrop;
using Content.Shared.Physics;
using Robust.Shared.Containers;
using Robust.Shared.Map;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Player;
using Robust.Shared.Utility;

namespace Content.Server._RMCPvE;

[RegisterComponent]
public sealed partial class PveRaidMapComponent : Component
{
    public EntityUid Marine;
    public EntityUid? Alamo;
    public EntityCoordinates Home;
}

public sealed partial class PveRaidSystem : EntitySystem
{
    [Dependency] private readonly MapLoaderSystem _loader = default!;
    [Dependency] private readonly SharedMapSystem _maps = default!;

    [Dependency] private readonly SharedParaDropSystem _drops = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly SharedContainerSystem _containers = default!;
    [Dependency] private readonly SharedBuckleSystem _buckle = default!;
    [Dependency] private readonly MobStateSystem _mobs = default!;
    [Dependency] private readonly ShuttleSystem _shuttles = default!;
    [Dependency] private readonly SharedDoorSystem _doors = default!;
    [Dependency] private readonly TurfSystem _turf = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<ParaDroppableComponent, ParaDropFinishedEvent>(OnLanded);
    }

    private void OnLanded(Entity<ParaDroppableComponent> ent, ref ParaDropFinishedEvent args)
    {
        if (TryComp(Transform(ent).MapUid, out PveRaidMapComponent? raid) && raid.Marine == ent.Owner)
            RemCompDeferred<ParaDroppableComponent>(ent.Owner);
    }

    private bool CanTravel(EntityUid marine) => HasComp<ActorComponent>(marine) &&
        HasComp<HumanoidAppearanceComponent>(marine) && _mobs.IsAlive(marine) &&
        !_containers.IsEntityInContainer(marine) && !_buckle.IsBuckled(marine) &&
        !HasComp<SkyFallingComponent>(marine) && !HasComp<ParaDroppingComponent>(marine);

    public bool TryDeploy(EntityUid marine, out EntityUid raid)
    {
        raid = default;
        if (!CanTravel(marine) || HasComp<ParaDroppableComponent>(marine) ||
            Transform(marine).MapUid is not { } hub || !TryStart(hub, out var root))
            return false;

        // ponytail: one marine per fresh staging grid; groups need reserved landing tiles.
        var landing = new EntityCoordinates(root, 8.5f, 8.5f);
        if (!_turf.TryGetTileRef(landing, out var tile) || tile.Value.GridUid != root ||
            _turf.IsSpace(tile.Value) || _turf.IsTileBlocked(tile.Value, CollisionGroup.MobMask))
        {
            TryEnd(root);
            return false;
        }

        var state = Comp<PveRaidMapComponent>(root);
        state.Home = Transform(marine).Coordinates;
        state.Marine = marine;
        _drops.BeginDrop(marine, landing, AddComp<ParaDroppableComponent>(marine), scatter: false);
        raid = root;
        return true;
    }

    public bool TryCall(EntityUid marine)
    {
        var xform = Transform(marine);
        if (!CanTravel(marine) || xform.MapUid is not { } root || xform.ParentUid != root ||
            !TryComp(root, out PveRaidMapComponent? raid) || raid.Marine != marine || Exists(raid.Alamo) ||
            Vector2.DistanceSquared(xform.LocalPosition, new Vector2(8.5f, 15.5f)) > 4)
            return false;

        // The aft door at (0.5, -4.5) meets the north edge of the staging pad at y=16.
        if (!_loader.TryLoadGrid(xform.MapID, new ResPath("/Maps/_RMC14/Shuttles/dropship_alamo_pve.yml"),
                out var grid, offset: new Vector2(8, 21)))
            return false;

        var ship = grid.Value.Owner;
        _shuttles.Disable(ship);
        var children = Transform(ship).ChildEnumerator;
        while (children.MoveNext(out var child))
        {
            if (MetaData(child).EntityPrototype?.ID != "CMAlamoDoorAft" || !_doors.TryOpenAndBolt(child))
                continue;

            raid.Alamo = ship;
            return true;
        }

        Del(ship);
        return false;
    }

    public bool TryReturn(EntityUid marine)
    {
        if (!CanTravel(marine) || Transform(marine).MapUid is not { } root ||
            !TryComp(root, out PveRaidMapComponent? raid) || raid.Marine != marine ||
            raid.Alamo is not { } ship || Transform(marine).ParentUid != ship ||
            Transform(marine).LocalPosition is not { X: >= -1 and < 2, Y: >= -4 and < 4 } ||
            !raid.Home.IsValid(EntityManager) || !HasComp<PveHubMapComponent>(Transform(raid.Home.EntityId).MapUid))
            return false;

        _transform.SetCoordinates(marine, raid.Home);
        if (!HasComp<PveHubMapComponent>(Transform(marine).MapUid))
            return false;

        TryEnd(root);
        return true;
    }

    // The map root identifies one live raid. Never persist its EntityUid across restarts.
    public bool TryStart(EntityUid hub, out EntityUid raid)
    {
        raid = default;
        if (!HasComp<PveHubMapComponent>(hub) ||
            !_loader.TryLoadMap(new ResPath("/Maps/_RMCPvE/raid.yml"), out var map, out _))
            return false;

        var root = map.Value.Owner;
        try
        {
            AddComp<PveRaidMapComponent>(root);
            _maps.InitializeMap((root, map.Value.Comp));
            raid = root;
            return true;
        }
        catch
        {
            Del(root);
            throw;
        }
    }

    public bool TryEnd(EntityUid raid)
    {
        if (!HasComp<PveRaidMapComponent>(raid) || HasComp<PveHubMapComponent>(raid))
            return false;

        // During the initial fall the player is still on the hub map.
        var incoming = AllEntityQuery<SkyFallingComponent>();
        while (incoming.MoveNext(out _, out var fall))
        {
            if (fall.TargetCoordinates?.EntityId == raid)
                return false;
        }

        // A disconnected player's body still owns a mind.
        var minds = AllEntityQuery<MindContainerComponent, TransformComponent>();
        while (minds.MoveNext(out _, out var mind, out var transform))
        {
            if (transform.MapUid == raid && mind.HasMind)
                return false;
        }

        var actors = AllEntityQuery<ActorComponent, TransformComponent>();
        while (actors.MoveNext(out _, out _, out var actorTransform))
        {
            if (actorTransform.MapUid == raid)
                return false;
        }

        Del(raid);
        return true;
    }
}
