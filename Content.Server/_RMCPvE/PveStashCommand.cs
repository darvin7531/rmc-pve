using System.Collections.Generic;
using System.IO;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.Markdown;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.Markdown.Sequence;
using Robust.Shared.Serialization.Markdown.Value;
using System.Linq;
using Content.Server._RMC14.Trigger;
using Content.Server.Power.Components;
using Content.Shared._RMC14.Barricade;
using Content.Shared._RMC14.Weapons.Ranged.Ammo.BulletBox;
using Content.Shared.GameTicking;
using Content.Shared.Explosion.Components;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Containers;
using Content.Shared._RMCPvE;
using Content.Shared.Actions;
using Content.Shared.Actions.Components;
using Content.Shared.Administration;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Inventory;
using Content.Shared.Item.ItemToggle.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared._RMC14.ParaDrop;
using Content.Shared.Stacks;
using Content.Server.Stack;
using Content.Shared.Storage;
using Content.Shared.Weapons.Ranged.Events;
using Robust.Shared.Audio.Components;
using Robust.Shared.Console;
using Robust.Shared.Map;
using Robust.Shared.ContentPack;
using Robust.Shared.EntitySerialization;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Utility;

namespace Content.Server._RMCPvE;

[AnyCommand]
public sealed class PveStashCommand : IConsoleCommand
{
    public string Command => "pvestash";
    public string Description => Loc.GetString("cmd-pvestash-desc");
    public string Help => Loc.GetString("cmd-pvestash-help");

    public void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (shell.Player?.AttachedEntity is not { } user || args.Length == 0)
        {
            shell.WriteError(Help);
            return;
        }

        var stash = IoCManager.Resolve<IEntityManager>().System<PveStashSystem>();
        if (!stash.Execute(user, args, shell.Player, text => shell.WriteLine(text)))
            shell.WriteError(Loc.GetString("cmd-pvestash-failed"));
    }
}

public sealed partial class PveStashSystem : EntitySystem
{
    [Dependency] private readonly StackSystem _stacks = default!;
    [Dependency] private readonly SharedActionsSystem _actions = default!;
    [Dependency] private readonly IResourceManager _resources = default!;
    [Dependency] private readonly SharedSolutionContainerSystem _solutions = default!;
    [Dependency] private readonly InventorySystem _inventory = default!;
    [Dependency] private readonly SharedHandsSystem _hands = default!;
    [Dependency] private readonly MobStateSystem _mobs = default!;
    [Dependency] private readonly MapLoaderSystem _loader = default!;

    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly SharedContainerSystem _containers = default!;
    private IWritableDirProvider Files => _resources.UserData;
    private readonly Dictionary<EntityUid, ResPath> _withdrawn = new();
    private readonly HashSet<EntityUid> _issued = new();
    private readonly HashSet<Guid> _active = new();

    // UserData only accepts approved extensions. Keep reading pre-298.0.5 saves.
    private static ResPath Marker(Guid raid) => new($"/pve-stash/{raid:N}.dat");

    public override void Initialize()
    {
        SubscribeLocalEvent<PlayerSpawnCompleteEvent>(RestoreDeliveries);
        EntityManager.EntityDeleted += Forget;
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ => _active.Clear());
    }

    public override void Shutdown() => EntityManager.EntityDeleted -= Forget;

    private void Forget(Entity<MetaDataComponent> entity)
    {
        _withdrawn.Remove(entity.Owner);
        _issued.Remove(entity.Owner);
    }

    private IEnumerable<EntityUid> Equipment(EntityUid user)
    {
        foreach (var held in _hands.EnumerateHeld(user))
            yield return held;
        var slots = _inventory.GetSlotEnumerator(user);
        while (slots.NextItem(out var item))
            yield return item;
    }

    internal List<Entity<StackComponent>> Cash(EntityUid user)
    {
        var found = new List<Entity<StackComponent>>();
        void Search(EntityUid item)
        {
            if (TryComp(item, out StackComponent? stack) && stack.StackTypeId == "Dollar" && !stack.Unlimited)
                found.Add((item, stack));
            if (TryComp(item, out StorageComponent? storage))
            {
                foreach (var child in storage.Container.ContainedEntities)
                    Search(child);
            }
        }
        foreach (var item in Equipment(user))
            Search(item);
        return found;
    }

    private void MarkIssued(EntityUid item)
    {
        _issued.Add(item);
        if (TryComp(item, out StorageComponent? storage))
        {
            foreach (var child in storage.Container.ContainedEntities)
                MarkIssued(child);
        }
    }

    private void QueuePersonal(PveRaidMapComponent raid, EntityUid item, Guid owner, ResPath directory)
    {
        // Never duplicate a starter bag or save a second copy of its contents.
        if (!_issued.Contains(item) && Supported(item) &&
            (!TryComp(item, out StorageComponent? bag) ||
             !bag.Container.ContainedEntities.Any(child => _issued.Contains(child) || _withdrawn.ContainsKey(child))))
        {
            var key = _withdrawn.TryGetValue(item, out var original)
                ? $"{original.Directory.Filename}.{original.FilenameWithoutExtension}"
                : $"{owner:N}.{Guid.NewGuid():N}";
            raid.Snapshots.Enqueue((item, directory / $"{key}.sav"));
            return;
        }

        if (TryComp(item, out StorageComponent? storage))
        {
            foreach (var child in storage.Container.ContainedEntities)
                QueuePersonal(raid, child, owner, directory);
        }
    }

    // Crash recovery snapshots are independent of paid item insurance.
    internal bool Reserve(PveRaidMapComponent raid)
    {
        try
        {
            foreach (var (item, path) in _withdrawn)
            {
                var holder = item;
                while (_containers.TryGetContainingContainer(holder, out var container))
                {
                    holder = container.Owner;
                    if (_withdrawn.ContainsKey(holder))
                        break; // The outer snapshot already includes its contents.
                }
                if (!raid.Accounts.ContainsKey(holder))
                    continue;

                var reserve = path.WithExtension($"{raid.ReserveId:N}.sav");
                if (!Supported(item) || !Save(item, reserve))
                    return false;
                raid.Reserves.Add(reserve);
            }

            // Publish only after every account's snapshot has been closed on disk.
            if (raid.Reserves.Count > 0)
            {
                using var marker = Files.Open(Marker(raid.ReserveId), FileMode.CreateNew);
                _active.Add(raid.ReserveId);
            }
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Cannot reserve PvE gear: {e}");
            return false;
        }
    }

    private static ResPath QuestHistory(Guid owner) => new($"/pve-quests/{owner:N}");
    internal bool Completed(Guid owner, string quest) => Files.Exists(QuestHistory(owner) / $"{quest}.dat");

    private static ResPath Delivery(Guid id) => Marker(id).WithExtension("txt");
    private static ResPath CargoDir(Guid id) => Marker(id).WithExtension("bin");

    // A snapshot is one indivisible item tree. Keep the pre-drop marker until every tree is durable.
    internal bool SaveDelivery(PveRaidMapComponent raid, EntityUid transit)
    {
        var id = raid.ReserveId;
        try
        {
            var directory = CargoDir(id);
            if (raid.Snapshots.Count == 0)
            {
                if (Files.IsDir(directory))
                    Files.Delete(directory);
                for (var i = 0; i < raid.Cargo.Count; i++)
                    raid.Snapshots.Enqueue((raid.Cargo[i], directory / $"{i}.yml"));
                foreach (var (member, account) in raid.Accounts)
                {
                    if (raid.Transit == null || !Exists(member) || Transform(member).MapUid != transit || _mobs.IsDead(member))
                        continue;
                    foreach (var equipment in Equipment(member))
                        QueuePersonal(raid, equipment, account.UserId, directory);
                }
            }

            if (raid.Snapshots.TryDequeue(out var snapshot))
            {
                if (!Exists(snapshot.Item) || Transform(snapshot.Item).MapUid != transit || !Save(snapshot.Item, snapshot.Path))
                    return false;
                if (raid.Snapshots.Count != 0)
                    return true;
            }
            var survivors = raid.Accounts.Where(p => raid.Transit != null && Exists(p.Key) &&
                    Transform(p.Key).MapUid == transit && !_mobs.IsDead(p.Key))
                .Select(p => p.Value.UserId).ToHashSet();
            var owners = survivors.Union(raid.Compensation.Keys).ToArray();
            // One committed stack per account. Recovery alone never grants quest credit.
            foreach (var owner in owners)
            {
                var reward = survivors.Contains(owner) ? PveRaidSystem.PayoutFor(raid, owner, raid.Payout) : 0;
                var pay = reward + raid.Compensation.GetValueOrDefault(owner);
                if (pay <= 0)
                    continue;
                var cash = _stacks.Spawn(pay, "Dollar", new EntityCoordinates(transit, 0, 0));
                try
                {
                    if (!Save(cash, directory / $"{owner:N}.{id:N}.sav"))
                        return false;
                    if (reward > 0 && !raid.Mentors.Contains(owner))
                        Files.WriteAllText(directory / $"{owner:N}.{raid.Quest.ID}.dat", id.ToString("N"));
                }
                finally
                {
                    Del(cash);
                }
            }
            if (!Files.IsDir(directory))
            {
                Settle(raid);
                return true;
            }
            Files.WriteAllText(directory / "manifest", $"{raid.Cargo.Count}\n{string.Join("\n", owners.Select(owner => owner.ToString("N")))}");

            // One rename switches recovery from the pre-drop gear to the whole shipment.
            if (raid.Reserves.Count > 0)
                Files.Rename(Marker(id), Delivery(id));
            else
            {
                using var marker = Files.Open(Delivery(id), FileMode.CreateNew);
            }
            _active.Add(id);
            foreach (var path in raid.Reserves)
                DeleteSnapshot(path);
            raid.Reserves.Clear();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"PvE delivery {id:N} delayed: {e.Message}");
            return false;
        }
    }

    // A raid ID is unique to this trip. Other .sav files restore equipment only after a crash.
    internal bool DeliverPay(Guid id)
    {
        try
        {
            DeliverPersonal(CargoDir(id), $".{id:N}.sav");
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"PvE pay {id:N} delayed: {e.Message}");
            return false;
        }
    }

    private void DeliverPersonal(ResPath cargoDir, string suffix)
    {
        // Rename, never copy: a second crash resumes with only the files still pending.
        foreach (var file in Files.DirectoryEntries(cargoDir).ToArray())
        {
            if (!file.EndsWith(suffix, StringComparison.Ordinal))
                continue;
            if (file.Split('.') is not [var owner, var key, _] || !Guid.TryParseExact(owner, "N", out _) ||
                !Guid.TryParseExact(key, "N", out _))
                throw new IOException("Invalid passenger manifest entry");
            var stash = cargoDir.Directory / owner;
            Files.CreateDir(stash);
            var target = stash / $"{key}.yml";
            if (Files.Exists(target))
                throw new IOException($"Conflicting stash entry {key}");
            Files.Rename(cargoDir / file, target);
        }

        // Record completion after the payment. A retry or a repeatable quest keeps the first receipt.
        foreach (var file in Files.DirectoryEntries(cargoDir).ToArray())
        {
            if (!file.EndsWith(".dat", StringComparison.Ordinal))
                continue;
            if (file.Split('.') is not [var owner, var quest, _] || !Guid.TryParseExact(owner, "N", out var account) ||
                quest.Length == 0 || !quest.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))
                throw new IOException("Invalid quest receipt");
            if (Completed(account, quest))
                continue;
            var history = QuestHistory(account);
            Files.CreateDir(history);
            Files.Rename(cargoDir / file, history / $"{quest}.dat");
        }
    }

    internal void FinishDelivery(Guid id, bool legacy = false)
    {
        if (!_active.Contains(id))
            return;
        Files.Delete(legacy ? Marker(id).WithExtension("delivery") : Delivery(id));
        _active.Remove(id);
        DeleteSnapshot(legacy ? Marker(id).WithExtension("cargo") : CargoDir(id));
    }

    private void RestoreDeliveries(PlayerSpawnCompleteEvent ev)
    {
        var hub = Transform(ev.Mob);
        var directory = new ResPath("/pve-stash");
        if (!HasComp<PveHubMapComponent>(hub.MapUid))
            return;
        foreach (var item in Equipment(ev.Mob))
            MarkIssued(item);
        if (!Files.IsDir(directory))
            return;

        foreach (var name in Files.DirectoryEntries(directory).ToArray())
        {
            var legacy = name.EndsWith(".delivery", StringComparison.Ordinal);
            if ((!legacy && !name.EndsWith(".txt", StringComparison.Ordinal)) ||
                !Guid.TryParseExact(Path.GetFileNameWithoutExtension(name), "N", out var id) || !_active.Add(id))
                continue;

            var cargoDir = legacy ? Marker(id).WithExtension("cargo") : CargoDir(id);
            var cargo = new List<EntityUid>();
            try
            {
                var manifest = Files.ReadAllText(cargoDir / "manifest").Split('\n');
                if (!manifest.Skip(1).Contains(ev.Player.UserId.UserId.ToString("N")) ||
                    !int.TryParse(manifest[0], out var count) || count < 0)
                    continue;
                for (var i = 0; i < count; i++)
                {
                    if (!_loader.TryLoadEntity(cargoDir / $"{i}.yml", out var item))
                        break;
                    cargo.Add(item.Value.Owner);
                }
                if (cargo.Count != count)
                    continue;

                DeliverPersonal(cargoDir, legacy ? ".personal" : ".sav");
                foreach (var item in cargo)
                    _transform.SetCoordinates(item, hub.Coordinates);
                FinishDelivery(id, legacy);
                cargo.Clear();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Warning($"PvE delivery {id:N} remains pending: {e.Message}");
            }
            finally
            {
                foreach (var item in cargo)
                    Del(item);
                _active.Remove(id);
            }
        }
    }

    internal void Settle(PveRaidMapComponent raid)
    {
        if (raid.Reserves.Count == 0)
            return;

        // One unlink commits the whole raid. Leftover snapshots cannot pay out.
        Files.Delete(Marker(raid.ReserveId));
        _active.Remove(raid.ReserveId);
        foreach (var path in raid.Reserves)
            DeleteSnapshot(path);
        raid.Reserves.Clear();
    }

    private void DeleteSnapshot(ResPath path)
    {
        try
        {
            Files.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"PvE snapshot cleanup deferred: {e.Message}");
        }
    }

    private HashSet<Guid> Recover(ResPath directory, Action<string> report)
    {
        var blocked = new HashSet<Guid>();
        if (!Files.IsDir(directory))
            return blocked;

        foreach (var name in Files.DirectoryEntries(directory).ToArray())
        {
            var legacy = name.EndsWith(".raid", StringComparison.Ordinal);
            if (!legacy && !name.EndsWith(".sav", StringComparison.Ordinal))
                continue;
            var parts = name.Split('.');
            if ((parts.Length != 3 && !(legacy && parts.Length == 2)) || !Guid.TryParseExact(parts[0], "N", out var id))
                continue;
            var reserve = directory / name;
            if (parts.Length == 3)
            {
                if (!Guid.TryParseExact(parts[1], "N", out var raid))
                {
                    blocked.Add(id);
                    continue;
                }
                var marker = legacy ? Marker(raid).WithExtension("open") : Marker(raid);
                if (_active.Contains(raid) || Files.IsDir(marker))
                {
                    blocked.Add(id);
                    continue;
                }
                if (!Files.Exists(marker))
                {
                    if (!Files.IsDir(reserve))
                        DeleteSnapshot(reserve);
                    continue;
                }
            }
            // Legacy <item>.raid snapshots predate the shared commit marker.
            var target = directory / $"{id:N}.yml";
            if (Files.Exists(target) || Files.IsDir(reserve))
            {
                blocked.Add(id);
                report(Loc.GetString("cmd-pvestash-review", ("id", id.ToString("N"))));
                continue;
            }
            Files.Rename(reserve, target);
            report(Loc.GetString("cmd-pvestash-recovered", ("id", id.ToString("N"))));
        }
        return blocked;
    }

    internal bool Execute(EntityUid user, string[] args, Robust.Shared.Player.ICommonSession? session,
        Action<string> report, Action<Guid, EntityPrototype?, string>? list = null)
    {
        if (!HasComp<PveHubMapComponent>(Transform(user).MapUid) || HasComp<ParaDroppingComponent>(user) ||
            HasComp<SkyFallingComponent>(user) ||
            !_mobs.IsAlive(user) || !TryComp(user, out Robust.Shared.Player.ActorComponent? actor) ||
            actor.PlayerSession != session)
            return false;

        var directory = new ResPath($"/pve-stash/{actor.PlayerSession.UserId.UserId:N}");
        try
        {
            var blocked = Recover(directory, report);
            switch (args)
            {
                case ["list"]:
                    var found = false;
                    if (Files.IsDir(directory))
                    {
                        foreach (var name in Files.DirectoryEntries(directory))
                        {
                            if (!name.EndsWith(".yml", StringComparison.Ordinal) ||
                                !Guid.TryParseExact(Path.GetFileNameWithoutExtension(name), "N", out var key))
                                continue;

                            if (blocked.Contains(key))
                                continue;
                            if (list == null)
                                report($"pvestash take {key:N}");
                            else
                            {
                                var proto = StoredPrototype(directory / name, out var label);
                                list(key, proto, label);
                            }
                            found = true;
                        }
                    }
                    if (!found)
                        report(Loc.GetString("cmd-pvestash-empty"));
                    return true;
                case ["put"]:
                    var id = Guid.NewGuid();
                    if (!Store(user, directory, id))
                        return false;
                    report(Loc.GetString("cmd-pvestash-stored", ("id", id.ToString("N"))));
                    return true;
                case ["take", var token] when Guid.TryParseExact(token, "N", out var entry):
                    if (blocked.Contains(entry) || !Take(user, directory / $"{entry:N}.yml"))
                        return false;
                    report(Loc.GetString("cmd-pvestash-taken"));
                    return true;
                default:
                    return false;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error($"PvE stash I/O failed: {e}");
            return false;
        }
    }

    // Equip and pickup sounds can be parented to the item for their duration.
    private int ItemChildren(EntityUid item)
    {
        var children = Transform(item).ChildEnumerator;
        var count = 0;
        while (children.MoveNext(out var child))
        {
            if (!HasComp<AudioComponent>(child))
                count++;
        }
        return count;
    }

    private enum Weapon { M1984, MK80, M54C, M63, M42, M54CE2, M96S, XM43E1, M4SPR, M83, M5ATL, M34, M34T }

    private static readonly (string Magazine, string Cartridge, int Capacity, Weapon Model)[] Loads =
    [
        ("CMMagazinePistolM1984", "CMCartridgePistol9mm", 12, Weapon.M1984),
        ("RMCMagazinePistolM1984AP", "CMCartridgePistolM77AP", 12, Weapon.M1984),
        ("RMCMagazinePistolM1984HP", "RMCCartridgePistol9mmHP", 12, Weapon.M1984),
        ("RMCMagazinePistolM1984Rubber", "RMCCartridgePistol9mmRubber", 12, Weapon.M1984),
        ("CMMagazinePistolMK80", "RMCCartridgePistol9mmSquashHead", 18, Weapon.MK80),
        ("CMMagazineRifleM54C", "CMCartridgeRifle10x24mm", 40, Weapon.M54C),
        ("CMMagazineRifleM54CAP", "CMCartridgeRifle10x24mmAP", 40, Weapon.M54C),
        ("RMCMagazineRifleM54CIncendiary", "RMCCartridgeRifle10x24mmIncendiary", 40, Weapon.M54C),
        ("RMCMagazineRifleM54CHEAP", "RMCCartridgeRifle10x24mmHEAP", 40, Weapon.M54C),
        ("RMCMagazineRifleM54CWP", "RMCCartridgeRifle10x24mmWP", 40, Weapon.M54C),
        ("CMMagazineRifleM54CExt", "CMCartridgeRifle10x24mm", 60, Weapon.M54C),
        ("CMMagazineSMGM63", "CMCartridge10x20mm", 48, Weapon.M63),
        ("CMMagazineSMGM63AP", "CMCartridge10x20mmAP", 48, Weapon.M63),
        ("CMMagazineSMGM63Ext", "CMCartridge10x20mm", 72, Weapon.M63),
        ("RMCMagazineSMGM63Rubber", "RMCCartridge10x20mmRubber", 48, Weapon.M63),
        ("RMCMagazineSMGM63HEAP", "RMCCartridge10x20mmHEAP", 48, Weapon.M63),
        ("RMCMagazineSMGM63WP", "RMCCartridge10x20mmWP", 48, Weapon.M63),
        ("RMCMagazineSMGM63Incendiary", "RMCCartridge10x20mmIncendiary", 48, Weapon.M63),
        ("CMMagazineRifleM54CE2", "CMCartridgeRifle10x24mm", 300, Weapon.M54CE2),
        ("CMMagazineSniperM96S", "CMCartridgeSniper10x28mm", 15, Weapon.M96S),
        ("CMMagazineSniperM96SIncendiary", "CMCartridgeSniper10x28mmIncendiary", 15, Weapon.M96S),
        ("CMMagazineSniperM96SFlak", "CMCartridgeSniper10x28mmFlak", 15, Weapon.M96S),
        ("RMCMagazineSniperXM43E1AntiMateriel", "RMCCartridgeSniper10x99mmAntiMateriel", 8, Weapon.XM43E1),
        ("RMCMagazineRifleM4SPRA19", "RMCCartridgeRifleM4SPRA19", 18, Weapon.M4SPR),
        ("RMCMagazineRifleM4SPRA19Impact", "RMCCartridgeRifleM4SPRA19Impact", 18, Weapon.M4SPR),
        ("RMCMagazineRifleM4SPRA19Incendiary", "RMCCartridgeRifleM4SPRA19Incendiary", 18, Weapon.M4SPR),
    ];

    private static bool FitsWeapon(Weapon model, string? round) =>
        model == Weapon.MK80 && round is ("CMCartridgePistol9mm" or "RMCCartridgePistol9mmHP") ||
        Loads.Any(load => load.Model == model && load.Cartridge == round);

    private bool Magazine(EntityUid item, string? proto, Weapon? model = null)
    {
        var (_, cartridge, capacity, weapon) = Loads.FirstOrDefault(load =>
            load.Magazine == proto && (model == null || load.Model == model));
        if (cartridge == null || !TryComp(item, out BallisticAmmoProviderComponent? feed) || feed.Proto?.Id != cartridge ||
            feed.Capacity != capacity || feed.UnspawnedCount < 0 || feed.Count > capacity ||
            !_containers.TryGetContainer(item, "ballistic-ammo", out var rounds) ||
            feed.Entities.Count != rounds.Count || ItemChildren(item) != rounds.Count)
            return false;

        foreach (var round in rounds.ContainedEntities)
        {
            if (!SafeRound(round))
                return false;
            // M96S magazines share one cartridge tag; MK80 also accepts regular 9 mm.
            var id = MetaData(round).EntityPrototype?.ID;
            if (weapon is Weapon.M96S or Weapon.MK80 ? !FitsWeapon(weapon, id) : id != cartridge)
                return false;
        }
        return true;
    }

    private bool ValidTube(EntityUid item, BaseContainer rounds, bool pump, bool factoryAmmo)
    {
        var ammo = new GetAmmoCountEvent();
        RaiseLocalEvent(item, ref ammo);
        var capacity = pump ? 10 : 5;
        if (ammo.Capacity != capacity || ammo.Count > capacity || rounds.Count > ammo.Count ||
            (!factoryAmmo && rounds.Count != ammo.Count))
            return false;

        foreach (var round in rounds.ContainedEntities)
        {
            var proto = MetaData(round).EntityPrototype?.ID;
            if (ItemChildren(round) != 0 || !TryComp(round, out StackComponent? stack) || stack.Count != 1 || stack.Unlimited ||
                !TryComp(round, out CartridgeAmmoComponent? shell) || shell.Spent || HasComp<ActiveTimerTriggerComponent>(round))
                return false;
            if (ShellType(proto) is not { } type || stack.StackTypeId != type || (!pump && type != "RMCShellShotgunBuckshot"))
                return false;
        }
        return true;
    }

    private bool SafeRound(EntityUid round) => ItemChildren(round) == 0 && !EntityManager.IsQueuedForDeletion(round) &&
        !HasComp<ActiveTimerTriggerComponent>(round) && !HasComp<TriggerOnThrowEndComponent>(round) &&
        !HasComp<ActiveTriggerOnThrowEndComponent>(round) &&
        (!TryComp(round, out ExplosiveComponent? explosive) || !explosive.Exploded) &&
        (!TryComp(round, out CartridgeAmmoComponent? cartridge) || !cartridge.Spent);

    private static bool Rocket(string? id) => id is "RMCRocket84mm" or "RMCRocket84mmAntiArmor" or "RMCRocket84mmWhitePhosphorus";

    private static bool Grenade(string? id) => id is "CMGrenadeSmoke" or "CMGrenadeHighExplosive" or "CMGrenadeFrag" or
        "RMCGrenadeTraining" or "RMCGrenadeIncendiary" or "RMCGrenadeWhitePhosphorus" or "RMCGrenadeWhitePhosphorusCompound" or
        "RMC40MMGrenadeM74AGMF" or "RMC40MMGrenadeM74AGMI" or "RMC40MMGrenadeM74AGMS" or "RMCHornetShellM74AGMS" or "RMCStarShellM74AGMS";

    private bool LauncherRounds(EntityUid item, BaseContainer rounds, int capacity, string? factoryRound = null)
    {
        if (!TryComp(item, out BallisticAmmoProviderComponent? ammo) || ammo.Capacity != capacity ||
            ammo.Proto?.Id != factoryRound || ammo.UnspawnedCount < 0 || ammo.Count > capacity ||
            (factoryRound == null && ammo.UnspawnedCount != 0) || ammo.Entities.Count != rounds.Count)
            return false;

        foreach (var round in ammo.Entities)
        {
            if (!rounds.Contains(round) || !SafeRound(round))
                return false;
            var id = MetaData(round).EntityPrototype?.ID;
            if (factoryRound == "RMCRocket84mm" ? !Rocket(id) : !Grenade(id))
                return false;
        }
        return true;
    }

    private bool ModuleContents(EntityUid item)
    {
        var module = MetaData(item).EntityPrototype?.ID;
        var count = ItemChildren(item);
        if (module is "RMCAttachmentU1GrenadeLauncher" or "RMCAttachmentU7UnderbarrelShotgun")
        {
            var launcher = module == "RMCAttachmentU1GrenadeLauncher";
            if (!_containers.TryGetContainer(item, "ballistic-ammo", out var rounds))
                return false;
            if (launcher ? !LauncherRounds(item, rounds, 3) : !ValidTube(item, rounds, pump: false, factoryAmmo: true))
                return false;
            count -= rounds.Count;
        }
        else if (module is "RMCAttachmentMiniFlamethrower" or "RMCAttachmentUnderbarrelExtinguisher" or "RMCAttachmentUnderbarrelExtinguisherSpec")
        {
            var flamer = module == "RMCAttachmentMiniFlamethrower";
            var capacity = flamer ? 40 : module == "RMCAttachmentUnderbarrelExtinguisherSpec" ? 500 : 60;
            if (!_solutions.TryGetSolution(item, flamer ? "rmc_flamer_tank" : "spray", out var tank, out var fluid) ||
                Transform(tank.Value.Owner).ParentUid != item || ItemChildren(tank.Value.Owner) != 0 ||
                fluid.MaxVolume != capacity || fluid.Volume < 0 || fluid.Volume > fluid.MaxVolume)
                return false;

            // The flamer permits either fuel, but not a mixture.
            if (fluid.GetTotalPrototypeQuantity(flamer ? "RMCNapalmUT" : "Water") != fluid.Volume &&
                (!flamer || fluid.GetTotalPrototypeQuantity("WeldingFuel") != fluid.Volume))
                return false;
            count--;
        }
        if (count == 0)
            return true;
        if (!_containers.TryGetContainer(item, ActionsContainerComponent.ContainerId, out var actions) || actions.Count != count)
            return false;

        var lights = 0;
        var scopes = 0;
        var zoom = 0;
        var toggles = 0;
        foreach (var action in actions.ContainedEntities)
        {
            if (ItemChildren(action) != 0 || !HasComp<ActionComponent>(action))
                return false;
            switch (MetaData(action).EntityPrototype?.ID)
            {
                case "CMActionToggleAttachable":
                    toggles++;
                    break;
                case "ActionToggleLight" when module is "RMCAttachmentRailFlashlight" or "RMCAttachmentFlashlightGrip" or "RMCAttachmentLaserLightModule":
                    lights++;
                    break;
                case "CMActionToggleScope" when module is "RMCAttachmentS84xTelescopicScope" or "RMCAttachmentS42xTelescopicMiniscope" or
                    "RMCM96SIntegratedScope" or "RMCXM43E1IntegratedScope":
                    scopes++;
                    break;
                case "RMCActionCycleZoomLevel" when module is "RMCM96SIntegratedScope" or "RMCXM43E1IntegratedScope":
                    zoom++;
                    break;
                default:
                    return false;
            }
        }
        // Both light systems can supply a toggle alongside the RMC attachment action.
        return toggles <= 1 && lights <= 2 && scopes <= 1 && zoom <= 1;
    }

    private bool ValidFuel(EntityUid item, string tank, string reagent, int capacity) =>
        ItemChildren(item) == 1 && _solutions.TryGetSolution(item, tank, out var source, out var fuel) &&
        Transform(source.Value.Owner).ParentUid == item && ItemChildren(source.Value.Owner) == 0 &&
        fuel.MaxVolume == capacity && fuel.Volume >= 0 && fuel.Volume <= capacity &&
        fuel.GetTotalPrototypeQuantity(reagent) == fuel.Volume;

    private bool ValidBattery(EntityUid item) =>
        TryComp(item, out BatteryComponent? cell) && cell.MaxCharge == 1000 && cell.CurrentCharge is >= 0 and <= 1000;

    private bool Firearm(EntityUid gun, Weapon model)
    {
        var children = 0;
        var hasTube = model is Weapon.M42 or Weapon.M83 or Weapon.M5ATL;
        if (hasTube)
        {
            if (!_containers.TryGetContainer(gun, "ballistic-ammo", out var tube))
                return false;
            var validTube = model switch
            {
                Weapon.M83 => LauncherRounds(gun, tube, 6, "CMGrenadeHighExplosive"),
                Weapon.M5ATL => LauncherRounds(gun, tube, 1, "RMCRocket84mm"),
                _ => ValidTube(gun, tube, pump: true, factoryAmmo: MetaData(gun).EntityPrototype?.ID == "RMCWeaponShotgunM42A2Filled"),
            };
            if (!validTube)
                return false;
            children = tube.Count;
        }

        foreach (var slot in _containers.GetAllContainers(gun))
        {
            if (slot.Count == 0 || (hasTube && slot.ID == "ballistic-ammo"))
                continue;
            if (model is Weapon.M96S or Weapon.XM43E1 && slot.ID == ActionsContainerComponent.ContainerId)
            {
                var ids = new HashSet<string>();
                foreach (var action in slot.ContainedEntities)
                {
                    var id = MetaData(action).EntityPrototype?.ID;
                    if (id is not ("RMCActionAimedShot" or "RMCActionToggleLaser") || !ids.Add(id) ||
                        !HasComp<ActionComponent>(action) || ItemChildren(action) != 0)
                        return false;
                }
                children += slot.Count;
                continue;
            }
            if (slot.Count != 1)
                return false;
            var item = slot.ContainedEntities[0];
            var proto = MetaData(item).EntityPrototype?.ID;
            var valid = slot.ID switch
            {
                "gun_magazine" when model is Weapon.M34 or Weapon.M34T =>
                    (proto == "RMCTankFlamer" || model == Weapon.M34T && proto is ("RMCTankFlamerLarge" or "RMCTankFlamerLargeB" or "RMCTankFlamerLargeX")) && LooseItem(item),
                "gun_magazine" => Magazine(item, proto, model),
                // A reload can leave a different round in the chamber.
                "rmc_gun_chamber" => SafeRound(item) && FitsWeapon(model, proto),
                "rmc-aslot-rail" when model == Weapon.M96S => proto == "RMCM96SIntegratedScope",
                "rmc-aslot-rail" when model == Weapon.XM43E1 => proto == "RMCXM43E1IntegratedScope",
                "rmc-aslot-rail" when model == Weapon.M83 => proto == "RMCAttachmentMagneticHarness",
                "rmc-aslot-rail" when model is Weapon.M34 or Weapon.M34T => proto is "RMCAttachmentMagneticHarness" or "RMCAttachmentRailFlashlight",
                _ when model is Weapon.M5ATL or Weapon.M83 => false,
                "rmc-aslot-underbarrel" when model == Weapon.M34 => proto == "RMCAttachmentUnderbarrelExtinguisher",
                "rmc-aslot-underbarrel" when model == Weapon.M34T => proto == "RMCAttachmentUnderbarrelExtinguisherSpec",
                "rmc-aslot-underbarrel" when model is Weapon.M96S or Weapon.XM43E1 => proto == "RMCAttachmentBipod",
                "rmc-aslot-underbarrel" when model == Weapon.MK80 => proto == "RMCAttachmentLaserLightModule",
                _ when model is Weapon.M34 or Weapon.M34T or Weapon.M96S or Weapon.XM43E1 => false,
                "rmc-aslot-rail" => proto switch
                {
                    "RMCAttachmentS5RedDotSight" or "RMCAttachmentS6ReflexSight" or "RMCAttachmentRailFlashlight" => true,
                    "RMCAttachmentMagneticHarness" => model is not (Weapon.M1984 or Weapon.MK80),
                    "RMCAttachmentS84xTelescopicScope" => model is Weapon.M54C or Weapon.M4SPR,
                    "RMCAttachmentS42xTelescopicMiniscope" => model is Weapon.M54C or Weapon.M63 or Weapon.M4SPR,
                    "RMCAttachmentS5MicroRedDotSight" => model is Weapon.M1984 or Weapon.MK80 or Weapon.M63,
                    _ => false,
                },
                "rmc-aslot-barrel" when model == Weapon.M4SPR => proto is "RMCAttachmentExtendedBarrel" or "RMCAttachmentSuppressor" or "RMCM5Bayonet",
                "rmc-aslot-barrel" => proto switch
                {
                    "RMCAttachmentExtendedBarrel" => model != Weapon.M54CE2,
                    "RMCAttachmentBarrelCharger" => true,
                    "RMCAttachmentSuppressor" => model != Weapon.M42,
                    "RMCAttachmentRecoilCompensator" => model != Weapon.M54C,
                    "RMCAttachmentSuppressorCompact" => model is Weapon.M1984 or Weapon.MK80 or Weapon.M63,
                    "RMCAttachmentExtendedCompensator" => model is Weapon.M54C or Weapon.M63 or Weapon.M54CE2,
                    "RMCM5Bayonet" => model is Weapon.M54C or Weapon.M42,
                    "RMCAttachmentShotgunChoke" => model == Weapon.M42,
                    _ => false,
                },
                "rmc-aslot-stock" when model == Weapon.M54C => proto is "RMCAttachmentM54CStockCollapsible" or "RMCAttachmentM54CStockSolid",
                "rmc-aslot-stock" when model == Weapon.M54CE2 => proto == "RMCAttachmentM54CE2Stock",
                "rmc-aslot-stock" when model == Weapon.M63 => proto is "RMCAttachmentM63StockCollapsible" or "RMCAttachmentM63Stock" or "RMCAttachmentM63ArmBrace",
                "rmc-aslot-stock" when model == Weapon.M42 => proto == (MetaData(gun).EntityPrototype?.ID == "WeaponShotgunM42A1"
                    ? "RMCAttachmentM42A1WoodenStock" : "RMCAttachmentM42A2CollapsibleStock"),
                "rmc-aslot-underbarrel" => proto switch
                {
                    "RMCAttachmentLaserSight" => model is not (Weapon.M42 or Weapon.M54CE2),
                    "RMCAttachmentBurstFireAssembly" => model is Weapon.M1984 or Weapon.M54CE2,
                    "RMCAttachmentGyroscopicStabilizer" => model is Weapon.M54C or Weapon.M63 or Weapon.M42,
                    "RMCAttachmentVerticalGrip" or "RMCAttachmentAngledGrip" or "RMCAttachmentUnderbarrelExtinguisher"
                        or "RMCAttachmentFlashlightGrip" => model != Weapon.M1984,
                    "RMCAttachmentU1GrenadeLauncher" or "RMCAttachmentMiniFlamethrower" => model == Weapon.M54C,
                    "RMCAttachmentU7UnderbarrelShotgun" => model is Weapon.M54C or Weapon.M4SPR,
                    "RMCAttachmentBipod" => model is Weapon.M54C or Weapon.M4SPR or Weapon.M54CE2,
                    _ => false,
                },
                _ => false,
            };
            if (!valid || (slot.ID != "gun_magazine" && !ModuleContents(item)))
                return false;
            children++;
        }
        return children == ItemChildren(gun);
    }

    private static string? ShellType(string? proto) => proto switch
    {
        "CMShellShotgunBuckshot" or "CMShellShotgunBuckshot1" => "RMCShellShotgunBuckshot",
        "CMShellShotgunSlugs" => "RMCShellShotgunSlug",
        "CMShellShotgunBeanbag" => "RMCShellShotgunBeanbag",
        "CMShellShotgunFlechette" => "RMCShellShotgunFlechette",
        "CMShellShotgunIncendiary" => "RMCShellShotgunIncendiary",
        "CMShellShotgunIncendiaryBuckshot" => "RMCShellShotgunIncendiaryBuckshot",
        _ => null,
    };

    private bool LooseItem(EntityUid item)
    {
        var proto = MetaData(item).EntityPrototype?.ID;
        if (proto != null && _prototypes.HasIndex<PveSalvagePrototype>(proto))
            return ItemChildren(item) == 0 && !EntityManager.IsQueuedForDeletion(item);
        switch (proto)
        {
            case "CMWeaponPistolM1984" or "CMWeaponPistolM1984Empty":
                return Firearm(item, Weapon.M1984);
            case "RMCMK80":
                return Firearm(item, Weapon.MK80);
            case "WeaponSMGM63" or "RMCWeaponSMGM63FilledSurvivor" or "RMCWeaponSMGM63ExtendedFilled":
                return Firearm(item, Weapon.M63);
            case "WeaponShotgunM42A1" or "WeaponShotgunM42A2" or "RMCWeaponShotgunM42A2Filled":
                return Firearm(item, Weapon.M42);
            case "RMCWeaponRifleM54C" or "RMCWeaponRifleM54CFilled" or "RMCWeaponRifleM54CStripped" or "RMCWeaponRifleM54CSemiStripped":
                return Firearm(item, Weapon.M54C);
            case "RMCWeaponRifleM54CE2":
                return Firearm(item, Weapon.M54CE2);
            case "CMM96SSniperRifle":
                return Firearm(item, Weapon.M96S);
            case "RMCXM43E1AntiMaterielRifle":
                return Firearm(item, Weapon.XM43E1);
            case "WeaponRifleM4SPRCustom":
                return Firearm(item, Weapon.M4SPR);
            case "WeaponLauncherM83":
                return Firearm(item, Weapon.M83);
            case "RMCWeaponLauncherM5ATL":
                return Firearm(item, Weapon.M5ATL);
            case "RMCWeaponFlamer":
                return Firearm(item, Weapon.M34);
            case "RMCTankFlamer":
                return ValidFuel(item, "rmc_flamer_tank", "RMCNapalmUT", 100);
            case "PveWeldingFuel":
                return ValidFuel(item, "Welder", "WeldingFuel", 80);
            case "RMCWeaponFlamerSpec":
                return Firearm(item, Weapon.M34T);
            case "RMCTankFlamerLargeB":
                return ValidFuel(item, "rmc_flamer_tank", "RMCNapalmB", 250);
            case "RMCTankFlamerLargeX":
                return ValidFuel(item, "rmc_flamer_tank", "RMCNapalmX", 250);
            case "CMFireExtinguisher" or "CMFireExtinguisherPortable":
                return ValidFuel(item, "spray", "Water", proto == "CMFireExtinguisher" ? 50 : 30);
            case "RMCTankFlamerLarge":
                return ValidFuel(item, "rmc_flamer_tank", "RMCNapalmUT", 250);
            case string grenade when Grenade(grenade):
                return SafeRound(item);
            case "CMFoldingBarricade":
                return ItemChildren(item) == 0 && TryComp(item, out StackComponent? walls) &&
                    walls.StackTypeId == "CMFoldingBarricade" && walls.Count is > 0 and <= 3 && !walls.Unlimited &&
                    TryComp(item, out RMCFoldingBarricadeStackComponent? folded) && folded.StoredDamage.Count == walls.Count &&
                    folded.StoredDamage.All(damage => damage >= 0 && damage <= folded.MaxDamage);
            case "RMCWelderIndustrialHighCapacity":
                return !Comp<ItemToggleComponent>(item).Activated && ValidFuel(item, "Welder", "WeldingFuel", 80);
            case "RMCWeldingGogglesSuperior":
                return ItemChildren(item) == 1 && _containers.TryGetContainer(item, ActionsContainerComponent.ContainerId, out var actions) &&
                    actions.ContainedEntities is [var toggle] && MetaData(toggle).EntityPrototype?.ID == "RMCActionToggleWeldingGoggles" &&
                    HasComp<ActionComponent>(toggle) && ItemChildren(toggle) == 0;
            case "PveDefibPack":
                return ItemChildren(item) == 0 && ValidBattery(item);
            case "CMDefibrillator":
                return ItemChildren(item) == 1 && _containers.TryGetContainer(item, "cell_slot", out var slot) &&
                    slot.ContainedEntities is [var cell] && MetaData(cell).EntityPrototype?.ID == "RMCPowerCell" &&
                    ItemChildren(cell) == 0 && ValidBattery(cell) && TryComp(cell, out RiggableComponent? rig) && !rig.IsRigged;
            case "PveCasualtyTag" or "RMCTacticalPrybar" or "CMSurgicalLine" or "CMSynthGraft":
                return ItemChildren(item) == 0;
        }
        if (proto != null && PveClassEquipment.CorpsmanStock.Any(row => row.Id == proto))
            return CorpsmanItem(item, proto);
        if (proto != null && PveClassEquipment.EngineerStock.Any(row => row.Id == proto))
            return EngineerItem(item, proto);
        if (proto != null && OutfitIds.Contains(proto))
            return OutfitItem(item, proto);

        if (proto is "RMCBoxBulletsRifle" or "RMCBoxBulletsRifleEmpty" or "RMCBoxBulletsRifleAP" or "RMCBoxBulletsRifleAPEmpty"
            or "RMCBoxBulletsRifleIncendiary" or "RMCBoxBulletsSMG" or "RMCBoxBulletsSMGEmpty" or "RMCBoxBulletsSMGAP"
            or "RMCBoxBulletsSMGAPEmpty" or "RMCBoxBulletsPistol" or "RMCBoxBulletsPistolEmpty" or "RMCBoxBulletsPistolAP" or "RMCBoxBulletsPistolAPEmpty")
            return ItemChildren(item) == 0 && HasComp<BulletBoxComponent>(item);

        if (HasComp<CartridgeAmmoComponent>(item))
        {
            if (!SafeRound(item))
                return false;
            if (ShellType(proto) is { } shell)
                return TryComp(item, out StackComponent? pile) && pile.StackTypeId == shell && pile.Count is > 0 and <= 5 && !pile.Unlimited;
            return Rocket(proto) || Loads.Any(load => load.Cartridge == proto);
        }

        if (TryComp(item, out StackComponent? bills) && bills.StackTypeId == "Dollar")
            return ItemChildren(item) == 0 && bills.Count > 0 && !bills.Unlimited;

        if (PveRaidSystem.Supplies[PveService.Mods].Any(s => s.Id == proto))
            return ModuleContents(item);

        if (proto is "CMTricordrazineAutoInjectorNoSkill" or "CMInaprovalineAutoInjector")
        {
            var reagent = proto == "CMInaprovalineAutoInjector" ? "CMInaprovaline" : "CMTricordrazine";
            return ItemChildren(item) == 1 && _solutions.TryGetSolution(item, "pen", out var pen, out var solution) &&
                Transform(pen.Value.Owner).ParentUid == item && ItemChildren(pen.Value.Owner) == 0 &&
                solution.GetTotalPrototypeQuantity(reagent) == solution.Volume;
        }

        var type = proto switch
        {
            "CMGauze1" or "CMGauze10" => "CMGauze",
            "CMOintment1" or "CMOintment10" => "CMOintment",
            "CMBurnKit1" or "CMBurnKit10" => "CMBurnKit",
            "CMTraumaKit1" or "CMTraumaKit10" => "CMTraumaKit",
            _ => null,
        };
        if (type == null)
            return Magazine(item, proto);
        return ItemChildren(item) == 0 && TryComp(item, out StackComponent? stack) &&
            stack.StackTypeId == type && stack.Count is > 0 and <= 10 && !stack.Unlimited;
    }

    internal bool Supported(EntityUid item)
    {
        var proto = MetaData(item).EntityPrototype?.ID;
        var shell = proto switch
        {
            "RMCBoxShotgunBuckshot" => "RMCShellShotgunBuckshot",
            "RMCBoxShotgunSlugs" => "RMCShellShotgunSlug",
            "RMCBoxShotgunBeanbag" => "RMCShellShotgunBeanbag",
            "RMCBoxShotgunFlechette" => "RMCShellShotgunFlechette",
            "RMCBoxShotgunIncendiary" => "RMCShellShotgunIncendiary",
            "RMCBoxShotgunIncendiaryBuckshot" => "RMCShellShotgunIncendiaryBuckshot",
            _ => null,
        };
        var medical = proto is "CMFirstAidKitFilled" or "CMBackpackMarineMedic" or "CMSatchelMarineMedic" or "CMBeltMedicBag"
            or "RMCPouchAutoinjector" or "RMCPouchMedkit" or "CMAdvFirstAidKitFilled" or "CMFirstAidKitSurgeryFilled"
            or "CMBurnAidKitFilled" or "CMFirstAidO2KitFilled" or "CMToxinAidKitFilled" or "RMCRadiationAidKitFilled"
            or "RMCStandardAidKitFilledPVE" or "RMCBruteAidKitFilledPVE" or "RMCBurnAidKitFilledPVE";
        if (medical && !SafeMedicalPart(item))
            return false;
        if (!medical && shell == null && proto is not ("CMBackpackMarine" or "CMSatchelMarine" or "CMSatchelMarineIntel"
            or "CMBeltMarine" or "CMBeltMedical" or "RMCM276ShotgunShellLoadingRig"
            or "RMCPouchMagazine" or "RMCPouchMagazineLarge" or "RMCPouchMagazinePistolLarge"
            or "RMCPouchShotgunLarge" or "RMCPouchMedical" or "RMCPouchGeneralLarge"))
            return LooseItem(item);

        if (!TryComp(item, out StorageComponent? bag) ||
            ItemChildren(item) != bag.Container.ContainedEntities.Count || bag.StoredItems.Count != bag.Container.ContainedEntities.Count)
            return false;

        foreach (var child in bag.Container.ContainedEntities)
        {
            if (!bag.StoredItems.ContainsKey(child) || !LooseItem(child) ||
                (shell != null && ShellType(MetaData(child).EntityPrototype?.ID) != shell))
                return false;
        }
        return true;
    }

    [Dependency] private readonly IPrototypeManager _prototypes = default!;

    // Read the root prototype without spawning the saved entity or its contents.
    private EntityPrototype? StoredPrototype(ResPath file, out string label)
    {
        label = "Предмет";
        using var stream = Files.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var reader = new StreamReader(stream);
        var doc = (MappingDataNode) DataNodeParser.ParseYamlStream(reader).First().Root;
        var roots = doc.Get<SequenceDataNode>("orphans");
        if (roots.Count == 0)
            roots = doc.Get<SequenceDataNode>("nullspace");
        if (roots.Count == 1 && roots[0] is ValueDataNode root)
        {
            foreach (var group in doc.Get<SequenceDataNode>("entities").OfType<MappingDataNode>())
            {
                var item = group.Get<SequenceDataNode>("entities").OfType<MappingDataNode>()
                    .FirstOrDefault(e => e.Get<ValueDataNode>("uid").Value == root.Value);
                if (item == null || !_prototypes.TryIndex<EntityPrototype>(group.Get<ValueDataNode>("proto").Value, out var proto))
                    continue;
                label = proto.Name;
                if (proto.ID == "RMCSpaceCash1")
                {
                    var stack = item.TryGet<SequenceDataNode>("components", out var components)
                        ? components.OfType<MappingDataNode>().FirstOrDefault(c => c.Get<ValueDataNode>("type").Value == "Stack")
                        : null;
                    label = stack != null && stack.TryGet<ValueDataNode>("count", out var count)
                        ? $"Наличные · ${count.Value}" : "Наличные · $1";
                }
                return proto;
            }
        }
        return null;
    }

    private bool Store(EntityUid user, ResPath directory, Guid id)
    {
        if (!_hands.TryGetActiveItem(user, out var item) || !_hands.CanDrop(user, item.Value))
            return false;

        if (!Supported(item.Value))
        {
            Log.Debug($"Rejected stash item {ToPrettyString(item.Value)} with {ItemChildren(item.Value)} children");
            return false;
        }

        if (!_hands.TryGetActiveItem(user, out var held) || held != item || !Save(item.Value, directory / $"{id:N}.yml", user))
            return false;
        Del(item.Value);
        return true;
    }

    private bool Save(EntityUid item, ResPath target, EntityUid? user = null)
    {
        var pending = target.Directory / $"{Guid.NewGuid():N}.tmp";
        var toggles = new List<(EntityUid User, EntityUid Module, EntityUid Action)>();
        try
        {
            // A held module's action points outside the saved tree to its current user.
            var modules = new List<EntityUid> { item };
            if (HasComp<Content.Shared._RMC14.Attachable.Components.AttachableHolderComponent>(item))
            {
                foreach (var slot in _containers.GetAllContainers(item))
                {
                    if (slot.ContainedEntities is [var module])
                        modules.Add(module);
                }
            }
            foreach (var module in modules)
            {
                if (!HasComp<ContainerManagerComponent>(module) ||
                    !_containers.TryGetContainer(module, ActionsContainerComponent.ContainerId, out var actions))
                    continue;
                foreach (var action in actions.ContainedEntities)
                {
                    if (!TryComp(action, out ActionComponent? toggle) || toggle.AttachedEntity is not { } performer || performer == module)
                        continue;
                    toggles.Add((performer, module, action));
                    _actions.RemoveAction(action);
                }
            }
            if (!_loader.TrySaveEntity(item, pending, new SerializationOptions { MissingEntityBehaviour = MissingEntityBehaviour.Error }))
                return false;

            if (user is { } owner && (!_hands.TryGetActiveItem(owner, out var held) || held != item))
                return false;
            Files.Rename(pending, target);
            return true;
        }
        finally
        {
            foreach (var toggle in toggles)
                _actions.GrantContainedAction(toggle.User, toggle.Module, toggle.Action);
            if (Files.Exists(pending))
                Files.Delete(pending);
        }
    }

    private bool Take(EntityUid user, ResPath path)
    {
        if (!Files.Exists(path) || Files.IsDir(path) ||
            _hands.TryGetActiveItem(user, out _) ||
            !_loader.TryLoadEntity(path, out var loaded))
            return false;

        var item = loaded.Value.Owner;
        var committed = false;
        try
        {
            if (!Supported(item) || !_hands.TryPickup(user, item, animate: false) ||
                !_hands.TryGetActiveItem(user, out var held) || held != item)
                return false;

            Files.Delete(path);
            _withdrawn.Add(item, path);
            committed = true;
            return true;
        }
        finally
        {
            if (!committed)
                Del(item);
        }
    }
}
