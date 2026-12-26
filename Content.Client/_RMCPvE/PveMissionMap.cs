using System.Numerics;
using Content.Client.Resources;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Input;
using Robust.Shared.Maths;

namespace Content.Client._RMCPvE;

// A planning chart, never a feed from an active raid. LV-624 spans [-16,80) x [-32,32).
public sealed class PveMissionMap : Control
{
    private readonly Texture _chart = IoCManager.Resolve<IResourceCache>().GetTexture("/Textures/_RMCPvE/lv624-briefing.png");
    private readonly Button _archive = new() { Text = "Архив", ToolTip = "Вывоз диска", MinWidth = 82 };
    private readonly Button _hive = new() { Text = "Улей", ToolTip = "Уничтожение ядра", MinWidth = 72 };
    private readonly Label _landing = new() { Text = "Высадка", FontColorOverride = Color.FromHex("#9CEBFF") };
    private readonly Label _evac = new() { Text = "Эвакуация", FontColorOverride = Color.FromHex("#9EE6AC") };
    private static readonly Color Route = Color.FromHex("#FFCA68");
    private static readonly Vector2[] ArchiveRoute = [new(8, 8), new(8, 3), new(22, 3), new(22, -29), new(42, -29)];
    private static readonly Vector2[] HiveRoute = [new(8, 8), new(8, 3), new(66, 3), new(66, -7), new(70, -7)];
    private static readonly Vector2 Beacon = new(7, 13);
    private bool _assault;

    public event Action<bool>? Selected;

    public PveMissionMap()
    {
        MouseFilter = MouseFilterMode.Stop;
        var group = new ButtonGroup();
        _archive.Group = _hive.Group = group;
        _archive.OnPressed += _ => Selected?.Invoke(false);
        _hive.OnPressed += _ => Selected?.Invoke(true);
        AddChild(_archive);
        AddChild(_hive);
        AddChild(_landing);
        AddChild(_evac);
    }

    public void Preview(bool assault)
    {
        _assault = assault;
        (assault ? _hive : _archive).Pressed = true;
    }

    private static Vector2 Point(Vector2 tile, Vector2 size) =>
        new((tile.X + 16.5f) * size.X / 96, (31.5f - tile.Y) * size.Y / 64);

    protected override void KeyBindDown(GUIBoundKeyEventArgs args)
    {
        base.KeyBindDown(args);
        if (args.Function != EngineKeyFunctions.UIClick)
            return;

        var hive = Vector2.Distance(args.RelativePosition, Point(HiveRoute[^1], Size)) <= 14;
        if (!hive && Vector2.Distance(args.RelativePosition, Point(ArchiveRoute[^1], Size)) > 14)
            return;

        Selected?.Invoke(hive);
        args.Handle();
    }

    protected override Vector2 ArrangeOverride(Vector2 finalSize)
    {
        void Place(Control child, Vector2 tile, Vector2 offset)
        {
            var pos = Point(tile, finalSize) + offset;
            child.Arrange(UIBox2.FromDimensions(pos, child.DesiredSize));
        }

        Place(_archive, ArchiveRoute[^1], new(-_archive.DesiredSize.X / 2, -_archive.DesiredSize.Y - 12));
        Place(_hive, HiveRoute[^1], new(-_hive.DesiredSize.X, 12));
        Place(_landing, ArchiveRoute[0], new(11, -9));
        Place(_evac, Beacon, new(11, -18));
        return finalSize;
    }

    protected override void Draw(DrawingHandleScreen handle)
    {
        handle.DrawTextureRect(_chart, PixelSizeBox);
        var size = new Vector2(PixelSize.X, PixelSize.Y);
        var path = _assault ? HiveRoute : ArchiveRoute;
        for (var i = 1; i < path.Length; i++)
        {
            var a = Point(path[i - 1], size);
            var b = Point(path[i], size);
            handle.DrawRect(new UIBox2(Vector2.Min(a, b) - Vector2.One * UIScale,
                Vector2.Max(a, b) + Vector2.One * UIScale), Route);
        }

        void Pin(Vector2 tile, Color color, bool selected = false)
        {
            var center = Point(tile, size);
            handle.DrawCircle(center, 7 * UIScale, Color.Black);
            handle.DrawCircle(center, 5 * UIScale, color);
            if (selected)
                handle.DrawCircle(center, 10 * UIScale, color, false);
        }

        Pin(Beacon, Color.FromHex("#74E692"));
        Pin(path[0], Color.FromHex("#73DBFF"));
        Pin(ArchiveRoute[^1], _assault ? Color.White : Route, !_assault);
        Pin(HiveRoute[^1], _assault ? Route : Color.FromHex("#FF8D82"), _assault);
    }
}
