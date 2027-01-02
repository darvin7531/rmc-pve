using System;
using System.Collections.Generic;
using System.Linq;
using Content.Client._RMC14.Sprite;
using Content.Client.Clickable;
using Content.Client.Gameplay;
using Content.Client.Sprite;
using Content.IntegrationTests.Tests.Interaction;
using Content.Shared._RMC14.Sprite;
using Content.Shared.Sprite;
using Robust.Client.ComponentTrees;
using Robust.Client.GameObjects;
using Robust.Client.State;
using Robust.Shared.GameObjects;
using Robust.Shared.Maths;
using Robust.UnitTesting;

namespace Content.IntegrationTests._RMC14;

public sealed class PveClientPickingTest : InteractionTest
{
    [Test]
    public async Task PickingPreservesOrderAndFadeThroughOverlappingSprites()
    {
        var ids = new List<NetEntity>();
        await Server.WaitAssertion(() =>
        {
            for (var i = 0; i < 5; i++)
            {
                var id = SEntMan.SpawnAttachedTo("RMCSpaceCash1000", SEntMan.GetCoordinates(PlayerCoords));
                ids.Add(SEntMan.GetNetEntity(id));
                if (i == 0)
                    SEntMan.EnsureComponent<SpriteFadeComponent>(id);
                if (i == 1)
                    SEntMan.EnsureComponent<RMCSpriteFadeComponent>(id);
            }
        });
        await RunTicks(6);
        var states = Client.ResolveDependency<IStateManager>();
        await Client.WaitAssertion(() =>
        {
            var screen = (GameplayState) states.CurrentState;
            var position = CEntMan.System<SharedTransformSystem>().GetMapCoordinates(CPlayer);
            var sprites = CEntMan.System<SpriteSystem>();
            var tree = CEntMan.System<SpriteTreeSystem>();
            var targets = ids.Select(id => CEntMan.GetEntity(id)).ToArray();
            foreach (var target in targets)
            {
                var clickable = CEntMan.EnsureComponent<ClickableComponent>(target);
                clickable.Bounds = new ClickableComponent.DirBoundData { All = new Box2(-1, -1, 1, 1) };
                var sprite = CEntMan.GetComponent<SpriteComponent>(target);
                sprites.SetDrawDepth((target, sprite), 20000);
                tree.QueueTreeUpdate((target, sprite));
            }
            tree.UpdateTreePositions();
            var first = targets[0];
            var second = targets[1];
            var rmc = CEntMan.System<RMCSpriteFadeSystem>();
            var vanilla = CEntMan.System<SpriteFadeSystem>();
            vanilla.FrameUpdate(1f);
            rmc.FrameUpdate(1f);
            var snapshot = screen.GetClickableEntities(position, excludeFaded: false);
            Assert.That(snapshot.Where(targets.Contains), Is.EqualTo(targets.OrderByDescending(x => x)));
            Assert.That(CEntMan.HasComponent<FadingSpriteComponent>(first), Is.True);
            Assert.That(CEntMan.HasComponent<RMCFadingSpriteComponent>(second), Is.True);
            Assert.That(CEntMan.GetComponent<SpriteComponent>(first).Color.A, Is.EqualTo(0.4f).Within(0.001f));
            Assert.That(CEntMan.GetComponent<SpriteComponent>(second).Color.A, Is.EqualTo(0.4f).Within(0.001f));
            Assert.That(screen.GetClickableEntities(position), Does.Not.Contain(first));
            Assert.That(screen.GetClickedEntity(position), Is.EqualTo(screen.GetClickableEntities(position).First()));
            Assert.That(screen.GetClickedEntity(position.Offset(50, 50)), Is.Null);
            Assert.That(snapshot, Does.Contain(first));
            var top = targets[2];
            CEntMan.GetComponent<SpriteComponent>(top).RenderOrder = 100;
            Assert.That(screen.GetClickedEntity(position), Is.EqualTo(top));
            sprites.SetDrawDepth((second, CEntMan.GetComponent<SpriteComponent>(second)), 20001);
            Assert.That(screen.GetClickedEntity(position), Is.EqualTo(second));
            Assert.That(screen.GetClickableEntities(position).First(), Is.EqualTo(second));
        });
    }
}
