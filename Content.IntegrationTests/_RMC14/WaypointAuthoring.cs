using System.Collections.Generic;
using System.IO;
using System.Linq;
using Robust.Shared.ContentPack;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Utility;

namespace Content.IntegrationTests._RMC14;

[TestFixture]
public sealed class WaypointAuthoring
{
    [Test]
    public async Task Deck()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var server = pair.Server;
        var loader = server.System<MapLoaderSystem>();
        var maps = server.System<SharedMapSystem>();
        var tiles = server.ResolveDependency<ITileDefinitionManager>();
        var files = server.ResolveDependency<IResourceManager>().UserData;
        await server.WaitAssertion(() =>
        {
            Assert.That(loader.TryLoadGeneric(new ResPath("/Maps/_RMCPvE/waypoint.yml"), out var loaded));
            var grid = loaded!.Grids.Single();
            var id = server.EntMan.GetComponent<TransformComponent>(grid.Owner).MapID;
            var edits = new List<(Vector2i, Tile)>();
            for (var y = 0; y < 32; y++)
            for (var x = 0; x < 48; x++)
            {
                var tile = (x, y) switch
                {
                    (0 or 47, _) or (_, 0 or 31) => "Plating",
                    (24, 5 or 9 or 12 or 15 or 18) => "CargoArrowUp",
                    (23 or 25, >= 3 and <= 17) => "SteelSilverFull",
                    (24, >= 3 and <= 17) => "Cargo",
                    (7 or 40, 11 or 18) => "CargoArrowUp",
                    (15 or 19, 7 or 14) => "CargoArrowLeft",
                    (29 or 33, 7 or 14) => "CargoArrowRight",
                    (>= 34, >= 19) when y == 23 || x == 40 => "SteelSterileGreen",
                    (>= 34, >= 19) => "Sterile",
                    (>= 35 and <= 45, >= 2 and <= 7) => "Wood",
                    (<= 14, >= 19) when x is 2 or 5 or 9 or 12 => "SteelSilverFull",
                    (<= 14, >= 19) when y == 20 => "SteelAlphaFull",
                    (<= 14, >= 19) => "SteelSterileDark",
                    (<= 14, 3 or 8) => "SteelBravoFull",
                    (<= 14, <= 10) => "Cargo",
                    (>= 16 and <= 32, >= 16) when x is 19 or 29 || y is 16 or 29 => "SteelCharlieFull",
                    (>= 16 and <= 32, >= 16) => "Plating",
                    (_, 12 or 16) => "SteelSilverFull",
                    (17 or 19 or 29 or 31, <= 9) => "SteelDeltaFull",
                    _ => "Steel",
                };
                edits.Add((new Vector2i(x, y), new Tile(tiles["CMFloor" + tile].TileId)));
            }
            maps.SetTiles(grid, edits);
            var path = new ResPath("/deck.yml");
            Assert.That(loader.TrySaveMap(id, path));
            File.WriteAllText(System.Environment.GetEnvironmentVariable("DECK_PATH")!, files.ReadAllText(path));
            maps.DeleteMap(id);
        });
        await pair.CleanReturnAsync();
    }
}
