using System.Linq;
using Content.Client.Stylesheets;
using Content.Client.Resources;
using Robust.Client.ResourceManagement;
using Content.Shared._RMCPvE;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;
using Robust.Shared.Maths;
using Robust.Shared.Timing;

namespace Content.Client._RMCPvE;

public sealed class PveTerminalBui(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    private PveTerminalWindow? _window;

    protected override void Open()
    {
        if (IsOpened)
            return;
        base.Open();
        _window = this.CreateWindow<PveTerminalWindow>();
        _window.OnOrder += (action, value) => SendMessage(new PveSelect(action, value));
        RequestPanel();
    }

    // A predicted open can precede server admission. Retry only the initial read.
    private void RequestPanel()
    {
        if (!IsOpened || _window?.Loaded == true)
            return;
        SendMessage(new PveSelect());
        Timer.Spawn(500, RequestPanel);
    }

    protected override void ReceiveMessage(BoundUserInterfaceMessage message)
    {
        if (message is PvePanel panel)
            _window?.Display(panel, Owner);
    }
}

public sealed class PveTerminalWindow : DefaultWindow
{
    public event Action<string, string>? OnOrder;
    public bool Loaded => _panel != null;
    private PvePanel? _panel;
    private string _department = "Оружие";
    private readonly BoxContainer _kits = Column();
    private string? _category;
    private readonly BoxContainer _questCategories = new() { SeparationOverride = 4 };
    private readonly WrapContainer _quests = new() { SeparationOverride = 4, CrossSeparationOverride = 4 };
    private readonly ScrollContainer _details = new() { VerticalExpand = true, HScrollEnabled = false, ReserveScrollbarSpace = true };
    private readonly Label _risk = new();
    private readonly RichTextLabel _bonuses = new();
    private readonly BoxContainer _equipment = new() { SeparationOverride = 10 };
    private readonly BoxContainer _manifest = Column();
    private readonly Label _hands = new() { Visible = false, VerticalAlignment = VAlignment.Center };
    private readonly Button _accept = new() { MinHeight = 32, HorizontalExpand = true };
    private readonly RichTextLabel _objective = new();
    private readonly RichTextLabel _orders = new();
    private string? _preview;
    private readonly BoxContainer _body = Column();
    private readonly Label _heading = new();
    private readonly RichTextLabel _briefing = new();
    private readonly RichTextLabel _result = new() { Visible = false };
    private readonly BoxContainer _filters = new() { SeparationOverride = 6, Visible = false };
    private readonly LineEdit _search = new() { HorizontalExpand = true };
    private readonly Button _clear = new() { Text = "Сбросить", Visible = false };
    private readonly Button _available = new() { Text = "По бюджету", ToggleMode = true, Visible = false };
    private readonly BoxContainer _departments = new() { SeparationOverride = 4 };
    private readonly WrapContainer _tabs = new() { SeparationOverride = 4, CrossSeparationOverride = 4, Visible = false };
    private readonly Label _matches = new() { Visible = false, StyleClasses = { StyleNano.StyleClassLabelKeyText } };
    private readonly ScrollContainer _scroll = new()
    {
        VerticalExpand = true,
        HScrollEnabled = false,
        ReserveScrollbarSpace = true,
    };
    private readonly BoxContainer _choices = Column();
    private readonly BoxContainer _actions = Column();
    private readonly List<(string[] Row, string Name, string? Details, string SearchText, Control? Line)> _items = [];
    private int _firstItem;

    private static BoxContainer Column() => new()
    {
        Orientation = BoxContainer.LayoutOrientation.Vertical,
        SeparationOverride = 5,
        HorizontalExpand = true,
    };

    public PveTerminalWindow()
    {
        MinSize = new(450, 160);
        SetWidth = 570;
        MaxHeight = 440;
        AllowOffScreen = DirectionFlag.None;
        _heading.Text = "Получаем данные…";
        _body.AddChild(_heading);
        Contents.AddChild(_body);
    }

    private void BuildBriefing()
    {
        MinSize = new(800, 438);
        MaxHeight = 462;
        SetSize = new(820, 462);
        _body.AddChild(_questCategories);
        _body.AddChild(_quests);
        var chart = Column();
        chart.HorizontalExpand = false;
        chart.SetWidth = 398;
        var overview = new BoxContainer { SeparationOverride = 10 };
        overview.AddChild(new TextureRect
        {
            Texture = IoCManager.Resolve<IResourceCache>().GetTexture("/Textures/_RMCPvE/lv624-briefing.png"),
            Stretch = TextureRect.StretchMode.KeepAspectCentered,
            SetHeight = 112,
            SetWidth = 120,
        });
        _bonuses.HorizontalExpand = true;
        _bonuses.VerticalAlignment = VAlignment.Center;
        overview.AddChild(_bonuses);
        chart.AddChild(overview);
        var details = Column();
        details.SeparationOverride = 2;
        details.AddChild(_objective);
        details.AddChild(_risk);
        details.AddChild(_orders);
        _details.AddChild(details);
        chart.AddChild(_details);
        _accept.AddStyleClass(StyleNano.StyleClassButtonColorGreen);
        _accept.OnPressed += _ =>
        {
            if (_preview != null)
                OnOrder?.Invoke("contract", _preview);
        };
        chart.AddChild(_accept);

        var roster = Column();
        _heading.AddStyleClass(StyleNano.StyleClassLabelKeyText);
        _heading.FontColorOverride = Color.FromHex("#8ADDEB");
        roster.AddChild(_heading);
        roster.AddChild(_briefing);
        roster.AddChild(_equipment);
        _scroll.MinHeight = 38;
        _scroll.AddChild(_choices);
        roster.AddChild(_scroll);
        roster.AddChild(_result);
        roster.AddChild(_actions);
        _body.AddChild(new BoxContainer
        {
            VerticalExpand = true,
            SeparationOverride = 14,
            Children = { chart, roster },
        });
    }

    private void ShowOffers(PvePanel panel)
    {
        _questCategories.RemoveAllChildren();
        if (panel.Offers.Length == 0)
        {
            _quests.RemoveAllChildren();
            _preview = null;
            _details.Visible = _bonuses.Visible = _accept.Visible = false;
            return;
        }

        _details.Visible = _accept.Visible = true;
        PveQuestOffer Initial(IEnumerable<PveQuestOffer> offers) =>
            offers.FirstOrDefault(q => q.Id == panel.Contract) ??
            offers.FirstOrDefault(q => q.Locked == null) ?? offers.First();

        var group = new ButtonGroup();
        var selected = panel.Offers.FirstOrDefault(q => q.Id == _preview) ?? Initial(panel.Offers);
        foreach (var category in panel.Offers.GroupBy(q => q.Category))
        {
            var tab = new Button
            {
                Text = category.Key,
                Group = group,
                Pressed = category.Key == selected.Category,
                HorizontalExpand = true,
            };
            tab.OnPressed += _ => ShowCategory(category, Initial(category));
            _questCategories.AddChild(tab);
            if (selected.Category == category.Key)
                ShowCategory(category, selected);
        }
    }

    private void ShowCategory(IEnumerable<PveQuestOffer> offers, PveQuestOffer selected)
    {
        _quests.RemoveAllChildren();
        var group = new ButtonGroup();
        foreach (var offer in offers)
        {
            var button = new Button
            {
                Text = $"{offer.Name}   ·   ${offer.Reward}",
                Group = group,
                Pressed = offer == selected,
                HorizontalExpand = true,
                ToolTip = offer.Locked ?? offer.Title,
            };
            button.OnPressed += _ => Preview(offer);
            _quests.AddChild(button);
        }
        Preview(selected);
    }

    private void Preview(PveQuestOffer offer)
    {
        if (_preview != offer.Id)
            _details.SetScrollValue(default);
        _preview = offer.Id;
        _objective.SetMessage(offer.Title, Color.FromHex("#FFCA68"));
        _risk.Text = $"Риск: {offer.Risk}   ·   Ваша выплата: ${offer.Reward}";
        _orders.SetMessage(offer.Briefing);
        _bonuses.Visible = offer.Bonuses.Length > 0;
        _bonuses.SetMessage($"Доплаты при успехе\n{offer.Bonuses}", Color.FromHex("#92E0AB"));
        var active = _panel!.Contract == offer.Id;
        _accept.Disabled = offer.Locked != null || active || !_panel.CanPlan;
        _accept.Text = offer.Locked ?? (active ? "Задание принято" : !_panel.CanPlan ? "Выбирает лидер отряда" :
            $"Принять: {offer.Name}");
        _accept.ToolTip = offer.Locked ?? (!active && _panel.Contract != null && _panel.CanPlan
            ? "Смена задания сбросит готовность всего отряда" : null);
    }

    private void BuildArmory(PvePanel panel, EntityUid? trader)
    {
        MinSize = new(760, 440);
        MaxHeight = 460;
        SetSize = new(800, 460);

        var counter = new BoxContainer { Margin = new Thickness(10, 4), SeparationOverride = 12 };
        if (trader is { } uid)
        {
            var portrait = new SpriteView
            {
                OverrideDirection = Direction.South,
                SetSize = new(60, 60),
                Scale = new(2, 2),
                Stretch = SpriteView.StretchMode.Fill,
            };
            portrait.SetEntity(uid);
            counter.AddChild(portrait);
        }
        var vendor = Column();
        vendor.VerticalAlignment = VAlignment.Center;
        vendor.SeparationOverride = 1;
        vendor.AddChild(new Label
        {
            Text = panel.Title,
            StyleClasses = { StyleBase.StyleClassLabelHeading },
            FontColorOverride = Color.FromHex("#FFCD83"),
        });
        vendor.AddChild(new Label { Text = Loc.GetString("rmc-pve-armory-sell-hint") });
        counter.AddChild(vendor);
        var wallet = Column();
        wallet.HorizontalExpand = false;
        wallet.VerticalAlignment = VAlignment.Center;
        wallet.SeparationOverride = 1;
        _heading.AddStyleClass(StyleNano.StyleClassLabelKeyText);
        _heading.FontColorOverride = Color.FromHex("#FFCD83");
        wallet.AddChild(_heading);
        wallet.AddChild(_hands);
        counter.AddChild(wallet);
        _body.AddChild(new PanelContainer
        {
            PanelOverride = new StyleBoxFlat
            {
                BackgroundColor = Color.FromHex("#292B25"),
                BorderColor = Color.FromHex("#D29D57"),
                BorderThickness = new Thickness(4, 0, 0, 0),
            },
            Children = { counter },
        });

        var group = new ButtonGroup();
        foreach (var department in new[] { "Оружие", "Боеприпасы", "Обвесы", "Снаряжение", "Комплекты" })
        {
            var tab = new Button
            {
                Text = department,
                Group = group,
                Pressed = department == _department,
                HorizontalExpand = true,
                MinHeight = 34,
            };
            tab.Label.AddStyleClass(StyleNano.StyleClassLabelKeyText);
            tab.OnPressed += _ =>
            {
                _department = department;
                ShowCategories();
                FilterItems();
            };
            _departments.AddChild(tab);
        }
    }

    private void BuildLayout(PvePanel panel, EntityUid? trader)
    {
        _heading.Orphan();
        if (panel.Service == PveService.Ops)
        {
            BuildBriefing();
            return;
        }
        if (panel.Service == PveService.Med)
        {
            SetWidth = Math.Clamp((Parent?.Width ?? 710f) - 20, 450, 690);
            MaxHeight = Math.Clamp((Parent?.Height ?? 460f) - 20, 320, 540);
        }
        var locker = panel.Service == PveService.Locker;
        var shop = panel.Service is PveService.Arms or PveService.Food or PveService.Med;
        _briefing.HorizontalExpand = true;
        if (panel.Service is PveService.Liaison or PveService.Dispatcher)
        {
            SetWidth = 640;
            SetHeight = 420;
            var dialogue = Column();
            dialogue.AddChild(_result);
            dialogue.AddChild(Summary(panel.Service, false));
            dialogue.AddChild(_actions);
            _scroll.ReturnMeasure = true;
            _scroll.AddChild(dialogue);
            _body.AddChild(_scroll);
            return;
        }
        if (panel.Service == PveService.Arms)
            BuildArmory(panel, trader);
        else
            _body.AddChild(Summary(panel.Service, shop));
        if (panel.Service is PveService.Launch or PveService.Return)
            _body.AddChild(_manifest);
        if (shop || locker)
        {
            _search.PlaceHolder = shop ? Loc.GetString("rmc-pve-armory-search") : "Найти в шкафу";
            _search.ToolTip = Loc.GetString("rmc-pve-armory-search-hint");
            _search.OnTextChanged += _ => FilterItems();
            _available.ToolTip = "Скрыть товары, на которые не хватает наличных";
            _available.OnToggled += _ => FilterItems();
            _clear.OnPressed += _ =>
            {
                _available.Pressed = false;
                _search.SetText("", invokeEvent: false);
                FilterItems();
                _search.GrabKeyboardFocus();
            };
            _filters.AddChild(_search);
            if (panel.Service == PveService.Arms)
                _filters.AddChild(_matches);
            _filters.AddChild(_clear);
            _filters.AddChild(_available);
            _body.AddChild(_filters);
            if (panel.Service == PveService.Arms)
                _body.AddChild(_departments);
            _body.AddChild(_tabs);
            if (panel.Service != PveService.Arms)
                _body.AddChild(_matches);
        }
        _scroll.AddChild(_choices);
        _body.AddChild(_scroll);
        _body.AddChild(_result);
        _body.AddChild(_actions);
    }

    private PanelContainer Summary(PveService service, bool shop)
    {
        var accent = service switch
        {
            PveService.Med => "#85E7BE",
            PveService.Food => "#F1B493",
            _ => "#8ADDEB",
        };
        _heading.FontColorOverride = Color.FromHex(accent);
        _heading.AddStyleClass(StyleNano.StyleClassLabelKeyText);
        BoxContainer summary = shop ? new BoxContainer { SeparationOverride = 14 } : Column();
        summary.Margin = new Thickness(10, 6);
        summary.AddChild(_heading);
        if (shop)
            summary.AddChild(_hands);
        else
            summary.AddChild(_briefing);
        return new PanelContainer
        {
            PanelOverride = new StyleBoxFlat
            {
                BackgroundColor = Color.FromHex("#182631"),
                BorderColor = Color.FromHex(accent),
                BorderThickness = new Thickness(3, 0, 0, 0),
            },
            Children = { summary },
        };
    }

    public void Display(PvePanel panel, EntityUid? trader = null)
    {
        var first = !Loaded;
        if (first)
        {
            BuildLayout(panel, trader);
            Title = panel.Service == PveService.Arms ? Loc.GetString("rmc-pve-armory-title") : $"WAYPOINT   /   {panel.Title}";
        }
        if (_panel?.Heading != panel.Heading)
            _heading.Text = panel.Heading;
        if (_panel?.Briefing != panel.Briefing)
        {
            _briefing.SetMessage(panel.Briefing, Color.FromHex("#D4E1EA"));
            _hands.Text = panel.Briefing;
            _hands.Visible = true;
            _hands.FontColorOverride = Color.FromHex(panel.Rows.Any(r => r[1] == "full") ? "#FFD18D" : "#A4DEC9");
        }
        if (panel.Result.Length > 0)
        {
            _result.SetMessage(panel.Result, Color.FromHex("#FFD18D"));
            _result.Visible = true;
        }
        var contractChanged = _panel?.Contract != panel.Contract;
        var planChanged = _panel == null || contractChanged || _panel.CanPlan != panel.CanPlan ||
            !_panel.Offers.SequenceEqual(panel.Offers);
        var unchanged = _panel != null && _panel.Balance == panel.Balance && _panel.Rows.Length == panel.Rows.Length &&
            _panel.Rows.Zip(panel.Rows).All(pair => pair.First.SequenceEqual(pair.Second));
        _panel = panel;
        if (panel.Service == PveService.Ops && planChanged)
        {
            if (contractChanged)
                _preview = null;
            _result.Visible = false;
            ShowOffers(panel);
        }
        if (unchanged)
            return;

        if (panel.Service == PveService.Locker)
            SetHeight = panel.Rows.Length == 1 ? 190 : Math.Min(420, 228 + 55 * (panel.Rows.Length - 1));
        else if (first && panel.Service is PveService.Food or PveService.Med)
        {
            MinHeight = 320;
            SetHeight = panel.Rows.Length <= 2 ? 320 : MaxHeight;
        }
        else if (panel.Service is PveService.Launch or PveService.Return)
            SetHeight = Math.Min(438, 215 + 40 * panel.Rows.Length);

        Populate(panel.Rows);
        if (first || Parent != null && Position.Y + SetSize.Y > Parent.Height)
        {
            Measure(new System.Numerics.Vector2(float.PositiveInfinity));
            RecenterWindow(new(0.5f, 0.5f));
        }
    }

    private Button Order(string[] row, string text)
    {
        var button = new Button { Text = text, Disabled = row[1] is "" or "invited" or "ineligible" or "full", MinHeight = 32 };
        button.OnPressed += _ =>
        {
            _result.Visible = false;
            OnOrder?.Invoke(row[1], row[2]);
        };
        return button;
    }

    private void Populate(string[][] rows)
    {
        _choices.RemoveAllChildren();
        _actions.RemoveAllChildren();
        _items.Clear();
        _equipment.RemoveAllChildren();
        foreach (var row in rows.Where(r => r[1] == "gear"))
        {
            var item = Column();
            item.SeparationOverride = 0;
            item.AddChild(new Label { Text = row[0], FontColorOverride = Color.FromHex("#AEC4D4") });
            item.AddChild(Status(row[2].Length == 0 ? "Нет" : row[2], row[2].Length != 0));
            _equipment.AddChild(item);
        }
        _manifest.RemoveAllChildren();
        var objectives = rows.Where(r => r[1] == "goal").ToArray();
        if (rows.FirstOrDefault(r => r[1] == "objective") is { } goal)
        {
            var paid = goal[2].Length != 0;
            var state = Status(objectives.Length == 1 ? objectives[0][0] : goal[0], paid);
            state.HorizontalExpand = true;
            _manifest.AddChild(new PanelContainer
            {
                StyleClasses = { StyleNano.StyleClassBackgroundBaseDark },
                Children =
                {
                    new BoxContainer
                    {
                        Margin = new Thickness(8, 6),
                        Children = { state, Status(paid ? goal[2] : "Без выплаты", paid) },
                    },
                },
            });
        }
        if (objectives.Length > 1)
        {
            foreach (var objective in objectives)
                _choices.AddChild(Status(objective[0], objective[2] == "done"));
        }
        var members = rows.Where(r => r[1] is "member" or "passenger").ToArray();
        var launch = _panel!.Service == PveService.Launch;
        var returning = _panel.Service == PveService.Return;
        if (members.Length > 0)
        {
            var ready = members.Count(r => r[2] is "ready" or "ready-away");
            if (launch || returning)
            {
                var aboard = members.Count(r => r[2] is "ready" or "waiting" or "aboard" or "stretcher" or "stasis");
                var counts = new BoxContainer { Margin = new Thickness(8, 2), SeparationOverride = 30 };
                if (launch)
                    counts.AddChild(Status($"Готовы {ready} из {members.Length}", ready == members.Length));
                var location = members.Any(r => r[2] is "stretcher" or "stasis") ? "На борту" : "В проходе";
                counts.AddChild(Status($"{location} {aboard} из {members.Length}", aboard == members.Length));
                _manifest.AddChild(counts);
            }
            else
                Section($"Отряд   ·   готовы {ready} из {members.Length}");
        }
        foreach (var row in members)
        {
            var status = new BoxContainer { SeparationOverride = 8 };
            if (!returning)
            {
                var ready = row[2] is "ready" or "ready-away";
                status.AddChild(Status(ready ? "Готов" : "Не готов", ready, 88));
            }
            if (launch || returning)
            {
                var aboard = row[2] is "ready" or "waiting" or "aboard" or "stretcher" or "stasis";
                var position = row[2] switch
                {
                    "stretcher" => Loc.GetString("pve-evac-stretcher"),
                    "stasis" => Loc.GetString("pve-evac-stasis"),
                    "buckled" => "Пристёгнут",
                    _ => aboard ? "В проходе" : "Вне прохода",
                };
                status.AddChild(Status(position, aboard, 118));
            }
            _choices.AddChild(Line(row[0], status, actionWidth: launch ? 214 : returning ? 118 : 88));
        }
        foreach (var kind in new[] { "join", "invite" })
        {
            var people = rows.Where(r => r[1] == kind || kind == "invite" && r[1] is "invited" or "ineligible").ToArray();
            if (people.Length == 0)
                continue;
            Section(kind == "join" ? "Приглашения в отряд" : "Бойцы на базе");
            foreach (var row in people)
            {
                var caption = row[1] switch
                {
                    "join" => "Вступить",
                    "invite" => "Пригласить",
                    "ineligible" => "Недоступно",
                    _ => "Отправлено",
                };
                _choices.AddChild(Line(row[0], Order(row, caption)));
            }
        }

        var main = new BoxContainer { SeparationOverride = 6 };
        foreach (var row in rows.Where(r => r.Length == 3 && r[1] is not ("member" or "passenger" or "objective" or "goal" or "gear" or "invite" or "join" or "invited" or "ineligible")))
        {
            if (row[1] is "kit-item" or "confirm" or "kit-role" or "kit-complete")
                continue;
            if (row[1] == "recovery")
            {
                _choices.AddChild(Status(row[0], true));
                continue;
            }
            if (row[1] == "lead")
            {
                var lead = new RichTextLabel { HorizontalExpand = true, Margin = new Thickness(8, 5) };
                lead.SetMessage(row[0], Color.FromHex("#D4E1EA"));
                _actions.AddChild(lead);
                continue;
            }
            var button = Order(row, row[0]);
            button.HorizontalExpand = true;
            if (row[1] is "contract" or "launch" or "flight" or "ready" or "put" or "heal" or "submit" or "job")
                button.AddStyleClass(StyleNano.StyleClassButtonColorGreen);
            if (row[1] == "insure")
                button.ToolTip = Loc.GetString("pve-cover-terms");
            if (row[1] == "sell")
            {
                button.Label.Visible = false;
                var caption = new RichTextLabel { HorizontalExpand = true, MouseFilter = MouseFilterMode.Ignore };
                caption.SetMessage(row[0], Color.FromHex("#FFCD83"));
                button.AddChild(caption);
                button.ToolTip = Loc.GetString("rmc-pve-armory-sell");
            }
            if (row[1] is "ready" or "unready" or "leave")
                main.AddChild(button);
            else
                _actions.AddChild(button);
        }
        if (main.ChildCount > 0)
            _actions.AddChild(main);

        if (_panel.Service is PveService.Liaison or PveService.Dispatcher)
        {
            _scroll.SetScrollValue(default);
            return;
        }
        if (rows.Any(r => r.Length == 6))
            ShowCategories();
        if (_panel.Service == PveService.Arms)
            ShowKits(rows);
        var entries = rows.Where(r => r.Length >= 4);
        if (_panel.Service == PveService.Locker)
            entries = entries.OrderBy(r => r[0]);
        _firstItem = _choices.ChildCount;
        foreach (var row in entries)
        {
            var name = row.Length == 6 ? Loc.GetString($"pve-stock-{row[3]}") :
                Loc.TryGetString($"pve-stock-{row[3]}", out var translated) ? translated : row[0];
            var details = row.Length == 6 ? Loc.GetString($"pve-stock-{row[3]}.details") : null;
            _items.Add((row, name, details, details == null ? name : $"{name} {details}", null));
        }
        _available.Visible = rows.Any(r => r.Length == 6 && r[4] != "0");
        _scroll.Visible = _choices.ChildCount > 0 || _items.Count > 0;
        _actions.Visible = _actions.ChildCount > 0;
        FilterItems(resetScroll: false);
    }

    private Control ItemLine(string[] row, string name, string? details)
    {
        var caption = row.Length == 4 ? "Забрать" : row[4] == "0" ? "Взять" : $"Купить  ${row[4]}";
        var button = Order(row, caption);
        if (_panel!.Service == PveService.Arms && !button.Disabled && row[4] != "0")
            button.AddStyleClass(StyleNano.StyleClassButtonColorGreen);
        button.ToolTip = row.Length == 4 ? "Освободите активную руку" :
            row[1] == "full" ? "Освободите руку" : button.Disabled ? "Недостаточно наличных" :
            row[4] == "0" ? Loc.GetString("rmc-pve-armory-free") : "Нужна свободная рука";
        Control offer = button;
        if (row.Length == 6 && row[1] == "")
        {
            var price = int.Parse(row[4]);
            var stack = Column();
            stack.SeparationOverride = 0;
            stack.AddChild(button);
            stack.AddChild(Status($"Не хватает ${price - _panel!.Balance}", false));
            offer = stack;
        }
        return Line(name, offer, row[3], row.Length == 6 ? 158 : 134, details);
    }

    private void ShowKits(string[][] rows)
    {
        _kits.RemoveAllChildren();
        _choices.AddChild(_kits);
        if (rows.FirstOrDefault(r => r[1] is "confirm" or "kit-complete") is { } quote)
        {
            var complete = quote[1] == "kit-complete";
            _kits.AddChild(Status(complete ? quote[0] : "Состав сборки · выдадим только недостающее", true));
            foreach (var row in rows.Where(r => r[1] == "kit-item"))
                _kits.AddChild(Line(Loc.GetString($"pve-stock-{row[0]}"), Status(row[2], true), row[0], 166));
            var footer = new BoxContainer { SeparationOverride = 8 };
            if (!complete)
            {
                var confirm = Order(quote, quote[0]);
                confirm.AddStyleClass(StyleNano.StyleClassButtonColorGreen);
                footer.AddChild(confirm);
            }
            footer.AddChild(Order(["", "cancel-kit", ""], complete ? "Назад" : "Отмена"));
            _kits.AddChild(footer);
            _scroll.SetScrollValue(default);
            return;
        }

        var starter = Order(["", "starter", ""], "Взять бесплатно");
        starter.AddStyleClass(StyleNano.StyleClassButtonColorGreen);
        _kits.AddChild(Line("Стартовый комплект", starter, "RMCWeaponRifleM54CStripped", 176,
            "Форма, средняя M3, шлем M10, пояс M276, фонарь, Alpha, M54C и три запасных магазина. Надетое останется на месте."));
        var role = rows.FirstOrDefault(r => r[1] == "kit-role")?[0];
        _kits.AddChild(Status($"Мои сборки · {role}", true));
        var hint = new RichTextLabel { HorizontalExpand = true };
        hint.SetMessage("В список войдут товары Седого на вас, в руках и сумках. Штатное содержимое входит в цену. Дополнительные обвесы выдаются отдельно. Патроны и топливо не пополняются.");
        _kits.AddChild(hint);
        foreach (var number in new[] { "1", "2", "3" })
        {
            var save = Order(["", "save-kit", number], "Сохранить текущее");
            save.ToolTip = "Заменить список для этого класса и специализации";
            var preview = Order(["", "loadout", number], "Состав и цена");
            preview.HorizontalExpand = true;
            _kits.AddChild(new BoxContainer
            {
                SeparationOverride = 8,
                Children = { Status($"Сборка {number}", true, 110), save, preview },
            });
        }
    }

    private void ShowCategories()
    {
        var prefix = _panel!.Service == PveService.Arms ? $"{_department}/" : "";
        var categories = _panel.Rows.Where(r => r.Length == 6 && r[5].StartsWith(prefix, StringComparison.Ordinal))
            .Select(r => r[5]).Distinct().ToArray();
        var selected = _category != null && categories.Contains(_category);
        if (selected && categories.SequenceEqual(_tabs.Children.OfType<Button>().Select(tab => prefix + tab.Text)))
            return;

        _tabs.RemoveAllChildren();
        if (!selected)
            _category = categories.FirstOrDefault();
        var group = new ButtonGroup();
        foreach (var category in categories)
        {
            var tab = new Button
            {
                Text = category[prefix.Length..],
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
    }

    private void Section(string title) => _choices.AddChild(new Label
    {
        Text = title,
        StyleClasses = { StyleNano.StyleClassLabelKeyText },
    });

    private void FilterItems(bool resetScroll = true)
    {
        if (resetScroll)
            _scroll.SetScrollValue(default);
        var query = _search.Text.Trim();
        var kits = _department == "Комплекты";
        _kits.Visible = kits;
        if (_panel?.Service == PveService.Arms)
            _actions.Visible = !kits && _actions.ChildCount > 0;
        _filters.Visible = !kits && _items.Count > 0;
        _clear.Visible = _search.Text.Length > 0 || _available.Pressed;
        _departments.Visible = query.Length == 0;
        _tabs.Visible = !kits && (_tabs.ChildCount > 1 || _departments.ChildCount > 0) && query.Length == 0;
        var count = 0;
        for (var i = 0; i < _items.Count; i++)
        {
            var (row, name, details, searchText, line) = _items[i];
            var visible = !kits && (!_available.Pressed || row[1].Length > 0) && (query.Length == 0
                ? row.Length == 4 || row[5] == _category
                : searchText.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                  row[0].Contains(query, StringComparison.OrdinalIgnoreCase) ||
                  row[3].Contains(query, StringComparison.OrdinalIgnoreCase) ||
                  row.Length == 6 && row[5].Contains(query, StringComparison.OrdinalIgnoreCase));
            // EntityPrototypeView spawns a client entity when it enters the UI tree, even when hidden.
            if (!visible)
            {
                if (line != null)
                {
                    line.Orphan();
                    _items[i] = (row, name, details, searchText, null);
                }
                continue;
            }
            if (line == null)
            {
                line = ItemLine(row, name, details);
                _items[i] = (row, name, details, searchText, line);
                _choices.AddChild(line);
                line.SetPositionInParent(_firstItem + count);
            }
            count++;
        }
        _matches.Visible = (_available.Pressed || query.Length > 0) && _items.Count > 0;
        _matches.Text = count > 0 ? $"Найдено: {count}" : _available.Pressed ? "Нет товаров по бюджету" : "Ничего не найдено";
    }

    private static Label Status(string text, bool ok, int? width = null)
    {
        var label = new Label
        {
            Text = text,
            FontColorOverride = Color.FromHex(ok ? "#92E0AB" : "#FFD18D"),
            VerticalAlignment = VAlignment.Center,
        };
        if (width is { } size)
            label.SetWidth = size;
        return label;
    }

    private static PanelContainer Line(string text, Control action, string? prototype = null, int actionWidth = 134, string? details = null)
    {
        action.SetWidth = actionWidth;
        action.HorizontalAlignment = Control.HAlignment.Right;
        action.VerticalAlignment = Control.VAlignment.Center;
        action.Margin = new Thickness(0, 3, 5, 3);
        var item = new BoxContainer { Margin = new Thickness(8, 3, actionWidth + 14, 3), SeparationOverride = 8 };
        if (!string.IsNullOrEmpty(prototype))
        {
            var size = prototype.StartsWith("RMCAttachment", StringComparison.Ordinal) ? 2f : 1.35f;
            var icon = new EntityPrototypeView { SetSize = new(54, 44), Scale = new(size, size) };
            icon.SetPrototype(prototype);
            item.AddChild(new PanelContainer
            {
                PanelOverride = new StyleBoxFlat { BackgroundColor = Color.FromHex("#354553") },
                RectClipContent = true,
                Children = { icon },
            });
        }
        var name = new RichTextLabel { HorizontalExpand = true, VerticalAlignment = Control.VAlignment.Center };
        if (details == null)
        {
            name.SetMessage(text);
            item.AddChild(name);
        }
        else
        {
            name.AddStyleClass(StyleNano.StyleClassLabelKeyText);
            name.SetMessage(text, Color.FromHex("#F4F7FA"));
            var description = new RichTextLabel { HorizontalExpand = true };
            description.SetMessage(details, Color.FromHex("#AEC4D4"));
            var info = Column();
            info.SeparationOverride = 0;
            info.AddChild(name);
            info.AddChild(description);
            item.AddChild(info);
        }
        return new PanelContainer
        {
            StyleClasses = { StyleNano.StyleClassBackgroundBaseDark },
            MinHeight = 34,
            Children = { item, action },
        };
    }
}
