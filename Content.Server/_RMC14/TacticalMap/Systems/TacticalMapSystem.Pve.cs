using Content.Server._RMCPvE;
using Content.Shared._RMC14.TacticalMap;
using Content.Shared._RMCPvE;
using Content.Shared.Maps;
using Content.Shared.Physics;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;

namespace Content.Server._RMC14.TacticalMap;

public sealed partial class TacticalMapSystem
{
    [Dependency] private TurfSystem _turf = default!;

    private bool IsPrivateSector(EntityUid? map) =>
        HasComp<PveHubMapComponent>(map) || HasComp<PveRaidMapComponent>(map);

    // PvE grids have no AreaGrid. Capture terrain and fixed cover once, after placement,
    // without turning players, drops or moving enemies into permanent walls.
    internal void ChartSector(EntityUid deck, string name, Dictionary<Vector2i, string> landmarks)
    {
        var grid = Comp<MapGridComponent>(deck);
        var chart = AddComp<TacticalMapComponent>(deck);
        chart.DisplayName = name;
        chart.AreaLabels = landmarks;
        chart.BaseDirty = false;
        var raid = HasComp<PveRaidMapComponent>(deck);
        foreach (var tile in _map.GetAllTiles(deck, grid))
        {
            if (_turf.IsSpace(tile))
                continue;

            var pos = tile.GridIndices;
            var key = TacticalMapChunk.ToChunk(pos);
            if (!chart.Chunks.TryGetValue(key, out var chunk))
                chart.Chunks[key] = chunk = new TacticalMapChunk { LastUpdate = _timing.CurTick };

            var floor = _turf.GetContentTileDefinition(tile).ID;
            var color = raid ? 0xFF435766u : floor switch
            {
                "CMFloorCargo" or "CMFloorCargoArrowUp" or "CMFloorStriped0" => 0xFFAA8042u,
                "RMCPlanetHybrisaUndergroundWeedable" => 0xFF744661u,
                _ when floor.StartsWith("CMPlanetMarsCave", StringComparison.Ordinal) => 0xFF513E50u,
                _ when floor.Contains("Grass") || floor.Contains("Dirt") => 0xFF34544Bu,
                _ when floor.Contains("Water") => 0xFF275477u,
                _ when floor.Contains("Plating") => 0xFF394957u,
                _ => 0xFF566C78u,
            };
            var anchored = _map.GetAnchoredEntities(deck, grid, pos);
            while (anchored.MoveNext(out var structure))
            {
                if (!TryComp(structure, out PhysicsComponent? body) || !body.CanCollide ||
                    (body.CollisionLayer & (int) CollisionGroup.MobMask) == 0)
                    continue;

                color = 0xFFB4C7C9u;
                break;
            }

            var index = TacticalMapChunk.GetIndex(pos);
            chunk.Colors[index] = color;
            chunk.Flags[index] = (uint) TacticalMapTileFlags.Area;
            chart.BoundsMin = chart.HasBounds ? Vector2i.ComponentMin(chart.BoundsMin, pos) : pos;
            chart.BoundsMax = chart.HasBounds ? Vector2i.ComponentMax(chart.BoundsMax, pos) : pos;
            chart.HasBounds = true;
        }
        Dirty(deck, chart);
    }
}
