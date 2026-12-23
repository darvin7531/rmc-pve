using Content.Shared._RMCPvE;
using Content.Shared.Mind.Components;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Player;
using Robust.Shared.Utility;

namespace Content.Server._RMCPvE;

[RegisterComponent]
public sealed partial class PveRaidMapComponent : Component;

public sealed partial class PveRaidSystem : EntitySystem
{
    [Dependency] private readonly MapLoaderSystem _loader = default!;
    [Dependency] private readonly SharedMapSystem _maps = default!;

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
