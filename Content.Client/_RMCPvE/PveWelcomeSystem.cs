using Content.Client.UserInterface.Screens;
using Content.Shared._RMC14.ParaDrop;
using Content.Shared._RMCPvE;
using Content.Shared.GameTicking;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Maths;

namespace Content.Client._RMCPvE;

public sealed partial class PveWelcomeSystem : EntitySystem
{
    [Dependency] private readonly IPlayerManager _players = default!;
    [Dependency] private readonly IUserInterfaceManager _ui = default!;

    private NetEntity? _marine;
    private PveWelcome? _welcome;

    public override void Initialize()
    {
        SubscribeNetworkEvent<PveWelcomeEvent>(ev => _marine = ev.Marine);
        SubscribeNetworkEvent<RoundRestartCleanupEvent>(_ => Clear());
    }

    public override void Update(float frameTime)
    {
        if (_marine is not { } target)
            return;

        // The spawn event can arrive before the character and the game HUD.
        if (_ui.ActiveScreen is not InGameScreen screen || _players.LocalEntity is not { } marine ||
            !TryComp(marine, out PveClassComponent? role) || GetNetEntity(marine) != target ||
            !HasComp<PveHubMapComponent>(Transform(marine).MapUid) || HasComp<SkyFallingComponent>(marine))
        {
            if (_welcome != null)
                Clear();
            return;
        }

        if (_welcome?.Parent == screen)
            return;

        _welcome ??= new PveWelcome(role.Training);
        _welcome.Orphan();
        screen.AddChild(_welcome);
        LayoutContainer.SetPosition(_welcome, new(82, 84));
    }

    private void Clear()
    {
        _welcome?.Orphan();
        _welcome = null;
        _marine = null;
    }

    public override void Shutdown()
    {
        Clear();
        base.Shutdown();
    }
}

public sealed class PveWelcome : BoxContainer
{
    public PveWelcome(PveTraining training)
    {
        Orientation = LayoutOrientation.Vertical;
        SeparationOverride = 0;
        MouseFilter = MouseFilterMode.Ignore;
        var toggle = new Button { Text = Loc.GetString("rmc-pve-welcome-collapse") };
        var route = new BoxContainer
        {
            Orientation = LayoutOrientation.Vertical,
            MouseFilter = MouseFilterMode.Ignore,
            Margin = new Thickness(10, 6),
            SeparationOverride = 2,
            Children =
            {
                new Label { Text = training.Name, FontColorOverride = Color.FromHex("#8FE2CB") },
                new Label { Text = Loc.GetString("rmc-pve-welcome-arms") },
                new Label { Text = Loc.GetString("rmc-pve-welcome-briefing") },
                new Label { Text = Loc.GetString("rmc-pve-welcome-alamo") },
            },
        };
        var panel = new PanelContainer
        {
            MouseFilter = MouseFilterMode.Ignore,
            PanelOverride = new StyleBoxFlat { BackgroundColor = Color.FromHex("#182631EE") },
            Children = { route },
        };
        toggle.OnPressed += _ =>
        {
            panel.Visible = !panel.Visible;
            toggle.Text = Loc.GetString(panel.Visible ? "rmc-pve-welcome-collapse" : "rmc-pve-welcome-expand");
        };
        AddChild(toggle);
        AddChild(panel);
    }
}
