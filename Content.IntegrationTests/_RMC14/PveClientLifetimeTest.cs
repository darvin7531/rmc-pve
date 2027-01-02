using System;
using System.Linq;
using System.Reflection;
using Content.Client.Gameplay;
using Content.Client.Hands;
using Content.Client.Light;
using Content.Client.Lobby;
using Content.Client.UserInterface.Systems.Alerts.Controls;
using Content.Client.UserInterface.Systems.Alerts.Widgets;
using Content.Client.UserInterface.Systems.Hotbar.Widgets;
using Content.Client.Viewport;
using Content.IntegrationTests.Tests.Interaction;
using Content.Shared.Alert;
using Content.Shared.CCVar;
using Robust.Client.Graphics;
using Robust.Client.State;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;
using Robust.Shared.Configuration;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;
using Robust.UnitTesting;

namespace Content.IntegrationTests._RMC14;

public sealed class PveClientLifetimeTest : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

    [Test]
    public async Task ReopeningHudDoesNotAccumulateHandlers()
    {
        var states = Client.ResolveDependency<IStateManager>();
        var cfg = Client.ResolveDependency<IConfigurationManager>();
        var overlays = Client.ResolveDependency<IOverlayManager>();
        var initial = cfg.GetCVar(CCVars.HudFpsCounterVisible);
        var watermark = cfg.GetCVar(CCVars.HudVersionWatermark);
        for (var i = 0; i < 3; i++)
        {
            await Client.WaitAssertion(() =>
            {
                var game = (GameplayState) states.CurrentState;
                game.ReloadMainScreen();
                Assert.That(UiMan.GetActiveUIWidgetOrNull<HotbarGui>()!.HandContainer.ButtonCount, Is.EqualTo(2));
                var alerts = UiMan.GetActiveUIWidgetOrNull<AlertsUI>();
                var alt = (Delegate) typeof(AlertsUI).GetField("AlertAltPressed", Private)!.GetValue(alerts)!;
                Assert.That(alt.GetInvocationList(), Has.Length.EqualTo(1));
                var label = (Label) typeof(GameplayState).GetField("_version", Private)!.GetValue(game)!;
                var counter = UiMan.PopupRoot.Children.OfType<FpsCounter>().Single();
                var hands = overlays.GetOverlay<ShowHandItemOverlay>();
                cfg.SetCVar(CCVars.HudFpsCounterVisible, true);
                cfg.SetCVar(CCVars.HudVersionWatermark, true);
                Assert.That(label.Visible && counter.Visible, Is.True);
                states.RequestStateChange<LobbyState>();
                cfg.SetCVar(CCVars.HudFpsCounterVisible, false);
                cfg.SetCVar(CCVars.HudVersionWatermark, false);
                Assert.That(counter.Visible, Is.True, "Detached counter still listened for changes");
                Assert.That(label.Parent, Is.Null);
                Assert.That(typeof(Overlay).GetField("Disposed", Private)!.GetValue(hands), Is.True);
            });
            await RunTicks(2);
            await Client.WaitAssertion(() => states.RequestStateChange<GameplayState>());
            await RunTicks(2);
        }
        await Client.WaitPost(() =>
        {
            cfg.SetCVar(CCVars.HudFpsCounterVisible, initial);
            cfg.SetCVar(CCVars.HudVersionWatermark, watermark);
        });
    }

    [Test]
    public async Task ReuseViewportAndReleaseHiddenGraphics()
    {
        var cfg = Client.ResolveDependency<IConfigurationManager>();
        var overlays = Client.ResolveDependency<IOverlayManager>();
        var proto = Client.ResolveDependency<IPrototypeManager>();
        await Client.WaitAssertion(() =>
        {
            var field = typeof(ScalingViewport).GetField("_viewport", Private)!;
            var view = new ScalingViewport { ViewportSize = (256, 256) };
            UiMan.WindowRoot.AddChild(view);
            view.GetLocalToScreenMatrix();
            var original = (IClydeViewport) field.GetValue(view)!;
            view.ViewportSize = (256, 256);
            view.StretchMode = ScalingViewportStretchMode.Bilinear;
            view.IgnoreDimension = ScalingViewportIgnoreDimension.Horizontal;
            view.GetLocalToScreenMatrix();
            Assert.That(field.GetValue(view), Is.SameAs(original));
            view.FixedRenderScale = 2;
            view.GetLocalToScreenMatrix();
            Assert.That(((IClydeViewport) field.GetValue(view)!).Size.X, Is.EqualTo(512));
            view.Orphan();
            Assert.That(field.GetValue(view), Is.Null);

            var initial = cfg.GetCVar(CCVars.AmbientOcclusion);
            cfg.SetCVar(CCVars.AmbientOcclusion, true);
            var ao = overlays.GetOverlay<AmbientOcclusionOverlay>();
            cfg.SetCVar(CCVars.AmbientOcclusion, false);
            Assert.That(typeof(Overlay).GetField("Disposed", Private)!.GetValue(ao), Is.True);
            cfg.SetCVar(CCVars.AmbientOcclusion, initial);

            var alert = new AlertControl(proto.Index<AlertPrototype>("LowOxygen"), null);
            var icon = typeof(AlertControl).GetField("_spriteViewEntity", Private)!;
            Assert.That(((EntityUid) icon.GetValue(alert)!).IsValid(), Is.False);
            UiMan.WindowRoot.AddChild(alert);
            var first = (EntityUid) icon.GetValue(alert)!;
            Assert.That(CEntMan.EntityExists(first), Is.True);
            alert.Orphan();
            UiMan.WindowRoot.AddChild(alert);
            Assert.That(icon.GetValue(alert), Is.Not.EqualTo(first));
            alert.Dispose();
        });
        await RunTicks(3);
    }
}
