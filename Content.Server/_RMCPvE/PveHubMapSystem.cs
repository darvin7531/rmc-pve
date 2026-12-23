using Content.Server.GameTicking;
using Content.Shared._RMCPvE;

namespace Content.Server._RMCPvE;

public sealed class PveHubMapSystem : EntitySystem
{
    [Dependency] private readonly SharedMapSystem _maps = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<PostGameMapLoad>(OnMapLoaded);
    }

    private void OnMapLoaded(PostGameMapLoad ev)
    {
        if (ev.GameMap.ID == "RMCPvEStaging")
            EnsureComp<PveHubMapComponent>(_maps.GetMapOrInvalid(ev.Map));
    }
}
