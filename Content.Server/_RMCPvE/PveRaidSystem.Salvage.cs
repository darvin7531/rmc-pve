using System.Linq;
using System.Numerics;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.Server._RMCPvE;

public sealed partial class PveRaidSystem
{
    private static readonly (EntProtoId Item, Vector2i[] Sites)[] Salvage =
    [
        ("PveSalvageTape",   [new(-54, 17),  new(63, -53), new(-33, -29)]),
        ("PveSalvageChip",   [new(-48, -51), new(28, 25),  new(41, -54)]),
        ("PveSalvageSample", [new(-54, -6),  new(-25, 15), new(20, -6)]),
        ("PveSalvageLedger", [new(-19, -53), new(3, -53),  new(21, -53)]),
        ("PveSalvageRelay",  [new(-46, 16),  new(49, 24),  new(69, -53)]),
        ("PveSalvageFilter", [new(-46, -31), new(95, -5),  new(99, -29)]),
        ("PveSalvageCell",   [new(-53, -31), new(48, -54), new(94, -29)]),
        ("PveSalvageValve",  [new(-34, -7),  new(94, -53), new(99, -6)]),
    ];

    internal static IEnumerable<Vector2i> SalvageSites => Salvage.SelectMany(group => group.Sites);

    private void SpawnSalvage(EntityUid root)
    {
        foreach (var (item, sites) in Salvage)
        {
            var candidates = sites.Select(tile => new EntityCoordinates(root, tile + new Vector2(0.5f)))
                .Where(ClearTile).ToList();
            if (candidates.Count < 2)
                Log.Error($"Not enough clear PvE salvage sites for {item} on {root}");
            _random.Shuffle(candidates);
            foreach (var site in candidates.Take(2))
                Spawn(item, site);
        }
    }
}
