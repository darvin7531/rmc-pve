using System.Linq;
using Content.Server.GameTicking;
using Content.Server._RMC14.TacticalMap;
using Content.Shared._RMCPvE;

namespace Content.Server._RMCPvE;

public sealed class PveHubMapSystem : EntitySystem
{
    [Dependency] private readonly TacticalMapSystem _tactical = default!;
    [Dependency] private readonly SharedMapSystem _maps = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<PostGameMapLoad>(OnMapLoaded);
    }

    private void OnMapLoaded(PostGameMapLoad ev)
    {
        if (ev.GameMap.ID != "RMCPvEStaging")
            return;

        EnsureComp<PveHubMapComponent>(_maps.GetMapOrInvalid(ev.Map));
        _tactical.ChartSector(ev.Grids.Single(), "Waypoint", new()
        {
            [new(24, 28)] = "Аламо",
            [new(7, 24)] = "Тир",
            [new(39, 19)] = "Медблок",
            [new(52, 24)] = "Игротека",
            [new(4, 9)] = "Ве-Я",
            [new(13, 9)] = "Лавка Седого",
            [new(11, 2)] = "Диспетчер",
            [new(24, 3)] = "Зал брифинга",
            [new(24, 10)] = "Операции",
            [new(39, 6)] = "Камбуз",
        });
    }
}
