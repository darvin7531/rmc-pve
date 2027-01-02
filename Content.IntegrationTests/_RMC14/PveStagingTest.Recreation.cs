using System.Linq;
using System.Numerics;
using Content.Client.Arcade;
using Content.Client.Tabletop.UI;
using Content.Server.Arcade.SpaceVillain;
using Content.Server.Tabletop;
using Content.Server.Tabletop.Components;
using Content.Shared.Construction.Components;
using Content.Shared.Interaction;
using Content.Shared.Item;
using Content.Shared.Maps;
using Content.Shared.Movement.Pulling.Systems;
using Content.Shared.Physics;
using Content.Shared.Tabletop.Events;
using Robust.Client.UserInterface;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.UnitTesting;
using static Content.Shared.Arcade.SharedSpaceVillainArcadeComponent;

namespace Content.IntegrationTests._RMC14;

public sealed partial class PveStagingTest
{
    private static async Task CheckRecreation(Pair.TestPair pair, ICommonSession opponent, Func<string, EntityUid[]> find)
    {
        var server = pair.Server;
        var client = pair.Client;
        var entities = server.EntMan;
        var windows = client.ResolveDependency<IUserInterfaceManager>();
        var transform = server.System<SharedTransformSystem>();
        var interact = server.System<SharedInteractionSystem>();
        var turf = server.System<TurfSystem>();
        var pulling = server.System<PullingSystem>();
        var user = pair.Player!.AttachedEntity!.Value;
        var other = opponent.AttachedEntity!.Value;
        TransformComponent Position(EntityUid uid) => entities.GetComponent<TransformComponent>(uid);
        var home = Position(user).Coordinates;
        var otherHome = Position(other).Coordinates;
        var arcades = find("PveArcade");
        var tables = find("PveChessTable");
        Assert.That(arcades, Has.Length.EqualTo(4));
        Assert.That(tables, Has.Length.EqualTo(2));
        var arcade = arcades[0];
        var table = tables[0];
        await server.WaitAssertion(() =>
        {
            foreach (var game in arcades.Concat(tables))
            {
                var pos = Position(game);
                Assert.That(pos.Anchored, Is.True);
                Assert.That(entities.HasComponent<ItemComponent>(game), Is.False);
                Assert.That(entities.HasComponent<AnchorableComponent>(game), Is.False);
                Assert.That(pulling.CanPull(user, game), Is.False);
                void CheckAccess(Vector2 offset)
                {
                    var site = pos.Coordinates.Offset(offset);
                    Assert.That(turf.TryGetTileRef(site, out var tile) && !turf.IsSpace(tile.Value) &&
                        !turf.IsTileBlocked(tile.Value, CollisionGroup.MobMask), Is.True, $"Blocked at {site}");
                }
                CheckAccess(-Vector2.UnitY);
                if (arcades.Contains(game))
                {
                    var cabinet = entities.GetComponent<SpaceVillainArcadeComponent>(game);
                    Assert.That(cabinet.RewardAmount, Is.Zero);
                    Assert.That(cabinet.PossibleRewards, Is.Empty);
                }
                else
                {
                    Assert.That(entities.HasComponent<TabletopGameComponent>(game), Is.True);
                    CheckAccess(Vector2.UnitY);
                }
            }
            transform.SetCoordinates(user, Position(arcade).Coordinates.Offset(-Vector2.UnitY));
        });
        await pair.RunTicksSync(10);
        await server.WaitAssertion(() => Assert.That(interact.InteractionActivate(user, arcade), Is.True));
        await pair.RunTicksSync(15);
        await client.WaitAssertion(() =>
        {
            var ui = client.EntMan.GetComponent<UserInterfaceComponent>(pair.ToClientUid(arcade));
            Assert.That(windows.WindowRoot.Children.OfType<SpaceVillainArcadeMenu>().Single(w => w.IsOpen).Title,
                Does.StartWith("Орбитальная дуэль:"));
            ui.ClientOpenInterfaces[SpaceVillainArcadeUiKey.Key].SendMessage(new SpaceVillainArcadePlayerActionMessage(PlayerAction.Attack));
        });
        await pair.RunTicksSync(10);
        await server.WaitAssertion(() =>
        {
            var game = entities.GetComponent<SpaceVillainArcadeComponent>(arcade).Game!;
            Assert.That(game.VillainChar.Hp, Is.LessThan(game.VillainChar.HpMax));
            Assert.That(game.PlayerChar.Hp, Is.LessThan(game.PlayerChar.HpMax));
            transform.SetCoordinates(user, Position(table).Coordinates.Offset(-Vector2.UnitY));
            transform.SetCoordinates(other, Position(table).Coordinates.Offset(Vector2.UnitY));
        });
        await pair.RunTicksSync(10);
        await server.WaitAssertion(() =>
        {
            Assert.That(entities.GetComponent<TabletopGameComponent>(table).Session, Is.Null);
            interact.InteractionActivate(user, table);
            interact.InteractionActivate(other, table);
        });
        await pair.RunTicksSync(15);
        var session = entities.GetComponent<TabletopGameComponent>(table).Session!;
        Assert.That(session, Is.Not.Null);
        Assert.That(session.Players.Keys, Is.EquivalentTo(new[] { pair.Player!, opponent }));
        var pawn = session.Entities.First(uid => entities.GetComponent<MetaDataComponent>(uid).EntityPrototype?.ID == "WhitePawn");
        var target = transform.GetMapCoordinates(pawn).Offset(0, 2);
        await client.WaitAssertion(() =>
        {
            Assert.That(windows.WindowRoot.Children.OfType<TabletopWindow>().Single(w => w.IsOpen).Title, Is.EqualTo("Шахматы"));
            var piece = client.EntMan.GetNetEntity(pair.ToClientUid(pawn));
            client.EntMan.RaisePredictiveEvent(new TabletopMoveEvent(piece, target, client.EntMan.GetNetEntity(pair.ToClientUid(table))));
        });
        await pair.RunTicksSync(10);
        await server.WaitAssertion(() =>
        {
            Assert.That(transform.GetMapCoordinates(pawn), Is.EqualTo(target));
            server.System<TabletopSystem>().CleanupSession(table);
            transform.SetCoordinates(user, home);
            transform.SetCoordinates(other, otherHome);
        });
        await pair.RunTicksSync(5);
    }
}
