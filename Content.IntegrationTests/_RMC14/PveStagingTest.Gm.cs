using System.Linq;
using Content.Client.UserInterface.Systems.Chat;
using Content.Server._RMCPvE;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Robust.Client.UserInterface;
using Robust.Shared.Console;
using Robust.Shared.GameObjects;
using Robust.UnitTesting;

namespace Content.IntegrationTests._RMC14;

public sealed partial class PveStagingTest
{
    private static async Task CheckGm(Pair.TestPair pair, EntityUid sector)
    {
        var server = pair.Server;
        var host = server.ResolveDependency<IConsoleHost>();
        var deaths = server.System<MobStateSystem>();
        var ui = pair.Client.ResolveDependency<IUserInterfaceManager>();
        await server.WaitAssertion(() =>
        {
            var raid = server.EntMan.GetComponent<PveRaidMapComponent>(sector);
            var original = raid.Objectives.ToArray();
            var runners = raid.Patrols.Select(p => p.Mob).Where(m =>
                server.EntMan.GetComponent<MetaDataComponent>(m).EntityPrototype?.ID == "RMCPvERunner").ToArray();
            Assert.That(host.AvailableCommands.ContainsKey("pvegm"), Is.True);
            host.ExecuteCommand("pvegm list");
            host.ExecuteCommand("pvegm add 0 RunnerPatrol");
            host.ExecuteCommand($"pvegm say {sector} Проверка связи 624");
            host.ExecuteCommand($"pvegm revoke {sector} Tags");
            host.ExecuteCommand($"pvegm revoke {sector} Acid");
            host.ExecuteCommand($"pvegm add {sector} Acid");
            Assert.That(raid.Objectives, Is.EqualTo(original));

            host.ExecuteCommand($"pvegm add {sector} Guards");
            Assert.That(raid.Objectives.Last().Definition.ID, Is.EqualTo("Guards"));
            host.ExecuteCommand($"pvegm revoke {sector} Guards");
            Assert.That(raid.Objectives, Is.EqualTo(original));
            var guard = raid.Patrols.First(p =>
                server.EntMan.GetComponent<MetaDataComponent>(p.Mob).EntityPrototype?.ID == "RMCPvEDefender");
            deaths.ChangeMobState(guard.Mob, MobState.Dead);
            host.ExecuteCommand($"pvegm add {sector} Guards");
            Assert.That(raid.Objectives, Is.EqualTo(original), "A solo sortie now has only one live guard");

            deaths.ChangeMobState(runners[0], MobState.Dead);
            host.ExecuteCommand($"pvegm add {sector} RunnerPatrol");
            var goal = raid.Objectives.Single(g => g.Definition.ID == "RunnerPatrol");
            Assert.That(goal.Targets, Is.EquivalentTo(runners.Skip(1)));
            Assert.That(goal.Count, Is.Zero);
            deaths.ChangeMobState(runners[1], MobState.Dead);
            Assert.That(goal.Count, Is.EqualTo(1));
            host.ExecuteCommand($"pvegm add {sector} RunnerPatrol");
            deaths.ChangeMobState(runners[2], MobState.Dead);
            deaths.ChangeMobState(runners[3], MobState.Dead);
            host.ExecuteCommand($"pvegm revoke {sector} RunnerPatrol");
            Assert.That(raid.Objectives, Is.EqualTo(original.Append(goal)));
            Assert.That((goal.Count, goal.Bonus, raid.Quest.Reward), Is.EqualTo((3, 200, 500)));
        });
        await pair.RunTicksSync(5);
        await pair.Client.WaitAssertion(() =>
        {
            var chat = ui.GetUIController<ChatUIController>();
            Assert.That(chat.History.Any(h => h.Msg.Message.Contains("Проверка связи 624")), Is.True);
            Assert.That(chat.History.Any(h => h.Msg.Message.Contains("+$200 · Патруль уничтожен · 3/3")), Is.True);
        });
    }
}