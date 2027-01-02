using System.Collections.Generic;
using System.Numerics;
using Content.Server.GameTicking;
using Content.Shared.Destructible;
using Content.Shared.Mobs;
using Content.Server.Mind;
using Content.Server.NPC.Events;
using Content.Server.Shuttles.Systems;
using Content.Shared.Ghost;
using Robust.Shared.Network;
using Content.Shared._RMCPvE;
using Content.Shared.Doors.Systems;
using Content.Shared.Buckle;
using Content.Shared.Humanoid;
using Content.Shared.Item;
using Content.Shared.Storage;
using Content.Shared.Maps;
using Content.Shared.Mind.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Pulling.Components;
using Content.Shared._RMC14.ParaDrop;
using Content.Shared.Physics;
using Robust.Shared.Containers;
using Robust.Shared.Map;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Player;
using Robust.Shared.Timing;
using Robust.Shared.Utility;

namespace Content.Server._RMCPvE;

[RegisterComponent]
public sealed partial class PveStrikeTargetComponent : Component;

[RegisterComponent]
public sealed partial class PveRaidMapComponent : Component
{
    public readonly Dictionary<EntityUid, EntityCoordinates> Homes = new();
    public readonly Dictionary<EntityUid, NetUserId> Accounts = new();
    internal PveRaidSystem.Squad? Squad;
    public readonly Dictionary<EntityUid, TimeSpan> Disconnected = new();
    public bool Closed;
    public int Placement = -1;
    public bool PreparingNavigation;
    public PveQuestPrototype Quest = default!;
    public readonly List<PveObjectiveProgress> Objectives = new();
    public readonly Dictionary<(string Prototype, Vector2 Position), PveObjectiveProgress> FieldSites = new();
    public readonly List<EntityUid> Resin = new();
    public readonly List<EntityUid> Nests = new();
    public TimeSpan? AmbushAt;
    public readonly List<(EntityUid Mob, Vector2 A, Vector2 B)> Patrols = new();
    public EntityCoordinates? Contact;
    public TimeSpan ForgetAt;
    public TimeSpan NextScan;
    public int Payout;
    public readonly Dictionary<EntityUid, EntityUid> Tags = new();
    public readonly List<(EntityUid Holder, EntityUid Item, int Cover)> Policies = new();
    public readonly Dictionary<Guid, int> Compensation = new();
    public bool Unloading;
    public EntityUid? Alamo;
    public EntityUid? Patient;
    public readonly List<EntityUid> HangarDoors = new();
    public EntityCoordinates Home;
    public EntityUid? Transit;
    public TimeSpan Arrival;
    public readonly Queue<(EntityUid Item, ResPath Path)> Snapshots = new();
    public readonly List<EntityUid> Cargo = new();
    public readonly List<ResPath> Reserves = new();
    public readonly Guid ReserveId = Guid.NewGuid();
}

public sealed partial class PveRaidSystem : EntitySystem
{
    [Dependency] private readonly PveStashSystem _stash = default!;
    [Dependency] private readonly GameTicker _ticker = default!;
    [Dependency] private readonly MindSystem _minds = default!;
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly MapLoaderSystem _loader = default!;
    [Dependency] private readonly SharedMapSystem _maps = default!;

    [Dependency] private readonly SharedParaDropSystem _drops = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly SharedContainerSystem _containers = default!;
    [Dependency] private readonly SharedBuckleSystem _buckle = default!;
    [Dependency] private readonly MobStateSystem _mobs = default!;
    [Dependency] private readonly ShuttleSystem _shuttles = default!;
    [Dependency] private readonly SharedDoorSystem _doors = default!;
    [Dependency] private readonly TurfSystem _turf = default!;

    public override void Initialize()
    {
        InitializeSquads();
        InitRooms();
        SubscribeLocalEvent<PveFieldTargetComponent, Content.Shared.Interaction.InteractHandEvent>(OnFieldHand);
        SubscribeLocalEvent<PveFieldTargetComponent, Content.Shared.Interaction.InteractUsingEvent>(OnFieldTool);
        SubscribeLocalEvent<PostGameMapLoad>(ReadTemplates);
        SubscribeLocalEvent<PveTerminalComponent, PveSelect>(OnSelect);
        SubscribeLocalEvent<PveStrikeTargetComponent, DestructionEventArgs>(OnTargetDestroyed);
        SubscribeLocalEvent<PveHunterComponent, MobStateChangedEvent>(OnHunterState);
        SubscribeLocalEvent<PveHunterComponent, NPCSteeringEvent>(AvoidFire);
        SubscribeLocalEvent<PveHunterComponent, Content.Shared.Damage.DamageChangedEvent>(OnGuardHit);
    }

    private bool CanTravel(EntityUid marine) => HasComp<ActorComponent>(marine) &&
        HasComp<HumanoidAppearanceComponent>(marine) && _mobs.IsAlive(marine) &&
        !_containers.IsEntityInContainer(marine) && !_buckle.IsBuckled(marine) &&
        !HasComp<SkyFallingComponent>(marine) && !HasComp<ParaDroppingComponent>(marine);

    private bool ClearTile(EntityCoordinates site) =>
        _turf.TryGetTileRef(site, out var tile) && tile.Value.GridUid == site.EntityId &&
        !_turf.IsSpace(tile.Value) && !_turf.IsTileBlocked(tile.Value, CollisionGroup.MobMask);

    public bool TryDeploy(EntityUid marine, out EntityUid raid, bool checkOnly = false)
    {
        raid = default;
        if (Transform(marine).MapUid is not { } hub || !HasComp<PveHubMapComponent>(hub))
            return false;

        _squads.TryGetValue(marine, out var squad);
        if (squad != null && (squad.Deployed || squad.Members[0] != marine || !squad.Ready.SetEquals(squad.Members)))
            return false;

        List<EntityUid> members = squad?.Members ?? [marine];
        foreach (var member in members)
        {
            if (!InDropship(member, Transform(marine).ParentUid) || Transform(member).MapUid != hub)
                return false;
        }

        var quest = squad?.Quest ?? QuickQuest;
        if (!CanAccept(quest, members))
            return false;
        if (checkOnly)
            return true;
        var colony = quest.Scenario == PveScenario.Colony;
        if (!TryStart(hub, out var root, colony, stream: true))
            return false;

        var state = Comp<PveRaidMapComponent>(root);
        var landings = new EntityCoordinates[members.Count];
        for (var i = 0; i < members.Count; i++)
        {
            landings[i] = new EntityCoordinates(root, 8.5f - 2 * (i % 2), 8.5f - 2 * (i / 2));
            if (!ClearTile(landings[i]))
            {
                TryEnd(root);
                return false;
            }
            state.Homes.Add(members[i], Transform(members[i]).Coordinates);
            state.Accounts.Add(members[i], Comp<ActorComponent>(members[i]).PlayerSession.UserId);
        }

        if (!StartQuest(root, state, quest))
        {
            TryEnd(root);
            return false;
        }

        if (!_stash.Reserve(state))
        {
            _stash.Settle(state);
            TryEnd(root);
            Notify(members, Loc.GetString("cmd-pvestash-blocked"));
            return false;
        }
        StartPolicies(state);
        if (colony || quest.Scenario == PveScenario.Ambush)
        {
            foreach (var landing in landings)
                Spawn("RMCWeaponRifleM54CStripped", landing);
        }
        if (colony)
            state.Placement = 0;
        else if (quest.Scenario == PveScenario.Ambush)
        {
            foreach (var x in new[] { 4.5f, 11.5f })
            {
                Spawn("RMCCrateAmmo", new EntityCoordinates(root, x, 5.5f));
                Spawn("RMCCrateGreen", new EntityCoordinates(root, x, 10.5f));
            }
            state.AmbushAt = _timing.CurTime + TimeSpan.FromSeconds(12);
        }
        Notify(members, Loc.GetString(quest.Briefing));
        if (quest.Bonuses.Count > 0)
        {
            var orders = Loc.GetString("pve-field-orders", ("orders", BonusText(quest)));
            foreach (var (member, account) in state.Accounts)
                Notify([member], state.Mentors.Contains(account.UserId)
                    ? Loc.GetString("pve-mentor-terms", ("pay", $"${quest.MentorReward}")) : orders);
        }

        state.Home = state.Homes[marine];
        squad ??= _squads[marine] = new Squad(marine, quest);
        squad.Deployed = true;
        squad.Ready.Clear();
        squad.Invitations.Clear();
        state.Squad = squad;
        for (var i = 0; i < members.Count; i++)
        {
            // Clear the parachute wherever the fall ends, or the marine can never deploy again.
            var chute = AddComp<ParaDroppableComponent>(members[i]);
            chute.RemoveComponentAfterDrop = true;
            _drops.StartParaDrop(members[i], landings[i], chute);
        }
        raid = root;
        return true;
    }

    public bool TryCall(EntityUid marine, bool checkOnly = false)
    {
        var xform = Transform(marine);
        if (!CanTravel(marine) || xform.MapUid is not { } root || xform.ParentUid != root ||
            !TryComp(root, out PveRaidMapComponent? raid) || raid.Closed || !raid.Homes.ContainsKey(marine) || Exists(raid.Alamo) ||
            Vector2.DistanceSquared(xform.LocalPosition, new Vector2(8.5f, 15.5f)) > 4)
            return false;

        if (checkOnly)
            return true;
        // The tail fins sit in the two recesses flanking the centre gate.
        if (!LoadShip(xform.MapID, out var ship, raid.HangarDoors.Count > 0))
            return false;
        _shuttles.Disable(ship);
        var children = Transform(ship).ChildEnumerator;
        while (children.MoveNext(out var child))
        {
            if (MetaData(child).EntityPrototype?.ID != "CMAlamoDoorAft" || !_doors.TryOpenAndBolt(child))
                continue;

            Spawn("PveReturn", new EntityCoordinates(ship, -0.5f, -2.5f));
            Spawn("PveMedicalBerth", new EntityCoordinates(ship, MedicalBay));
            raid.Alamo = ship;
            foreach (var door in raid.HangarDoors)
                _doors.StartOpening(door);
            Notify(raid.Homes.Keys, Loc.GetString("cmd-pveraid-board"));
            return true;
        }

        Del(ship);
        return false;
    }

    private static bool InCabin(TransformComponent xform) =>
        xform.LocalPosition is { X: >= -1 and < 2, Y: >= -4 and < 4 };

    private bool InReturnAisle(EntityUid member, EntityUid ship)
    {
        var passenger = Transform(member);
        return passenger.ParentUid == ship && InCabin(passenger) && !_buckle.IsBuckled(member);
    }

    private void CollectCargo(EntityUid ship, List<EntityUid> cargo)
    {
        // Only record cargo roots. Contents of a carried bag travel with their parent.
        var children = Transform(ship).ChildEnumerator;
        while (children.MoveNext(out var child))
        {
            var xform = Transform(child);
            if (MetaData(child).EntityPrototype?.ID == "RMCDropshipStorageCompartment" &&
                TryComp(child, out StorageComponent? locker))
                cargo.AddRange(locker.Container.ContainedEntities);
            else if (!xform.Anchored && HasComp<ItemComponent>(child) && InCabin(xform) &&
                     !(HasComp<Content.Shared.Foldable.DeployFoldableComponent>(child) &&
                       TryComp(child, out Content.Shared.Foldable.FoldableComponent? fold) && !fold.IsFolded))
                cargo.Add(child);
        }
    }

    public bool TryReturn(EntityUid marine, bool checkOnly = false)
    {
        if (!CanTravel(marine) || Transform(marine).MapUid is not { } root ||
            !TryComp(root, out PveRaidMapComponent? raid) || !raid.Homes.ContainsKey(marine) ||
            raid.Closed || raid.Transit != null || raid.Alamo is not { } ship || !InReturnAisle(marine, ship) ||
            !raid.Home.IsValid(EntityManager) || !HasComp<PveHubMapComponent>(Transform(raid.Home.EntityId).MapUid))
            return false;

        // A session visiting a ghost is not a disconnect. Check the original account.
        RefreshConnections(raid);
        EntityUid? patient = null;
        foreach (var member in raid.Homes.Keys)
        {
            if (!Exists(member) || InReturnAisle(member, ship))
                continue;
            if (MedicalStatus(member, ship) != null)
            {
                if (patient != null)
                    return false;
                patient = member;
            }
            else if (MustWait(root, raid, member))
                return false;
        }
        if (HasUnlistedPassenger(raid, ship))
            return false;
        if (checkOnly)
            return true;
        foreach (var member in raid.Tags.Keys)
        {
            if (!Exists(member) || !_mobs.IsDead(member) || !BodyInAisle(member, ship))
                continue;
            var carrier = Transform(member).ParentUid;
            if (carrier != ship && !UnloadCarrier(member, Transform(carrier).Coordinates))
                return false;
        }
        if (patient is { } admitted && !UnloadCarrier(admitted, new EntityCoordinates(ship, MedicalBay)))
            return false;
        raid.Patient = patient;
        CloseRoster(root, raid, ship);

        CollectCargo(ship, raid.Cargo);

        // Keep the actual ship and manifest together, isolated from other flights.
        var transit = _maps.CreateMap();
        raid.Transit = transit;
        raid.Arrival = _timing.CurTime + TimeSpan.FromSeconds(5);
        _transform.SetCoordinates(ship, new EntityCoordinates(transit, Vector2.Zero));
        RefreshParty(transit, raid);
        RecoveryPay(raid, marine);
        _maps.SetPaused(transit, true);
        Notify(raid.Homes.Keys, Loc.GetString("cmd-pveraid-flight"));
        return true;
    }

    private void RefreshConnections(PveRaidMapComponent raid)
    {
        foreach (var (member, user) in raid.Accounts)
        {
            if (_players.TryGetSessionById(user, out _))
                raid.Disconnected.Remove(member);
            else if (raid.Disconnected.TryAdd(member, _timing.CurTime + TimeSpan.FromSeconds(30)))
                Notify(raid.Homes.Keys, Loc.GetString("cmd-pveraid-disconnected"));
        }
    }

    // A disconnected or dead player's body keeps its mind. Ghosting out of a living body does not.
    private bool Abandoned(EntityUid member) => !TryComp(member, out MindContainerComponent? mind) || !mind.HasMind;

    // Observers and ghosts have no other way back: the respawn command is admin-only.
    public bool TryLobby(ICommonSession player)
    {
        if (_ticker.RunLevel != GameRunLevel.InRound || _ticker.CurrentPreset?.ID != "RMCPvE" ||
            player.AttachedEntity is not { } ghost || !HasComp<GhostComponent>(ghost))
            return false;

        if (_minds.TryGetMind(player.UserId, out var id, out var mind) && mind.VisitingEntity != null)
        {
            // An admin ghost still owns a living marine.
            if (mind.OwnedEntity is { } body && !_mobs.IsDead(body))
                return false;
            _minds.UnVisit(id.Value);
        }
        _ticker.Respawn(player);
        return true;
    }

    // The fall starts on the hub, so a marine still heading for the sector counts as present.
    private bool InSector(EntityUid root, EntityUid member) => Transform(member).MapUid == root ||
        TryComp(member, out SkyFallingComponent? fall) && fall.TargetCoordinates?.EntityId == root;

    private bool MustWait(EntityUid root, PveRaidMapComponent raid, EntityUid member) =>
        Exists(member) && InSector(root, member) && !_mobs.IsDead(member) && !Abandoned(member) &&
        (!raid.Disconnected.TryGetValue(member, out var deadline) || _timing.CurTime < deadline);

    private bool HasSurvivors(EntityUid root, PveRaidMapComponent raid)
    {
        foreach (var member in raid.Accounts.Keys)
        {
            if (MustWait(root, raid, member))
                return true;
        }
        return false;
    }

    private void CloseRoster(EntityUid root, PveRaidMapComponent raid, EntityUid? ship)
    {
        raid.Closed = true;
        if (ship == null && raid.Squad is { } squad)
        {
            foreach (var member in squad.Members)
            {
                _squads.Remove(member);
                ClearParty(member);
            }
            raid.Squad = null;
        }
        StopPatrols(raid);
        foreach (var (member, user) in raid.Accounts)
        {
            var present = Exists(member);
            var dead = !present || _mobs.IsDead(member);
            if (present && ship != null && Transform(member).GridUid == ship)
            {
                if (dead && TryComp(member, out PullableComponent? tow))
                    _pulling.TryStopPull(member, tow);
                if (_buckle.IsBuckled(member))
                    _buckle.Unbuckle(member, null);
                if (Transform(member).ParentUid != ship || !InCabin(Transform(member)))
                {
                    var landing = new EntityCoordinates(root, 8.5f, 15.5f);
                    if (_containers.TryGetContainingContainer(member, out var container))
                        _containers.Remove(member, container, force: true, destination: landing);
                    else
                        _transform.SetCoordinates(member, landing);
                }
                else if (!dead && !Abandoned(member))
                    continue;
            }

            // Never detach a new character or a mind transferred outside this raid.
            if (!_minds.TryGetMind(user, out var id, out var mind) || mind.OwnedEntity is not { } owned ||
                Transform(owned).MapUid != root || owned != member && !HasComp<GhostComponent>(owned))
                continue;

            var result = dead ? "cmd-pveraid-dead" : "cmd-pveraid-missing";
            Notify(raid.Homes.Keys, Loc.GetString(result, ("name", mind.CharacterName ?? user.ToString())));
            if (mind.VisitingEntity != null)
                _minds.UnVisit(id.Value);
            if (_players.TryGetSessionById(user, out var session))
                _ticker.Respawn(session);
            else
                _minds.WipeMind(id.Value);
        }
    }

    public override void Update(float frameTime)
    {
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        ProcessFlight();
        var refresh = _timing.CurTime >= _nextBriefing;
        if (refresh)
        {
            _nextBriefing = _timing.CurTime + TimeSpan.FromSeconds(1);
            RefreshPanels();
        }
        List<EntityUid>? finished = null;
        var raids = EntityQueryEnumerator<PveRaidMapComponent>();
        while (raids.MoveNext(out var root, out var raid))
        {
            if (raid.Closed && Transform(root).ChildCount > CleanupBatch)
                TrimMap(root, start);
            if (raid.Transit is not { } transit)
            {
                if (raid.Accounts.Count == 0)
                    continue;
                if (!raid.Closed)
                {
                    RefreshConnections(raid);
                    RefreshParty(root, raid);
                    if (HasSurvivors(root, raid))
                    {
                        if (refresh)
                        {
                            TrackItems(raid);
                            UpdateTransmission(root, raid);
                        }
                        if (raid.Placement >= 0)
                            Populate(root, raid, start, frameTime);
                        if (raid.Placement < 0 && raid.Patrols.Count > 0 && _timing.CurTime >= raid.NextScan)
                            UpdatePatrols(root, raid);
                        if (raid.AmbushAt is { } time && _timing.CurTime >= time)
                        {
                            raid.AmbushAt = null;
                            StartPatrols(root, raid);
                            Notify(raid.Homes.Keys, Loc.GetString("cmd-pveraid-contact"));
                        }
                        continue;
                    }
                    CloseRoster(root, raid, null);
                    RecoveryPay(raid, null);
                    if (raid.Compensation.Count == 0)
                        _stash.Settle(raid);
                }
                // A wipe has no return flight, but the same durable pay marker covers its claims.
                if (raid.Compensation.Count > 0)
                {
                    if (_timing.CurTime < raid.Arrival)
                        continue;
                    raid.Unloading = raid.Unloading || _stash.SaveDelivery(raid, root);
                    if (!raid.Unloading || !_stash.DeliverPay(raid.ReserveId))
                    {
                        raid.Arrival = _timing.CurTime + TimeSpan.FromSeconds(5);
                        continue;
                    }
                    _stash.FinishDelivery(raid.ReserveId);
                    raid.Compensation.Clear();
                }
                if (Transform(root).ChildCount <= CleanupBatch)
                    (finished ??= new()).Add(root);
                continue;
            }

            RefreshParty(transit, raid);
            if (_timing.CurTime < raid.Arrival || !WithinBudget(start) ||
                !raid.Home.IsValid(EntityManager) || !HasComp<PveHubMapComponent>(Transform(raid.Home.EntityId).MapUid))
                continue;

            if (!raid.Unloading)
            {
                _maps.SetPaused(transit, false);
                if (raid.Snapshots.Count == 0)
                {
                    // Cargo lost in flight must not fail every save and strand the crew.
                    raid.Cargo.RemoveAll(item => !Exists(item) || Transform(item).MapUid != transit);
                    PrepareReward(raid);
                }
                var saved = _stash.SaveDelivery(raid, transit);
                _maps.SetPaused(transit, true);
                if (!saved)
                {
                    raid.Snapshots.Clear();
                    raid.Arrival = _timing.CurTime + TimeSpan.FromSeconds(5);
                    Notify(raid.Homes.Keys, Loc.GetString("cmd-pveraid-retry"));
                    continue;
                }
                raid.Unloading = raid.Snapshots.Count == 0;
                continue;
            }
            if ((raid.Payout > 0 || raid.Compensation.Count > 0) && !_stash.DeliverPay(raid.ReserveId))
            {
                raid.Arrival = _timing.CurTime + TimeSpan.FromSeconds(5);
                Notify(raid.Homes.Keys, Loc.GetString("cmd-pveraid-retry"));
                continue;
            }
            _maps.SetPaused(transit, false);
            foreach (var item in raid.Cargo)
            {
                if (!Exists(item) || Transform(item).MapUid != transit)
                    continue;

                if (_containers.TryGetContainingContainer(item, out var container))
                    _containers.Remove(item, container, force: true, destination: raid.Home);
                else
                    _transform.SetCoordinates(item, raid.Home);
            }

            foreach (var (member, home) in raid.Homes)
            {
                if (Exists(member) && Transform(member).MapUid == transit)
                {
                    var destination = home.IsValid(EntityManager) ? home : raid.Home;
                    if (member == raid.Patient && !_mobs.IsDead(member))
                    {
                        destination = new EntityCoordinates(raid.Home.EntityId, 40.5f, 19.5f);
                        _medical.PerformRejuvenate(member);
                        Notify(raid.Homes.Keys, Loc.GetString("pve-evac-admitted", ("name", Name(member))));
                    }
                    _transform.SetCoordinates(member, destination);
                }
            }

            if (raid.Cargo.Exists(item => Exists(item) && Transform(item).MapUid == transit) || Occupied(transit))
                continue;

            _stash.FinishDelivery(raid.ReserveId);
            Debrief(raid);
            raid.Compensation.Clear();

            raid.Transit = null;
            Del(transit);
        }
        // Never skip a later flight's landing guard by deleting a map during enumeration.
        if (finished == null)
            return;
        foreach (var map in finished)
        {
            if (!WithinBudget(start) || TryEnd(map))
                break;
        }
    }

    // The map root identifies one live raid. Never persist its EntityUid across restarts.
    public bool TryStart(EntityUid hub, out EntityUid raid, bool colony = false) =>
        TryStart(hub, out raid, colony, stream: false);

    private bool TryStart(EntityUid hub, out EntityUid raid, bool colony, bool stream)
    {
        raid = default;
        if (!HasComp<PveHubMapComponent>(hub))
            return false;

        EntityUid root;
        if (colony && stream)
        {
            if (!LoadTerrain(out root))
                return false;
        }
        else if (_loader.TryLoadMap(new ResPath(colony ? ColonyPath : "/Maps/_RMCPvE/raid.yml"), out var map, out _))
            root = map.Value.Owner;
        else
            return false;

        try
        {
            var state = AddComp<PveRaidMapComponent>(root);
            _maps.InitializeMap(root);
            if (colony)
            {
                // Keep marines out of the landing footprint until the ship is in place.
                for (var x = 7; x <= 9; x++)
                    state.HangarDoors.Add(Spawn("PveHangarDoor", new EntityCoordinates(root, x + 0.5f, 15.5f)));
            }
            Spawn("PveCall", new EntityCoordinates(root, 7.5f, 13.5f));
            raid = root;
            return true;
        }
        catch
        {
            Del(root);
            throw;
        }
    }

    public bool TryEnd(EntityUid raid)
    {
        if (!TryComp(raid, out PveRaidMapComponent? state) || state.Transit != null || HasComp<PveHubMapComponent>(raid))
            return false;

        // During the initial fall the player is still on the hub map.
        var incoming = AllEntityQuery<SkyFallingComponent>();
        while (incoming.MoveNext(out _, out var fall))
        {
            if (fall.TargetCoordinates?.EntityId == raid)
                return false;
        }

        if (Occupied(raid))
            return false;

        var closed = state.Closed;
        Del(raid);
        // Give background GC a head start only after the last large raid wave has departed.
        if (closed && Count<PveRaidMapComponent>() == 0 && GC.GetTotalMemory(false) > 1536L * 1024 * 1024)
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Default, blocking: false, compacting: false);
        return true;
    }

    private bool Occupied(EntityUid raid)
    {
        // A disconnected player's body still owns a mind. Spectating ghosts move to the hub when the map is deleted.
        var minds = AllEntityQuery<MindContainerComponent, TransformComponent>();
        while (minds.MoveNext(out var uid, out var mind, out var transform))
        {
            if (transform.MapUid == raid && mind.HasMind && !HasComp<GhostComponent>(uid))
                return true;
        }

        var actors = AllEntityQuery<ActorComponent, TransformComponent>();
        while (actors.MoveNext(out var uid, out _, out var actorTransform))
        {
            if (actorTransform.MapUid == raid && !HasComp<GhostComponent>(uid))
                return true;
        }

        return false;
    }
}
