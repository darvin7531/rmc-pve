using System.Collections.Generic;
using System.Linq;
using Content.Client.UserInterface.Systems.Chat;
using Content.Server._RMCPvE;
using Content.Server.Radio.EntitySystems;
using Content.Shared._RMC14.Radio;
using Content.Shared._RMCPvE;
using Content.Shared.Chat;
using Content.Shared.Inventory;
using Robust.Client.UserInterface;
using Robust.Shared.GameObjects;
using Robust.Shared.Player;
using Robust.UnitTesting;

namespace Content.IntegrationTests._RMC14;

public sealed partial class PveStagingTest
{
    private static async Task CheckPartyRadio(Pair.TestPair pair, IEnumerable<ICommonSession> peers)
    {
        var server = pair.Server;
        var inventory = server.System<InventorySystem>();
        var raids = server.System<PveRaidSystem>();
        var radio = server.System<RadioSystem>();
        var bui = server.System<SharedUserInterfaceSystem>();
        var ui = pair.Client.ResolveDependency<IUserInterfaceManager>();
        var users = peers.Prepend(pair.Player!).ToArray();
        var bodies = users.Select(s => s.AttachedEntity!.Value).ToArray();
        var headsets = new EntityUid[bodies.Length];
        var spawned = new List<EntityUid>();
        void Order(int i, params string[] args) => Assert.That(raids.SquadOrder(bodies[i], args), Is.True);
        void Join(int leader, int member)
        {
            Order(leader, "invite", users[member].Name);
            Order(member, "join", users[leader].Name);
        }

        await server.WaitAssertion(() =>
        {
            for (var i = 0; i < bodies.Length; i++)
            {
                var body = bodies[i];
                if (!inventory.TryGetSlotEntity(body, "ears", out var headset))
                {
                    headset = server.EntMan.SpawnEntity("CMHeadsetAlpha", server.EntMan.GetComponent<TransformComponent>(body).Coordinates);
                    spawned.Add(headset.Value);
                    Assert.That(inventory.TryEquip(body, headset.Value, "ears"), Is.True);
                }
                headsets[i] = headset.Value;
            }
            Join(1, 0);
            Join(1, 2);
            Join(3, 4);
            bui.OpenUi(headsets[0], RMCRadioFilterUI.Key, bodies[0]);
        });
        await pair.RunTicksSync(5);
        await pair.Client.WaitAssertion(() =>
        {
            var chat = ui.GetUIController<ChatUIController>();
            var box = chat.Chats.Single(c => c.Main && c.VisibleInTree);
            box.SafelySelectChannel(ChatSelectChannel.Radio);
            Assert.That(box.ChatInput.ChannelSelector.Text, Is.EqualTo("Группа"));
            Assert.That(chat.SplitInputContents(";приём").radioChannel?.ID, Is.EqualTo(SharedChatSystem.PvePartyChannel.Id));
            Assert.That(chat.SplitInputContents(":a приём").radioChannel?.ID, Is.EqualTo(SharedChatSystem.PvePartyChannel.Id));
            box.ChatInput.Input.SetText("Связь101", invokeEvent: true);
            box.ChatInput.Input.ForceSubmitText();
            box.SafelySelectChannel(ChatSelectChannel.Local);
        });
        await pair.RunTicksSync(5);
        async Task Tune(bool enabled)
        {
            await pair.Client.WaitPost(() =>
            {
                var device = pair.Client.EntMan.GetComponent<UserInterfaceComponent>(pair.ToClientUid(headsets[0]));
                device.ClientOpenInterfaces[RMCRadioFilterUI.Key].SendMessage(new RMCRadioFilterBuiMsg(SharedChatSystem.PvePartyChannel, enabled));
            });
            await pair.RunTicksSync(5);
            await server.WaitAssertion(() => Assert.That(server.EntMan.GetComponent<RMCRadioFilterComponent>(headsets[0])
                .DisabledChannels.Contains(SharedChatSystem.PvePartyChannel), Is.EqualTo(!enabled)));
        }

        await Tune(false);
        await server.WaitPost(() => radio.SendRadioMessage(bodies[1], "Связь111", SharedChatSystem.PvePartyChannel, headsets[1]));
        await pair.WaitClientCommand("say \":a Связь112\"");
        await Tune(true);
        await server.WaitAssertion(() =>
        {
            bui.CloseUi(headsets[0], RMCRadioFilterUI.Key, bodies[0]);
            void Send(int i, int id) => radio.SendRadioMessage(bodies[i], $"Связь{id}", SharedChatSystem.PvePartyChannel, headsets[i]);
            Send(1, 102);
            Send(3, 103);
            radio.SendRadioMessage(bodies[1], "Связь104", SharedChatSystem.PvePartyChannel, headsets[3]);
            Assert.That(inventory.TryUnequip(bodies[0], "ears"), Is.True);
            Send(1, 105);
            Assert.That(inventory.TryEquip(bodies[0], headsets[0], "ears"), Is.True);
            Assert.That(inventory.TryUnequip(bodies[1], "ears"), Is.True);
            Send(1, 106);
            Assert.That(inventory.TryEquip(bodies[1], headsets[1], "ears"), Is.True);
            Order(1, "leave");
            Assert.That(server.EntMan.GetComponent<PvePartyComponent>(bodies[0]).Leader, Is.EqualTo(bodies[0]));
            Send(1, 107);
            Send(2, 108);
            Order(2, "leave");
            Send(0, 109);
        });
        await pair.WaitClientCommand("say \";Связь110\"");
        await pair.RunTicksSync(5);
        await pair.Client.WaitAssertion(() =>
        {
            var chat = ui.GetUIController<ChatUIController>();
            Assert.That(chat.SelectableChannels & ChatSelectChannel.Radio, Is.EqualTo(ChatSelectChannel.None));
            var received = chat.History.Select(h => h.Msg)
                .Where(m => m.Message.Contains("Связь1")).ToArray();
            Assert.That(received.Select(m => m.Message), Is.EquivalentTo(new[] { "Связь101", "Связь102", "Связь108" }));
            foreach (var msg in received)
            {
                Assert.That(msg.Channel, Is.EqualTo(ChatChannel.Radio));
                Assert.That(msg.WrappedMessage, Does.Contain("Группа"));
            }
        });
        await server.WaitAssertion(() =>
        {
            Order(0, "leave");
            Order(4, "leave");
            Order(3, "leave");
            foreach (var headset in spawned)
                server.EntMan.DeleteEntity(headset);
        });
    }
}
