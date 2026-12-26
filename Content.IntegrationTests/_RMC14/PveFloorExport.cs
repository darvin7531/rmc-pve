using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Robust.Shared.ContentPack;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Utility;
using Robust.UnitTesting;

namespace Content.IntegrationTests._RMC14;

[TestFixture]
public sealed class PveFloorExport
{
    [Test]
    public async Task ExportTerrain()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var tiles = server.ResolveDependency<ITileDefinitionManager>();
        var files = server.ResolveDependency<IResourceManager>().UserData;
        var plan = File.ReadAllText(Path.Combine(Environment.GetEnvironmentVariable("GITHUB_WORKSPACE")!, "Tools/pve-floor.txt")).Trim().Split("\n--\n");
        var materials = plan[0].Split('\n');
        await server.WaitAssertion(() =>
        {
            var loader = server.System<MapLoaderSystem>();
            var maps = server.System<SharedMapSystem>();
            foreach (var (name, data, left, bottom) in new[] { ("lv624", plan[1], -64, -64), ("waypoint", plan[2], 48, 0) })
            {
                Assert.That(loader.TryLoadMap(new ResPath($"/Maps/_RMCPvE/{name}.yml"), out var map, out _), Is.True);
                var deck = maps.GetAllGrids(map!.Value.Comp.MapId).Single();
                var floor = new List<(Vector2i, Tile)>();
                var y = bottom;
                foreach (var row in data.Split('\n'))
                {
                    var x = left;
                    foreach (var c in row)
                    {
                        if (c != '.')
                            floor.Add((new Vector2i(x, y), new Tile(tiles[materials["ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789".IndexOf(c)]].TileId)));
                        x++;
                    }
                    y++;
                }
                maps.SetTiles(deck.Owner, deck.Comp, floor);
                var target = new ResPath($"/{name}.yml");
                Assert.That(loader.TrySaveMap(map.Value.Comp.MapId, target));
                File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!, $"{name}.yml"), files.ReadAllText(target));
                maps.DeleteMap(map.Value.Comp.MapId);
            }
        });
        await pair.CleanReturnAsync();
    }
}
