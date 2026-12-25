using System.Linq;
using Robust.Shared.Timing;
using Content.Shared._RMCPvE;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;
using Robust.Shared.Maths;

namespace Content.Client._RMCPvE;

public sealed class PveTerminalWindow : DefaultWindow
{
    public PveTerminalWindow()
    {
        MinSize = new(560, 380);
        SetSize = new(600, 440);
    }
}

public sealed class PveTerminalBui(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    private DefaultWindow? _window;
    private PvePanel? _panel;
    private string? _category;
    private readonly BoxContainer _tabs = new() { SeparationOverride = 4, Visible = false };
    private readonly LineEdit _search = new() { PlaceHolder = "Найти в шкафу", Visible = false };
    private readonly Button _put = new() { Text = "Положить из активной руки", Visible = false };
    private readonly ScrollContainer _scroll = new() { VerticalExpand = true, HScrollEnabled = false };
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
        if (IsOpened)
            return;
        base.Open();
        _window = this.CreateWindow<PveTerminalWindow>();
        _briefing.Text = "Получаем данные…";
        var body = Column();
        _window.Contents.AddChild(body);
        body.AddChild(_briefing);
        body.AddChild(_tabs);
        _search.OnTextChanged += _ => Populate();
        body.AddChild(_search);
        _scroll.AddChild(_choices);
        body.AddChild(_scroll);
        _put.OnPressed += _ => SendMessage(new PveSelect("put"));
        body.AddChild(_put);
        body.AddChild(_result);
        RequestPanel();
    }

    // A predicted open can precede the server accepting this actor. Retry only until the first reply.
    private void RequestPanel()
    {
        if (!IsOpened || _panel != null)
            return;
        SendMessage(new PveSelect());
        Timer.Spawn(500, RequestPanel);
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
        if (panel.Result.Length > 0)
            _result.Text = panel.Result;
        if (!unchanged)
            Populate();
    }

    private void Populate()
    {
        _tabs.DisposeAllChildren();
        _choices.DisposeAllChildren();
        var rows = _panel!.Rows;
        _put.Visible = rows.Any(r => r[1] == "put");
        _search.Visible = _put.Visible && (rows.Length > 5 || _search.Text.Length > 0);
        var categories = rows.Where(r => r.Length == 6).Select(r => r[5]).Distinct().ToArray();
        if (!categories.Contains(_category))
            _category = categories.FirstOrDefault();
        _tabs.Visible = categories.Length > 1;
        foreach (var category in categories)
        {
            var tab = new Button { Text = category, ToggleMode = true, Pressed = category == _category };
            tab.OnPressed += _ =>
            {
                _category = category;
                _scroll.SetScrollValue(default);
                Populate();
            };
            _tabs.AddChild(tab);
        }

        var items = _put.Visible ? rows.Where(r => r[1] == "take" &&
            r[0].Contains(_search.Text.Trim(), StringComparison.OrdinalIgnoreCase)).OrderBy(r => r[0]).ToArray() : rows;
        if (_put.Visible && items.Length == 0 && rows.Length > 1)
            _choices.AddChild(new Label { Text = "Ничего не найдено" });
        foreach (var row in items)
        {
            var goods = row.Length == 6;
            if (goods && row[5] != _category)
                continue;

            var button = new Button { Disabled = row[1] == "" };
            button.OnPressed += _ => SendMessage(new PveSelect(row[1], row[2]));
            if (row.Length == 3)
            {
                button.Text = row[0];
                _choices.AddChild(button);
                continue;
            }

            button.Text = !goods ? "Забрать" : row[4] == "0" ? "Взять" : $"Купить  ${row[4]}";
            button.MinWidth = 120;
            var line = new BoxContainer { SeparationOverride = 8, HorizontalExpand = true };
            if (row[3].Length > 0)
            {
                var icon = new EntityPrototypeView { SetSize = new(52, 44), Scale = new(1.35f, 1.35f) };
                icon.SetPrototype(row[3]);
                line.AddChild(icon);
            }
            line.AddChild(new Label { Text = row[0], ToolTip = row[0], HorizontalExpand = true, ClipText = true });
            line.AddChild(button);
            _choices.AddChild(line);
        }
    }
}
