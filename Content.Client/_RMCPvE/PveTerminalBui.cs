using System.Linq;
using Content.Client.Stylesheets;
using Content.Shared._RMCPvE;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;
using Robust.Shared.Maths;
using Robust.Shared.Timing;

namespace Content.Client._RMCPvE;

public sealed class PveTerminalWindow : DefaultWindow
{
    public PveTerminalWindow()
    {
        MinSize = new(440, 150);
        SetWidth = 560;
        MaxHeight = 440;
        AllowOffScreen = DirectionFlag.None;
    }
}

public sealed class PveTerminalBui(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    private DefaultWindow? _window;
    private PvePanel? _panel;
    private string? _category;
    private readonly WrapContainer _tabs = new() { SeparationOverride = 4, CrossSeparationOverride = 4, Visible = false };
    private readonly BoxContainer _filters = new() { SeparationOverride = 6, Visible = false };
    private readonly LineEdit _search = new() { HorizontalExpand = true };
    private readonly Button _clear = new() { Text = "Сбросить", Visible = false };
    private readonly Button _put = new() { Text = "Положить из активной руки", Visible = false };
    private readonly ScrollContainer _scroll = new()
    {
        VerticalExpand = true,
        HScrollEnabled = false,
        ReturnMeasure = true,
        ReserveScrollbarSpace = true,
    };
    private readonly BoxContainer _choices = Column();
    private readonly List<(string[] Row, Control Line)> _items = [];
    private readonly RichTextLabel _briefing = new();
    private readonly RichTextLabel _result = new() { Visible = false };
    private readonly Label _matches = new() { Visible = false, StyleClasses = { StyleNano.StyleClassLabelKeyText } };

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
        _briefing.SetMessage("Получаем данные…");
        _window.Contents.AddChild(_briefing);
        RequestPanel();
    }

    private void BuildLayout(DefaultWindow window, string[][] rows)
    {
        _briefing.Orphan();
        var body = Column();
        window.Contents.AddChild(body);
        _put.Visible = rows.Any(r => r[1] == "put");
        var shop = rows.Any(r => r.Length == 6);
        if (shop || _put.Visible)
        {
            body.AddChild(_briefing);
            if (shop)
            {
                window.MinHeight = 310;
                window.SetHeight = 420;
                _briefing.AddStyleClass(StyleNano.StyleClassLabelKeyText);
            }
            else
            {
                _put.OnPressed += _ => Select("put");
                body.AddChild(_put);
            }

            _search.PlaceHolder = shop ? "Поиск по всем категориям" : "Найти в шкафу";
            _search.OnTextChanged += _ => FilterItems();
            _clear.OnPressed += _ => _search.SetText("", invokeEvent: true);
            _filters.AddChild(_search);
            _filters.AddChild(_clear);
            body.AddChild(_filters);
            body.AddChild(_tabs);
            body.AddChild(_matches);
            _scroll.AddChild(_choices);
        }
        else
        {
            // Scroll the squad roster with its actions so long names cannot push buttons out of reach.
            var mission = Column();
            mission.AddChild(_briefing);
            mission.AddChild(_choices);
            _scroll.AddChild(mission);
        }
        body.AddChild(_result);
        body.AddChild(_scroll);
    }

    // A predicted open can precede the server accepting this actor. Retry only until the first reply.
    private void RequestPanel()
    {
        if (!IsOpened || _panel != null)
            return;
        SendMessage(new PveSelect());
        Timer.Spawn(500, RequestPanel);
    }

    private void Select(string action, string value = "")
    {
        _result.Visible = false;
        SendMessage(new PveSelect(action, value));
    }

    protected override void ReceiveMessage(BoundUserInterfaceMessage message)
    {
        if (message is not PvePanel panel || _window == null)
            return;

        if (_panel == null)
            BuildLayout(_window, panel.Rows);

        var unchanged = _panel != null && _panel.Rows.Length == panel.Rows.Length &&
            _panel.Rows.Zip(panel.Rows).All(pair => pair.First.SequenceEqual(pair.Second));
        _window.Title = $"WAYPOINT   /   {panel.Title}";
        if (_panel?.Briefing != panel.Briefing)
        {
            if (panel.Rows.Any(r => r.Length == 6))
                _briefing.SetMessage($"{panel.Briefing}    ·    Для выдачи освободите руку");
            else
                _briefing.SetMessage(panel.Briefing, Color.FromHex("#9be1dc"));
        }
        _panel = panel;
        if (panel.Result.Length > 0)
        {
            _result.SetMessage(panel.Result, Color.FromHex("#ffd18d"));
            _result.Visible = true;
        }
        if (unchanged)
            return;

        if (_put.Visible)
            _window.MinHeight = panel.Rows.Length == 1 ? 160 : 260;
        Populate(panel.Rows);
    }

    private void Populate(string[][] rows)
    {
        _tabs.RemoveAllChildren();
        _choices.RemoveAllChildren();
        _items.Clear();
        var categories = rows.Where(r => r.Length == 6).Select(r => r[5]).Distinct().ToArray();
        if (!categories.Contains(_category))
            _category = categories.FirstOrDefault();
        var group = new ButtonGroup();
        foreach (var category in categories)
        {
            var tab = new Button
            {
                Text = category,
                Group = group,
                Pressed = category == _category,
                HorizontalExpand = true,
            };
            tab.OnPressed += _ =>
            {
                _category = category;
                FilterItems();
            };
            _tabs.AddChild(tab);
        }

        var entries = _put.Visible
            ? rows.Where(r => r[1] == "take").OrderBy(r => r[0])
            : rows.OrderBy(r => r[1] switch { "contract" or "join" => 0, "leave" => 2, _ => 1 });
        foreach (var row in entries)
        {
            var button = new Button { Disabled = row[1] == "", MinHeight = 32 };
            button.OnPressed += _ => Select(row[1], row[2]);
            if (row.Length == 3)
            {
                button.Text = row[0];
                if (row[1] is "contract" or "invite" or "join" or "sell")
                {
                    var caption = new RichTextLabel { HorizontalAlignment = Control.HAlignment.Center };
                    caption.SetMessage(row[0]);
                    button.Label.Visible = false;
                    button.AddChild(caption);
                }
                if (row[1] is "contract" or "join" or "launch" or "flight" or "ready")
                    button.AddStyleClass(StyleNano.StyleClassButtonColorGreen);
                _choices.AddChild(button);
                continue;
            }

            var line = ItemLine(row, button);
            _items.Add((row, line));
            _choices.AddChild(line);
        }
        FilterItems(resetScroll: false);
    }

    private void FilterItems(bool resetScroll = true)
    {
        if (resetScroll)
            _scroll.SetScrollValue(default);
        var query = _search.Text.Trim();
        _filters.Visible = _items.Count > 0 || _search.Text.Length > 0;
        _clear.Visible = _search.Text.Length > 0;
        _tabs.Visible = _tabs.ChildCount > 1 && query.Length == 0;
        var count = 0;
        foreach (var (row, line) in _items)
        {
            line.Visible = query.Length == 0
                ? row.Length == 4 || row[5] == _category
                : row[0].Contains(query, StringComparison.OrdinalIgnoreCase) ||
                  row.Length == 6 && row[5].Contains(query, StringComparison.OrdinalIgnoreCase);
            if (line.Visible)
                count++;
        }
        _matches.Visible = query.Length > 0 && _items.Count > 0;
        _matches.Text = count == 0 ? "Ничего не найдено" : $"Найдено: {count}";
    }

    private static PanelContainer ItemLine(string[] row, Button button)
    {
        const int actionWidth = 128;
        button.Text = row.Length == 4 ? "Забрать" : row[4] == "0" ? "Взять" : $"Купить  ${row[4]}";
        button.SetWidth = actionWidth;
        button.HorizontalAlignment = Control.HAlignment.Right;
        button.VerticalAlignment = Control.VAlignment.Center;
        button.ToolTip = row.Length == 4 ? "Освободите активную руку" :
            button.Disabled ? "Недостаточно наличных" : "Нужна свободная рука";

        // Reserve the action width before measuring the wrapped name.
        var item = new BoxContainer { Margin = new Thickness(0, 0, actionWidth + 8, 0), SeparationOverride = 8 };
        if (row[3].Length > 0)
        {
            var icon = new EntityPrototypeView { SetSize = new(52, 44), Scale = new(1.35f, 1.35f) };
            icon.SetPrototype(row[3]);
            item.AddChild(icon);
        }
        var name = new RichTextLabel { HorizontalExpand = true };
        name.SetMessage(row[0]);
        item.AddChild(name);
        return new PanelContainer
        {
            StyleClasses = { StyleNano.StyleClassBackgroundBaseDark },
            MinHeight = 44,
            Children = { item, button },
        };
    }
}