using System.Collections.Generic;
using Content.Shared.Doors.Components;
using Content.Shared.Interaction;
using Content.Shared.Popups;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;

namespace Content.Server._RMCPvE;

[RegisterComponent]
public sealed partial class PveRoomKeyComponent : Component
{
    [DataField(required: true)] public EntProtoId Door;
    public EntityUid? Lock;
}

public sealed partial class PveRaidSystem
{
    [Dependency] private readonly SharedPopupSystem _popup = default!;

    private void InitRooms() => SubscribeLocalEvent<PveRoomKeyComponent, AfterInteractEvent>(OnRoomKey);

    private void PopulateRooms(EntityUid root)
    {
        // Both keys and doors are streamed. Bind only the original pairs on this map.
        var keys = new Dictionary<string, PveRoomKeyComponent>();
        var cards = AllEntityQuery<PveRoomKeyComponent, TransformComponent>();
        while (cards.MoveNext(out _, out var card, out var pos))
        {
            if (pos.ParentUid == root)
                keys.Add(card.Door.Id, card);
        }
        var doors = AllEntityQuery<DoorBoltComponent, TransformComponent>();
        while (doors.MoveNext(out var uid, out _, out var transform))
        {
            if (transform.ParentUid == root && MetaData(uid).EntityPrototype?.ID is { } id && keys.TryGetValue(id, out var key))
                key.Lock = uid;
        }
    }

    private void OnRoomKey(EntityUid uid, PveRoomKeyComponent key, AfterInteractEvent args)
    {
        var user = args.User;
        if (args.Handled || !args.CanReach || args.Target is not { } door || !_doors.IsBolted(door) ||
            !TryComp(Transform(door).MapUid, out PveRaidMapComponent? raid) || raid.Closed ||
            !raid.Accounts.TryGetValue(user, out var owner) || !TryComp(user, out ActorComponent? actor) ||
            actor.PlayerSession.UserId != owner || !CanTravel(user) || _hands.GetActiveItem(user) != uid ||
            !_blocker.CanInteract(user, door) || !_interaction.InRangeUnobstructed(user, door))
            return;

        args.Handled = true;
        if (key.Lock != door)
        {
            _popup.PopupEntity(Loc.GetString("pve-room-wrong-key"), door, user);
            return;
        }

        // The bolts prevent both ordinary entry and closing the shutter behind the squad.
        _doors.StartOpening(door, user: user);
        Del(uid);
    }
}
