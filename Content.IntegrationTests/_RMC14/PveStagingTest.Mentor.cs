using System;
using System.Collections.Generic;
using System.Linq;
using Content.Client.UserInterface.Systems.Chat;
using Content.Server._RMCPvE;
using Robust.Client.UserInterface;
using Robust.Shared.ContentPack;
using Robust.Shared.GameObjects;
using Robust.Shared.Localization;
using Robust.Shared.Player;
using Robust.Shared.Utility;
using Robust.UnitTesting;

namespace Content.IntegrationTests._RMC14;

public sealed partial class PveStagingTest
{
    private static void PrepareMentorSweep(Pair.TestPair pair, ICommonSession recruit, IWritableDirProvider files)
    {
        var raids = pair.Server.System<PveRaidSystem>();
        var veteran = pair.Player!;
        var mentor = veteran.AttachedEntity!.Value;
        var novice = recruit.AttachedEntity!.Value;
        Assert.That(raids.SquadOrder(novice, ["leave"]), Is.True);
        Assert.That(raids.SquadOrder(mentor, ["contract", "sweep"]), Is.False);
        Assert.That(raids.SquadOrder(mentor, ["invite", recruit.Name]), Is.True);
        Assert.That(raids.SquadOrder(novice, ["join", veteran.Name]), Is.True);
        Assert.That(raids.SquadOrder(mentor, ["contract", "sweep"]), Is.True);
        Assert.That(raids.SquadOrder(novice, ["leave"]), Is.True);
        Assert.That(raids.SquadOrder(mentor, ["ready"]), Is.True);
        Assert.That(raids.TryDeploy(mentor, out _), Is.False, "The last eligible member left");
        Assert.That(raids.SquadOrder(mentor, ["leave"]), Is.True);

        Assert.That(raids.SquadOrder(novice, ["contract", "sweep"]), Is.True);
        Assert.That(raids.SquadOrder(novice, ["invite", veteran.Name]), Is.True);
        var log = new ResPath($"/pve-quests/{veteran.UserId.UserId:N}/lv624.dat");
        var receipt = files.ReadAllText(log);
        files.Delete(log);
        try
        {
            Assert.That(raids.SquadOrder(novice, ["invite", veteran.Name]), Is.False, "Mentors still need the log");
            Assert.That(raids.SquadOrder(mentor, ["join", recruit.Name]), Is.False, "Recheck on join");
        }
        finally
        {
            files.WriteAllText(log, receipt);
        }
    }

    private static async Task CheckMentorSweep(Pair.TestPair pair, ICommonSession recruit, IWritableDirProvider files,
        PveRaidMapComponent mission, Guid firstSweep, bool finish)
    {
        var raids = pair.Server.System<PveRaidSystem>();
        var stash = pair.Server.System<PveStashSystem>();
        var veteran = pair.Player!;
        void CheckPayment(ICommonSession player)
        {
            var user = player.AttachedEntity!.Value;
            var payments = new Dictionary<Guid, string>();
            Assert.That(stash.Execute(user, ["list"], player, _ => { },
                (id, _, label) => payments.Add(id, label)), Is.True);
            Assert.That(payments.Count, Is.EqualTo(finish ? 2 : 1));
            if (finish)
                Assert.That(payments[mission.ReserveId], Is.EqualTo(player == veteran ? "Наличные · $250" : "Наличные · $1150"));
            if (player == veteran)
                Assert.That(payments[firstSweep], Is.EqualTo("Наличные · $1150"));

            var receipt = new ResPath($"/pve-quests/{player.UserId.UserId:N}/sweep.dat");
            Assert.That(files.Exists(receipt), Is.EqualTo(player == veteran || finish));
            if (files.Exists(receipt))
                Assert.That(files.ReadAllText(receipt), Is.EqualTo((player == veteran ? firstSweep : mission.ReserveId).ToString("N")));
        }
        await pair.Server.WaitAssertion(() =>
        {
            CheckPayment(veteran);
            CheckPayment(recruit);
            Assert.That(raids.SquadOrder(recruit.AttachedEntity!.Value, ["contract", "sweep"]), Is.EqualTo(!finish));
            if (finish)
                Assert.That(raids.SquadOrder(veteran.AttachedEntity!.Value, ["leave"]), Is.True);
        });
        var ui = pair.Client.ResolveDependency<IUserInterfaceManager>();
        await pair.Client.WaitAssertion(() =>
        {
            var chat = ui.GetUIController<ChatUIController>();
            var paid = Loc.GetString("pve-mentor-paid", ("quest", Loc.GetString("pve-sweep-name")), ("pay", "$250"));
            Assert.That(chat.History.Any(h => h.Msg.Message.Contains(paid)), Is.EqualTo(finish));
        });
    }
}