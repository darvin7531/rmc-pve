#nullable enable
using System.Collections.Generic;
using System.Linq;
using Content.Client._RMC14.NewPlayer;
using Content.Client._RMCPvE;
using Content.Shared._RMC14.CCVar;
using Content.Shared._RMCPvE;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Configuration;
using Robust.UnitTesting;

namespace Content.IntegrationTests._RMC14;

public sealed partial class PveStagingTest
{
    private static async Task CheckWelcome(Pair.TestPair pair, bool late,
        Func<Control, IEnumerable<Control>> controls, Action<Button> press)
    {
        var client = pair.Client;
        var ui = client.ResolveDependency<IUserInterfaceManager>();
        var display = client.ResolveDependency<IConfigurationManager>();
        var previous = display.GetCVar(Robust.Shared.CVars.DisplayUIScale);
        await client.WaitPost(() => display.SetCVar(Robust.Shared.CVars.DisplayUIScale, late ? 1.5f : 1f));
        await pair.RunTicksSync(5);
        await client.WaitAssertion(() =>
        {
            Assert.That(display.GetCVar(RMCCVars.RMCNewToJobPopup), Is.True);
            Assert.That(ui.WindowRoot.Children.OfType<NewToJobPopup>(), Is.Empty);
            var welcome = ui.ActiveScreen!.Children.OfType<PveWelcome>().Single();
            var button = welcome.Children.OfType<Button>().Single();
            var text = welcome.Children.OfType<PanelContainer>().Single();
            var lines = controls(text).OfType<Label>().Where(l => l.VisibleInTree).ToArray();
            Assert.That(lines, Has.Length.EqualTo(4));
            Assert.That(lines[0].Text, Is.EqualTo(late ? "Боевой инженер" : "Стрелок"));
            Assert.That(lines[1].Text, Does.Contain("Седой"));
            Assert.That(lines[2].Text, Does.Contain("Стол брифинга"));
            Assert.That(lines[3].Text, Does.Contain("Аламо"));
            Assert.That(text.MouseFilter, Is.EqualTo(Control.MouseFilterMode.Ignore));
            Assert.That(welcome.PixelSize.X, Is.Positive);
            Assert.That(welcome.GlobalPixelPosition.X + welcome.PixelSize.X, Is.LessThan(640));
            Assert.That(welcome.GlobalPixelPosition.Y + welcome.PixelSize.Y, Is.LessThan(720));
            var focus = ui.KeyboardFocused;
            press(button);
            Assert.That(text.VisibleInTree, Is.False);
            press(button);
            Assert.That(text.VisibleInTree, Is.True);
            Assert.That(ui.KeyboardFocused, Is.SameAs(focus));

            var specialist = new PveWelcome(new PveTraining(PveClass.Specialist, PveSpecialization.Pyro));
            Assert.That(controls(specialist).OfType<Label>().Select(l => l.Text),
                Does.Contain(new PveTraining(PveClass.Specialist, PveSpecialization.Pyro).Name));
        });
        await client.WaitPost(() => display.SetCVar(Robust.Shared.CVars.DisplayUIScale, previous));
    }
}
