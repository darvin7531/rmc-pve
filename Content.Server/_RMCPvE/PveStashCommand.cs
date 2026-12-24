using System.Collections.Generic;
using System.IO;
using System.Linq;
using Content.Shared.GameTicking;
using Robust.Shared.Containers;
using Content.Shared._RMCPvE;
using Content.Shared.Administration;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Mobs.Systems;
using Content.Shared.ParaDrop;
using Content.Shared.Stacks;
using Content.Shared.Storage;
using Robust.Shared.Audio.Components;
using Robust.Shared.Console;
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
        if (!stash.Execute(user, args, shell))
            shell.WriteError(Loc.GetString("cmd-pvestash-failed"));
    }
}

public sealed partial class PveStashSystem : EntitySystem
{
    [Dependency] private readonly IResourceManager _resources = default!;
    [Dependency] private readonly SharedSolutionContainerSystem _solutions = default!;
    [Dependency] private readonly SharedHandsSystem _hands = default!;
    [Dependency] private readonly MobStateSystem _mobs = default!;
    [Dependency] private readonly MapLoaderSystem _loader = default!;

    [Dependency] private readonly SharedContainerSystem _containers = default!;
    private IWritableDirProvider Files => _resources.UserData;
    private readonly Dictionary<EntityUid, ResPath> _withdrawn = new();
    private readonly HashSet<Guid> _active = new();

    private static ResPath Marker(Guid raid) => new($"/pve-stash/{raid:N}.open");

    public override void Initialize()
    {
        EntityManager.EntityDeleted += Forget;
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ => _active.Clear());
    }

    public override void Shutdown() => EntityManager.EntityDeleted -= Forget;

    private void Forget(Entity<MetaDataComponent> entity) => _withdrawn.Remove(entity.Owner);

    // Only items actually withdrawn from the stash are insured, never the free spawn loadout.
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

                var reserve = path.WithExtension($"{raid.ReserveId:N}.raid");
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

    private HashSet<Guid> Recover(ResPath directory, IConsoleShell shell)
    {
        var blocked = new HashSet<Guid>();
        if (!Files.IsDir(directory))
            return blocked;

        foreach (var name in Files.DirectoryEntries(directory).ToArray())
        {
            if (!name.EndsWith(".raid", StringComparison.Ordinal))
                continue;
            var parts = name.Split('.');
            if (parts.Length is not (2 or 3) || !Guid.TryParseExact(parts[0], "N", out var id))
                continue;
            var reserve = directory / name;
            if (parts.Length == 3)
            {
                if (!Guid.TryParseExact(parts[1], "N", out var raid) || _active.Contains(raid) || Files.IsDir(Marker(raid)))
                {
                    blocked.Add(id);
                    continue;
                }
                if (!Files.Exists(Marker(raid)))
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
                shell.WriteLine(Loc.GetString("cmd-pvestash-review", ("id", id.ToString("N"))));
                continue;
            }
            Files.Rename(reserve, target);
            shell.WriteLine(Loc.GetString("cmd-pvestash-recovered", ("id", id.ToString("N"))));
        }
        return blocked;
    }

    internal bool Execute(EntityUid user, string[] args, IConsoleShell shell)
    {
        if (!HasComp<PveHubMapComponent>(Transform(user).MapUid) || HasComp<ParaDroppingComponent>(user) ||
            HasComp<SkyFallingComponent>(user) ||
            !_mobs.IsAlive(user) || !TryComp(user, out Robust.Shared.Player.ActorComponent? actor) ||
            actor.PlayerSession != shell.Player)
            return false;

        var directory = new ResPath($"/pve-stash/{actor.PlayerSession.UserId.UserId:N}");
        try
        {
            var blocked = Recover(directory, shell);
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
                            shell.WriteLine($"pvestash take {key:N}");
                            found = true;
                        }
                    }
                    if (!found)
                        shell.WriteLine(Loc.GetString("cmd-pvestash-empty"));
                    return true;
                case ["put"]:
                    var id = Guid.NewGuid();
                    if (!Store(user, directory, id))
                        return false;
                    shell.WriteLine(Loc.GetString("cmd-pvestash-stored", ("id", id.ToString("N"))));
                    return true;
                case ["take", var token] when Guid.TryParseExact(token, "N", out var entry):
                    if (blocked.Contains(entry) || !Take(user, directory / $"{entry:N}.yml"))
                        return false;
                    shell.WriteLine(Loc.GetString("cmd-pvestash-taken"));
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

    private bool MedicalItem(EntityUid item, bool kit)
    {
        var proto = MetaData(item).EntityPrototype?.ID;
        if (kit && proto == "CMHealthAnalyzer")
            return ItemChildren(item) == 0;

        if (kit && proto is "CMTricordrazineAutoInjectorNoSkill" or "CMInaprovalineAutoInjector")
        {
            var reagent = proto == "CMInaprovalineAutoInjector" ? "CMInaprovaline" : "CMTricordrazine";
            return ItemChildren(item) == 1 && _solutions.TryGetSolution(item, "pen", out var pen, out var solution) &&
                Transform(pen.Value.Owner).ParentUid == item && ItemChildren(pen.Value.Owner) == 0 &&
                solution.GetTotalPrototypeQuantity(reagent) == solution.Volume;
        }

        var type = proto switch
        {
            "CMGauze1" or "CMGauze10" => "CMGauze",
            "CMOintment1" or "CMOintment10" when kit => "CMOintment",
            _ => null,
        };
        return type != null && ItemChildren(item) == 0 && TryComp(item, out StackComponent? stack) &&
            stack.StackTypeId == type && stack.Count is > 0 and <= 10 && !stack.Unlimited;
    }

    private bool Supported(EntityUid item)
    {
        var proto = MetaData(item).EntityPrototype?.ID;
        var kit = proto == "CMFirstAidKitFilled";
        if (!kit && proto is not ("CMBackpackMarine" or "CMSatchelMarine"))
            return MedicalItem(item, false);

        if (!TryComp(item, out StorageComponent? bag) ||
            ItemChildren(item) != bag.Container.ContainedEntities.Count || bag.StoredItems.Count != bag.Container.ContainedEntities.Count)
            return false;

        foreach (var child in bag.Container.ContainedEntities)
        {
            if (!bag.StoredItems.ContainsKey(child) || !MedicalItem(child, kit))
                return false;
        }
        return true;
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
        try
        {
            if (!_loader.TrySaveEntity(item, pending, new SerializationOptions { MissingEntityBehaviour = MissingEntityBehaviour.Error }))
                return false;

            if (user is { } owner && (!_hands.TryGetActiveItem(owner, out var held) || held != item))
                return false;
            Files.Rename(pending, target);
            return true;
        }
        finally
        {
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
