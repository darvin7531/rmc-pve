using System.Linq;
using System.Numerics;
using Content.Shared.Item;
using Content.Shared.Prototypes;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.Server._RMCPvE;

[Prototype("pveSalvage")]
public sealed partial class PveSalvagePrototype : IPrototype
{
    [IdDataField] public string ID { get; private set; } = default!;
    [DataField(required: true)] public int Price;
    [DataField(required: true)] public List<Vector2i> Sites = new();
    [DataField] public int Count = 2;
}

public sealed partial class PveRaidSystem
{
    private void ValidateSalvage()
    {
        var sites = new HashSet<Vector2i>();
        foreach (var pool in _catalog.EnumeratePrototypes<PveSalvagePrototype>())
        {
            var item = _catalog.Index<EntityPrototype>(pool.ID);
            if (item.Abstract || !item.HasComponent<ItemComponent>(EntityManager.ComponentFactory) ||
                Prices.ContainsKey(pool.ID) || pool.Price <= 0 || pool.Count <= 0 ||
                pool.Sites.Count < pool.Count || pool.Sites.Any(site => !sites.Add(site)))
                throw new InvalidOperationException($"Invalid PvE salvage pool {pool.ID}");
        }
    }

    private void SpawnSalvage(EntityUid root)
    {
        foreach (var pool in _catalog.EnumeratePrototypes<PveSalvagePrototype>())
        {
            var candidates = pool.Sites.Select(tile => new EntityCoordinates(root, tile + new Vector2(0.5f)))
                .Where(ClearTile).ToList();
            if (candidates.Count < pool.Count)
                Log.Error($"Not enough clear PvE salvage sites for {pool.ID} on {root}");
            _random.Shuffle(candidates);
            foreach (var site in candidates.Take(pool.Count))
                Spawn(pool.ID, site);
        }
    }
}
