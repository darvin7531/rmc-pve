using Content.Shared._RMCPvE;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;
using Robust.Shared.Maths;

namespace Content.Client._RMCPvE;

public sealed class PveTerminalBui(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    private DefaultWindow? _window;
    private readonly BoxContainer _choices = Column();
    private readonly Label _briefing = new() { FontColorOverride = Color.FromHex("#9be1dc") };
    private readonly Label _result = new() { FontColorOverride = Color.FromHex("#ffd18d") };

    private static BoxContainer Column() => new()
    {
        Orientation = BoxContainer.LayoutOrientation.Vertical,
        SeparationOverride = 5,
    };

    protected override void Open()
    {
        base.Open();
        _window = this.CreateWindow<DefaultWindow>();
        _window.MinSize = new(490, 420);
        var body = Column();
        _window.Contents.AddChild(body);
        body.AddChild(_briefing);
        var scroll = new ScrollContainer { VerticalExpand = true };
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

        _window.Title = $"WAYPOINT   /   {panel.Title}";
        _briefing.Text = panel.Briefing;
        _result.Text = panel.Result;
        _choices.DisposeAllChildren();
        foreach (var row in panel.Rows)
        {
            var button = new Button { Text = row[0], Disabled = row[1] == "" };
            button.OnPressed += _ => SendMessage(new PveSelect(row[1], row[2]));
            _choices.AddChild(button);
        }
    }
}
