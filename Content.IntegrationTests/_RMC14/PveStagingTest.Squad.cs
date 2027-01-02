using System.Linq;
using Content.Client._RMC14.Tracker.SquadLeader;
using Content.Client.Actions;
using Content.Client.Alerts;
using Content.Server._RMCPvE;
using Content.Shared._RMC14.Marines.Orders;
using Content.Shared._RMC14.Marines.Skills;
using Content.Shared._RMC14.Marines.Squads;
using Content.Shared._RMC14.Tracker.SquadLeader;
using Content.Shared._RMCPvE;
using Content.Shared.Actions;
using Content.Shared.Alert;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Robust.Client.UserInterface;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;
using Robust.UnitTesting;

namespace Content.IntegrationTests._RMC14;

public sealed partial class PveStagingTest
{
    private static readonly ProtoId<AlertPrototype> SquadAlert = "SquadTracker";
    private static readonly EntProtoId<SkillDefinitionComponent> Leadership = "RMCSkillLeadership";

    private static void CheckSquad(Pair.TestPair pair, EntityUid[] team)
    {
        var server = pair.Server;
        var entities = server.EntMan;
        var leader = team[0];
        var name = entities.GetComponent<MetaDataComponent>(leader).EntityName;
        foreach (var member in team)
        {
            Assert.That(entities.GetComponent<PvePartyComponent>(member).Leader, Is.EqualTo(leader));
            Assert.That(entities.HasComponent<SquadLeaderComponent>(member), Is.EqualTo(member == leader));
            Assert.That(entities.HasComponent<MarineOrdersComponent>(member), Is.EqualTo(member == leader));
            Assert.That(server.System<SkillsSystem>().GetSkill(member, Leadership), Is.EqualTo(member == leader ? 1 : 0));
            var tracker = entities.GetComponent<SquadLeaderTrackerComponent>(member);
            Assert.That(tracker.Target, Is.EqualTo(leader));
            Assert.That(tracker.Fireteams.SquadLeader, Is.EqualTo(name));
            Assert.That(tracker.Fireteams.Unassigned.Keys, Is.EquivalentTo(team.Select(uid => entities.GetNetEntity(uid))));
            Assert.That(server.System<AlertsSystem>().IsShowingAlert(member, SquadAlert), Is.True);
        }
        var orders = entities.GetComponent<MarineOrdersComponent>(leader);
        foreach (var id in new[] { orders.FocusActionEntity, orders.HoldActionEntity, orders.MoveActionEntity })
            Assert.That(server.System<SharedActionsSystem>().GetAction(id)!.Value.Comp.AttachedEntity, Is.EqualTo(leader));
    }

    // Run after the four-person training flight, with everyone back in the Waypoint aisle.
    private static async Task CheckSquadSuccession(Pair.TestPair pair, EntityUid[] team)
    {
        var server = pair.Server;
        var entities = server.EntMan;
        var client = pair.Client;
        var windows = client.ResolveDependency<IUserInterfaceManager>();
        var raids = server.System<PveRaidSystem>();
        void CheckSolo(EntityUid member)
        {
            Assert.That(entities.HasComponent<PvePartyComponent>(member), Is.False);
            Assert.That(entities.HasComponent<SquadLeaderComponent>(member), Is.False);
            Assert.That(entities.HasComponent<MarineOrdersComponent>(member), Is.False);
            Assert.That(entities.HasComponent<SquadLeaderTrackerComponent>(member), Is.False);
            Assert.That(server.System<AlertsSystem>().IsShowingAlert(member, SquadAlert), Is.False);
            Assert.That(server.System<SkillsSystem>().GetSkill(member, Leadership), Is.Zero);
        }

        EntityUid bystander = default;
        await server.WaitAssertion(() =>
        {
            CheckSquad(pair, team);
            bystander = entities.SpawnEntity("CMMobHuman", entities.GetComponent<TransformComponent>(team[1]).Coordinates);
        });
        await client.WaitPost(() => client.System<ClientAlertsSystem>().AlertClicked(SquadAlert));
        await pair.RunTicksSync(6);
        await client.WaitAssertion(() =>
        {
            var window = windows.WindowRoot.Children.OfType<SquadInfoWindow>().Single(w => w.IsOpen);
            Assert.That(window.ChangeTrackerButton.Visible, Is.False);
            Assert.That(window.FireteamsContainer.ChildCount, Is.EqualTo(team.Length - 1));
            var actions = client.System<ActionsSystem>();
            var focus = actions.GetActions(pair.ToClientUid(team[0])).Single(a => actions.GetEvent(a.Owner) is FocusActionEvent);
            actions.TriggerAction(focus);
        });
        await pair.RunTicksSync(6);
        await server.WaitAssertion(() =>
        {
            Assert.That(entities.GetComponent<FocusOrderComponent>(team[1]).Received, Is.Not.Empty);
            Assert.That(entities.HasComponent<FocusOrderComponent>(bystander), Is.False);
            entities.DeleteEntity(bystander);
            var orders = entities.GetComponent<MarineOrdersComponent>(team[0]);
            var actions = server.System<SharedActionsSystem>();
            Assert.That(actions.ValidAction(actions.GetAction(orders.MoveActionEntity)!.Value), Is.False);
            Assert.That(raids.SquadOrder(team[0], ["leave"]), Is.True);
            CheckSolo(team[0]);
            CheckSquad(pair, team[1..]);
            var successor = team[1];
            Assert.That(entities.GetComponent<PveClassComponent>(successor).Training.Class, Is.EqualTo(PveClass.Engineer));
            Assert.That(server.System<SkillsSystem>().GetSkill(successor, Engineering), Is.EqualTo(3));
            server.System<MobStateSystem>().ChangeMobState(successor, MobState.Dead);
            CheckSolo(successor);
            Assert.That(server.System<SkillsSystem>().GetSkill(successor, Engineering), Is.EqualTo(3));
            CheckSquad(pair, team[2..]);
            Assert.That(raids.SquadOrder(team[3], ["leave"]), Is.True);
            CheckSolo(team[2]);
            CheckSolo(team[3]);
        });
        await pair.RunTicksSync(6);
        await client.WaitAssertion(() =>
        {
            Assert.That(windows.WindowRoot.Children.OfType<SquadInfoWindow>().Any(w => w.IsOpen), Is.False);
            var actions = client.System<ActionsSystem>();
            Assert.That(actions.GetActions(pair.ToClientUid(team[0])).Any(a =>
                actions.GetEvent(a.Owner) is FocusActionEvent or MoveActionEvent or HoldActionEvent), Is.False);
        });
    }
}
