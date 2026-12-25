using System.Linq;
using Content.Shared._RMCPvE;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;
using Robust.Shared.Maths;

namespace Content.Client._RMCPvE;

public sealed class PveTerminalBui(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    private DefaultWindow? _window;
    private PvePanel? _panel;
    private string? _category;
    private readonly BoxContainer _tabs = new() { SeparationOverride = 4, Visible = false };
    private readonly BoxContainer _choices = Column();
    private readonly Label _briefing = new() { FontColorOverride = Color.FromHex("#9be1dc") };
    private readonly Label _result = new() { FontColorOverride = Color.FromHex("#ffd18d") };

    private static BoxContainer Column() => new()
    {
        Orientation = BoxContainer.LayoutOrientation.Vertical,
        SeparationOverride = 5,
        HorizontalExpand = true,
    };

    protected override void Open()
    {
        base.Open();
        _window = this.CreateWindow<DefaultWindow>();
        _window.MinSize = new(620, 480);
        var body = Column();
        _window.Contents.AddChild(body);
        body.AddChild(_briefing);
        body.AddChild(_tabs);
        var scroll = new ScrollContainer { VerticalExpand = true, HScrollEnabled = false };
        scroll.AddChild(_choices);
        body.AddChild(scroll);
        body.AddChild(_result);
        var refresh = new Button { Text = "Обновить" };
        refresh.OnPressed += _ => SendMessage(new PveSelect());
        body.AddChild(refresh);
        SendMessage(new PveSelect());
    }

    protected override void ReceiveMessage(BoundUserInterfaceMessage message)
    {
        if (message is not PvePanel panel || _window == null)
            return;

        var unchanged = _panel != null && _panel.Rows.Length == panel.Rows.Length &&
            _panel.Rows.Zip(panel.Rows).All(pair => pair.First.SequenceEqual(pair.Second));
        _panel = panel;
        _window.Title = $"WAYPOINT   /   {panel.Title}";
        _briefing.Text = panel.Briefing;
        _result.Text = panel.Result;
        if (!unchanged)
            Populate();
    }

    private void Populate()
    {
        _tabs.DisposeAllChildren();
        _choices.DisposeAllChildren();
        var categories = _panel!.Rows.Where(r => r.Length > 3).Select(r => r[5]).Distinct().ToArray();
        if (!categories.Contains(_category))
            _category = categories.FirstOrDefault();
        _tabs.Visible = categories.Length > 1;
        foreach (var category in categories)
        {
            var tab = new Button { Text = category, ToggleMode = true, Pressed = category == _category };
            tab.OnPressed += _ =>
            {
                _category = category;
                Populate();
            };
            _tabs.AddChild(tab);
        }

        foreach (var row in _panel.Rows)
        {
            var goods = row.Length > 3;
            if (goods && row[5] != _category)
                continue;

            var button = new Button { Text = goods ? row[4] == "0" ? "Взять" : $"Купить  ${row[4]}" : row[0], Disabled = row[1] == "" };
            button.OnPressed += _ => SendMessage(new PveSelect(row[1], row[2]));
            if (!goods)
            {
                _choices.AddChild(button);
                continue;
            }

            button.MinWidth = 130;
            var line = new BoxContainer { SeparationOverride = 8, HorizontalExpand = true };
            var icon = new EntityPrototypeView { SetSize = new(56, 48), Scale = new(1.5f, 1.5f) };
            icon.SetPrototype(row[3]);
            line.AddChild(icon);
            line.AddChild(new Label { Text = row[0], HorizontalExpand = true, ClipText = true });
            line.AddChild(button);
            _choices.AddChild(line);
        }
    }
}
