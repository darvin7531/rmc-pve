using System;
using System.IO;
using System.Linq;
using Content.Server._RMC14.Rules.DistressSignal;
using Content.Server.GameTicking;
using Content.Server.Maps;
using Content.Server.Mind;
using Content.Server.Roles.Jobs;
using Content.Server.Station.Systems;
using Content.Shared._RMC14.Rules;
using Content.Shared.CCVar;
using Content.Shared.Preferences;
using Content.Shared.Roles;
using Robust.Shared.Configuration;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests._RMC14;

[TestFixture]
public sealed class PveStagingTest
{
    private static readonly ProtoId<JobPrototype> Rifleman = "CMRifleman";

    [TestCase(false)]
    [TestCase(true)]
    public async Task JoinStaging(bool late)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings
        {
            Dirty = true, DummyTicker = false, InLobby = true, Connected = true,
        });
        var server = pair.Server;
        var ticker = server.System<GameTicker>();
        var maps = server.ResolveDependency<IGameMapManager>();
        var cfg = server.ResolveDependency<IConfigurationManager>();
        var stations = server.System<StationSystem>();
        await pair.SetJobPriority(Rifleman, JobPriority.High);
        await server.WaitPost(() =>
        {
            using var file = File.OpenRead(Environment.GetEnvironmentVariable("PVE_CONFIG") ?? "pve.toml");
            cfg.LoadFromTomlStream(file);
            ticker.SetGamePreset(cfg.GetCVar(CCVars.GameLobbyDefaultPreset));
            maps.ClearSelectedMap();
            ticker.ToggleReady(pair.Player!, !late);
            ticker.StartRound();
        });
        await pair.RunTicksSync(5);
        await server.WaitAssertion(() =>
        {
            Assert.That(ticker.RunLevel, Is.EqualTo(GameRunLevel.InRound));
            Assert.That(ticker.CurrentPreset?.ID, Is.EqualTo("RMCPvE"));
            Assert.That(maps.GetSelectedMap()?.ID, Is.EqualTo("RMCPvEStaging"));
            Assert.That(server.System<CMDistressSignalRuleSystem>().SelectedPlanetMapName, Is.Null);
            Assert.That(server.EntMan.Count<CMDistressSignalRuleComponent>(), Is.Zero);
            if (late)
                Assert.That(pair.Player!.AttachedEntity, Is.Null);
        });
        if (late)
        {
            await server.WaitPost(() => ticker.MakeJoinGame(pair.Player!, stations.GetStations().Single(), Rifleman.Id));
            await pair.RunTicksSync(5);
        }
        await server.WaitAssertion(() =>
        {
            var player = pair.Player!;
            Assert.That(player.AttachedEntity, Is.Not.Null);
            var body = player.AttachedEntity!.Value;
            Assert.That(stations.GetOwningStation(body), Is.EqualTo(stations.GetStations().Single()));
            Assert.That(server.EntMan.GetComponent<TransformComponent>(body).MapID, Is.EqualTo(ticker.DefaultMap));
            Assert.That(server.System<MindSystem>().TryGetMind(player.UserId, out var mind, out _), Is.True);
            Assert.That(server.System<JobSystem>().MindTryGetJobId(mind, out var job), Is.True);
            Assert.That(job, Is.EqualTo(Rifleman));
        });
        await server.WaitPost(() => ticker.RestartRound());
        await pair.RunTicksSync(5);
        await server.WaitAssertion(() => Assert.That(ticker.RunLevel, Is.EqualTo(GameRunLevel.PreRoundLobby)));
        await pair.CleanReturnAsync();
    }
}
