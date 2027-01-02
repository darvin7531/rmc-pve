using System.Diagnostics;
using System.Linq;
using System.Numerics;
using Content.Server.GameTicking;
using Content.Shared._RMC14.ParaDrop;
using Robust.Shared.Prototypes;
using Robust.Shared.EntitySerialization;
using Robust.Shared.Map;
using Robust.Shared.Serialization.Manager;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.Markdown.Sequence;
using Robust.Shared.Serialization.Markdown.Value;
using Robust.Shared.Utility;

namespace Content.Server._RMCPvE;

public sealed partial class PveRaidSystem
{
    [Dependency] private readonly Content.Server._RMC14.TacticalMap.TacticalMapSystem _tactical = default!;
    [Dependency] private readonly ISerializationManager _serialization = default!;

    // Clear the expanded colony during the return flight, still under the shared 4 ms budget.
    private const int CleanupBatch = 48;
    private const string ColonyPath = "/Maps/_RMCPvE/lv624.yml";
    private const string ShipPath = "/Maps/_RMC14/Shuttles/dropship_alamo_pve.yml";
    private MappingDataNode? _terrain;
    private MappingDataNode? _ship;
    private readonly List<(string Prototype, Vector2 Position)> _placements = new();

    private void ReadTemplates(PostGameMapLoad ev)
    {
        if (ev.GameMap.ID != "RMCPvEStaging")
            return;

        if (!_loader.TryReadFile(new ResPath(ColonyPath), out _terrain) ||
            !_loader.TryReadFile(new ResPath(ShipPath), out _ship))
            throw new InvalidOperationException("Cannot read PvE maps");

        // The native loader owns the terrain. Only independent, position-only props can be streamed.
        _placements.Clear();
        var groups = _terrain.Get<SequenceDataNode>("entities");
        foreach (var group in groups.Cast<MappingDataNode>().Skip(1))
        {
            var id = group.Get<ValueDataNode>("proto").Value;
            if (!_catalog.HasIndex<EntityPrototype>(id))
                throw new InvalidOperationException($"Unknown placement in {ColonyPath}: {id}");
            foreach (var entity in group.Get<SequenceDataNode>("entities").Cast<MappingDataNode>())
            {
                var components = entity.Get<SequenceDataNode>("components");
                if (entity.Count != 2 || components.Count != 1 || components[0] is not MappingDataNode xf ||
                    xf.Count != 3 || xf.Get<ValueDataNode>("type").Value != "Transform" ||
                    xf.Get<ValueDataNode>("parent").Value != "1")
                    throw new InvalidOperationException($"Unsupported placement in {ColonyPath}: {id}");
                _placements.Add((id, _serialization.Read<Vector2>(xf["pos"])));
            }
        }
        _terrain["entities"] = new SequenceDataNode(groups[0]);
        LoadQuests();
        LoadJobs();

        // Pay first-use costs (component readers, physics, YAML writers) before anyone joins.
        if (!_loader.TryLoadMap(new ResPath("/Maps/_RMCPvE/raid.yml"), out var map, out _))
            throw new InvalidOperationException("Cannot load the training ground");
        var root = map.Value.Owner;
        try
        {
            _maps.InitializeMap(root);
            if (!LoadShip(Transform(root).MapID, out var ship))
                throw new InvalidOperationException("Cannot load the Alamo");
            _shuttles.Disable(ship);
            var site = new EntityCoordinates(root, 8.5f, 8.5f);
            foreach (var id in new[] { "CMFirstAidKitFilled", "CMBackpackMarine", "RMCWeaponRifleM54CStripped", "CMGauze1" }
                         .Concat(_catalog.EnumeratePrototypes<PveObjectivePrototype>()
                             .Where(g => g.Kind == PveObjectiveKind.Extract).Select(g => g.Target.Id)).Distinct())
            {
                var item = Spawn(id, site);
                if (!_loader.TrySaveEntity(item, System.IO.TextWriter.Null))
                    throw new InvalidOperationException($"Cannot serialize {id}");
            }
            // Exercise the first spawn and shutdown of each colony prototype before the flight.
            foreach (var id in _placements.Select(p => p.Prototype).Distinct())
                Del(Spawn(id, site));
            Spawn("RMCPvERunner", site);
            Spawn("RMCPvEDrone", site);
            Spawn("RMCPvEHunter", site);
            Spawn("RMCPvESpitter", site);
            Spawn("RMCPvEDefender", site);
            Spawn("RMCCrateAmmo", site);
            Spawn("RMCCrateGreen", site);
            // Pay prototype and scorch decal initialization costs on the disposable map, not on first contact.
            Del(Spawn("CMGrenadeHighExplosive", site));
            _fire.SpawnFireDiamond("RMCTileFireNapalmBase", site, 1);
        }
        finally
        {
            Del(root);
        }
    }

    private bool LoadTerrain(out EntityUid root)
    {
        root = default;
        if (_terrain == null || !_loader.TryLoadGeneric(_terrain.Copy(), ColonyPath, out var loaded,
                new MapLoadOptions { ExpectedCategory = FileCategory.Map }))
            return false;
        root = loaded.Maps.Single().Owner;
        return true;
    }

    private bool LoadShip(MapId map, out EntityUid ship, bool hangar = false)
    {
        ship = default;
        var options = new MapLoadOptions { ExpectedCategory = FileCategory.Grid, MergeMap = map, Offset = new Vector2(8, hangar ? 22 : 21) };
        if (_ship == null || !_loader.TryLoadGeneric(_ship.Copy(), ShipPath, out var loaded, options))
            return false;
        ship = loaded.Grids.Single().Owner;
        return true;
    }

    // Share the time slice across all flights. Never land on an unfinished colony.
    private static bool WithinBudget(long start) => Stopwatch.GetElapsedTime(start).TotalMilliseconds < 4;

    private void Populate(EntityUid root, PveRaidMapComponent raid, long start, float frameTime)
    {
        while (raid.Placement < _placements.Count && WithinBudget(start))
        {
            var (id, pos) = _placements[raid.Placement];
            var placed = Spawn(id, new EntityCoordinates(root, pos));
            if (id is "WallXenoResin" or "XenoNest")
                raid.Resin.Add(placed);
            if (id == "XenoNest")
                raid.Nests.Add(placed);
            BindFieldTarget(raid, placed, id, pos);
            if (BindTarget(raid, placed, id, PveObjectiveKind.Destroy))
                AddComp<PveStrikeTargetComponent>(placed);
            raid.Placement++;
        }
        if (raid.Placement == _placements.Count && WithinBudget(start))
        {
            _tactical.ChartSector(root, "LV-624", new()
            {
                [new(-50, 16)] = "Пост UNMC",
                [new(-24, 15)] = "Медпункт",
                [new(7, 10)] = "Высадка",
                [new(27, 11)] = "Теплица",
                [new(52, 24)] = "Солнечные панели",
                [new(80, 22)] = "Пещеры",
                [new(-51, -6)] = "Фермы",
                [new(6, -5)] = "Офисы",
                [new(37, -21)] = "Администрация",
                [new(-51, -30)] = "Энергоцех",
                [new(96, -28)] = "Буровая",
                [new(63, -40)] = "Южное шоссе",
                [new(-46, -52)] = "Западный склад",
                [new(-16, -52)] = "Госпиталь",
                [new(4, -52)] = "Общежитие",
                [new(23, -52)] = "Столовая",
                [new(44, -54)] = "Грузовой терминал",
            });
            raid.Placement++;
        }
        // Finalization shares the same budget as scenery. Never spawn the entire hive in one burst.
        if (raid.Placement == _placements.Count + 1 && WithinBudget(start))
        {
            SpawnSalvage(root);
            PopulateRooms(root);
            raid.Placement++;
        }
        if (raid.Placement == _placements.Count + 2 && WithinBudget(start) && StartPatrols(root, raid, start))
        {
            raid.PreparingNavigation = true;
            raid.Placement++;
        }
        if (raid.Placement == _placements.Count + 3 && !raid.PreparingNavigation)
        {
            raid.Placement = -1;
            return;
        }

        foreach (var member in raid.Accounts.Keys)
        {
            if (TryComp(member, out SkyFallingComponent? fall) && fall.RemainingTime <= frameTime * 2)
            {
                fall.RemainingTime += 0.25f;
                Dirty(member, fall);
            }
        }
    }

    private void TrimMap(EntityUid root, long start)
    {
        var xf = Transform(root);
        if (!WithinBudget(start) || Occupied(root))
            return;
        Span<EntityUid> batch = stackalloc EntityUid[CleanupBatch];
        var children = xf.ChildEnumerator;
        var count = 0;
        while (count < batch.Length && children.MoveNext(out var child))
            batch[count++] = child;
        for (var i = 0; i < count && WithinBudget(start); i++)
            Del(batch[i]);
    }
}
