using System.Collections.Generic;
using System.Numerics;
using Content.Client.Weapons.Ranged.Systems;
using Content.Shared._RMC14.Attachable.Systems;
using Content.Shared._RMC14.Weapons.Ranged.Flamer;
using Content.Shared._RMC14.CCVar;
using Content.Shared.Wieldable.Components;
using Robust.Client.Graphics;
using Robust.Client.Input;
using Robust.Client.Player;
using Robust.Shared.Enums;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Configuration;

namespace Content.Client._RMC14.Weapons.Ranged.Flamer;

public sealed class RMCFlamerPreviewOverlay : Overlay
{
    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV;

    private static readonly Color FallbackColor = Color.OrangeRed;
    private const float OutlineAlpha = 0.45f;
    private const float OutlineThickness = 0.04f;

    private readonly Dictionary<EntityUid, (float TileSize, HashSet<Vector2i> Tiles)> _tilesByGrid = new();
    private readonly HashSet<Vector2i> _firstGridTiles = new();
    private readonly IInputManager _input;
    private readonly IEyeManager _eye;
    private readonly IPlayerManager _player;
    private readonly IConfigurationManager _config;
    private readonly GunSystem _guns;
    private readonly SharedMapSystem _mapSystem;
    private readonly SharedTransformSystem _transform;
    private readonly SharedRMCFlamerSystem _flamer;
    private readonly AttachableHolderSystem _attachableHolder;
    private readonly EntityQuery<RMCFlamerAmmoProviderComponent> _flamerQ;
    private readonly EntityQuery<WieldableComponent> _wieldableQ;
    private readonly EntityQuery<TransformComponent> _xformQ;

    public RMCFlamerPreviewOverlay(IEntityManager ents)
    {
        _input = IoCManager.Resolve<IInputManager>();
        _eye = IoCManager.Resolve<IEyeManager>();
        _player = IoCManager.Resolve<IPlayerManager>();
        _config = IoCManager.Resolve<IConfigurationManager>();
        _guns = ents.System<GunSystem>();
        _mapSystem = ents.System<SharedMapSystem>();
        _transform = ents.System<SharedTransformSystem>();
        _flamer = ents.System<SharedRMCFlamerSystem>();
        _attachableHolder = ents.System<AttachableHolderSystem>();
        _flamerQ = ents.GetEntityQuery<RMCFlamerAmmoProviderComponent>();
        _wieldableQ = ents.GetEntityQuery<WieldableComponent>();
        _xformQ = ents.GetEntityQuery<TransformComponent>();
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (!_config.GetCVar(RMCCVars.RMCMarineEquipmentPreviews))
            return;

        var player = _player.LocalEntity;
        if (player == null)
            return;

        if (!_guns.TryGetGun(player.Value, out var gunUid, out _) || !_flamerQ.TryComp(gunUid, out var flamer))
            return;

        var wielded = false;
        if (_wieldableQ.TryComp(gunUid, out var wieldable))
        {
            wielded = wieldable.Wielded;
        }
        else if (_attachableHolder.TryGetHolder(gunUid, out var holderUid) &&
                 holderUid != null &&
                 _wieldableQ.TryComp(holderUid.Value, out var holderWieldable))
        {
            wielded = holderWieldable.Wielded;
        }

        if (!wielded)
            return;

        var mousePos = _eye.PixelToMap(_input.MouseScreenPosition);
        if (mousePos.MapId == MapId.Nullspace)
            return;

        if (!_xformQ.TryComp(player.Value, out var xform))
            return;

        var originMap = _transform.GetMapCoordinates(player.Value, xform: xform);
        if (originMap.MapId != mousePos.MapId)
            return;

        var fromCoordinates = xform.Coordinates;
        var toCoordinates = _transform.ToCoordinates(player.Value, mousePos);

        if (!_flamer.TryGetPreviewTiles((gunUid, flamer), fromCoordinates, toCoordinates, out var tiles))
            return;

        var baseColor = _flamer.TryGetFuelColor((gunUid, flamer), out var fuelColor) ? fuelColor : FallbackColor;
        baseColor = baseColor.WithAlpha(1f);
        var outlineColor = baseColor.WithAlpha(OutlineAlpha);

        // Reuse storage, never the footprint: obstacles and the aim point can change every frame.
        _tilesByGrid.Clear();
        _firstGridTiles.Clear();
        foreach (var tile in tiles)
        {
            if (tile.Coordinates.MapId != args.MapId)
                continue;

            if (!_mapSystem.TryFindGridAt(tile.Coordinates, out var gridUid, out var grid))
                continue;

            var indices = _mapSystem.CoordinatesToTile(gridUid, grid, tile.Coordinates);
            if (!_tilesByGrid.TryGetValue(gridUid, out var set))
            {
                set = (grid.TileSize, _tilesByGrid.Count == 0 ? _firstGridTiles : new HashSet<Vector2i>());
                _tilesByGrid.Add(gridUid, set);
            }

            set.Tiles.Add(indices);
        }

        var handle = args.WorldHandle;
        foreach (var (gridUid, set) in _tilesByGrid)
        {
            var matrix = _transform.GetWorldMatrix(gridUid);
            var tileSize = set.TileSize;
            var tileSizeVec = new Vector2(tileSize, tileSize);

            foreach (var indices in set.Tiles)
            {
                var baseLocal = new Vector2(indices.X * tileSize, indices.Y * tileSize);
                var p00 = Vector2.Transform(baseLocal, matrix);
                var p10 = Vector2.Transform(baseLocal + new Vector2(tileSize, 0f), matrix);
                var p11 = Vector2.Transform(baseLocal + tileSizeVec, matrix);
                var p01 = Vector2.Transform(baseLocal + new Vector2(0f, tileSize), matrix);

                if (!set.Tiles.Contains(new Vector2i(indices.X, indices.Y + 1)))
                    DrawLine(handle, p01, p11, outlineColor);
                if (!set.Tiles.Contains(new Vector2i(indices.X, indices.Y - 1)))
                    DrawLine(handle, p00, p10, outlineColor);
                if (!set.Tiles.Contains(new Vector2i(indices.X + 1, indices.Y)))
                    DrawLine(handle, p10, p11, outlineColor);
                if (!set.Tiles.Contains(new Vector2i(indices.X - 1, indices.Y)))
                    DrawLine(handle, p00, p01, outlineColor);
            }
        }
    }

    private static void DrawLine(DrawingHandleWorld handle, Vector2 from, Vector2 to, Color color)
    {
        var delta = to - from;
        if (delta.LengthSquared() <= 0f || OutlineThickness <= 0f)
        {
            handle.DrawLine(from, to, color);
            return;
        }

        var perp = new Vector2(-delta.Y, delta.X);
        if (perp.LengthSquared() <= 0f)
        {
            handle.DrawLine(from, to, color);
            return;
        }

        perp = Vector2.Normalize(perp);
        var offset = perp * (OutlineThickness * 0.5f);

        handle.DrawLine(from, to, color);
        handle.DrawLine(from + offset, to + offset, color);
        handle.DrawLine(from - offset, to - offset, color);
    }
}
