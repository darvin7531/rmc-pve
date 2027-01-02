using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Content.Shared._RMC14.Attachable.Components;
using Content.Shared._RMCPvE;
using Content.Shared.Clothing.Components;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Storage;
using Content.Shared.Storage.Components;
using Content.Shared.Storage.EntitySystems;
using Robust.Shared.Containers;
using Robust.Shared.ContentPack;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.Server._RMCPvE;

[RegisterComponent]
public sealed partial class PveLoadoutQuoteComponent : Component
{
    public Guid Account;
    public EntityUid Trader;
    public PveTraining Training;
    public string Token = "";
    public string Slot = "";
    public string[] Missing = [];
    public string[] Saved = [];
    public int Price;
    public TimeSpan Expires;
}

public sealed partial class PveRaidSystem
{
    [Dependency] private readonly IResourceManager _loadoutResources = default!;
    [Dependency] private readonly SharedStorageSystem _loadoutStorage = default!;
    [Dependency] private readonly ItemSlotsSystem _loadoutSlots = default!;

    private static readonly (string Slot, string Id)[] Starter =
    [
        ("jumpsuit", "JumpsuitMarine"), ("outerClothing", "CMArmorM3Medium"), ("head", "ArmorHelmetM10"),
        ("ears", "CMHeadsetAlpha"), ("belt", "CMBeltMarine"), ("", "RMCWeaponRifleM54CStripped"),
        ("", "CMMagazineRifleM54C"), ("", "CMMagazineRifleM54C"), ("", "CMMagazineRifleM54C"),
        ("", "RMCFlashlight"),
    ];

    // Called only at the arms counter after ShowPanel has verified the open UI and interaction range.
    internal string? Loadouts(EntityUid trader, EntityUid user, string action, string value, List<string[]> rows)
    {
        if (!TryComp(trader, out PveTerminalComponent? terminal) || terminal.Service != PveService.Arms ||
            !TryComp(user, out ActorComponent? actor) || !TryComp(user, out PveClassComponent? role))
            return null;
        var owner = actor.PlayerSession.UserId.UserId;
        var training = role.Training;
        rows.Add([training.Name, "kit-role", ""]);
        var quote = EnsureComp<PveLoadoutQuoteComponent>(user);
        var pending = quote.Token.Length > 0 && quote.Account == owner && quote.Trader == trader &&
            quote.Training == training && _timing.CurTime < quote.Expires;
        if (action == "" && pending)
        {
            ShowQuote(quote, rows);
            return null;
        }
        var confirm = pending && action == "confirm" && value == quote.Token && quote.Missing.Length > 0;
        quote.Token = ""; // Consume before pickup, storage and cash events can run.
        if (action == "confirm" && !confirm)
            return "Предложение устарело. Снова выберите сборку.";
        if (action is not ("starter" or "save-kit" or "loadout" or "confirm"))
            return null;

        var stock = VisibleStock(user, PveService.Arms).ToDictionary(row => row.Id, row => row.Price);
        var carried = CarriedStock(user, stock);
        if (action == "starter")
        {
            var kit = Starter.Where(s => s.Slot == "" || !_inventory.TryGetSlotEntity(user, s.Slot, out _))
                .Select(s => s.Id).ToArray();
            if (kit.Any(id => !stock.TryGetValue(id, out var cost) || cost != 0))
                return "Стартовый комплект недоступен.";
            return IssueLoadout(user, owner, training, MissingItems(kit, carried), 0);
        }

        var slot = confirm ? quote.Slot : value;
        if (slot is not ("1" or "2" or "3"))
            return "Выберите одну из трёх сборок.";
        var files = _loadoutResources.UserData;
        var directory = new ResPath($"/pve-loadouts/{owner:N}");
        var path = directory / $"{training.Class}-{training.Specialization}-{slot}.txt";
        try
        {
            if (action == "save-kit")
            {
                if (carried.Count is 0 or > 64)
                    return "Для сборки нужно от 1 до 64 предметов из лавки Седого.";
                files.CreateDir(directory);
                files.WriteAllText(path, string.Join("\n", carried));
                return $"Сборка {slot} сохранена: {training.Name}. Предметов: {carried.Count}.";
            }
            if (!files.Exists(path))
                return $"Сборка {slot} пуста: {training.Name}. Сначала сохраните снаряжение.";
            var saved = files.ReadAllText(path).Split('\n');
            if (saved.Length > 64 || saved.Any(id => !stock.ContainsKey(id)))
                return "Часть сборки недоступна. Сохраните новый список.";
            var missing = MissingItems(saved, carried);
            var price = missing.Sum(id => stock[id]);
            if (confirm)
            {
                if (price != quote.Price || !missing.SequenceEqual(quote.Missing) || !saved.SequenceEqual(quote.Saved))
                    return "Цена или состав изменились. Снова выберите сборку.";
                return IssueLoadout(user, owner, training, missing, price);
            }
            quote.Account = owner;
            quote.Training = training;
            quote.Trader = trader;
            quote.Slot = slot;
            quote.Saved = saved;
            quote.Missing = missing;
            quote.Price = price;
            quote.Token = Guid.NewGuid().ToString("N");
            quote.Expires = _timing.CurTime + TimeSpan.FromMinutes(1);
            ShowQuote(quote, rows);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Waypoint loadout unavailable: {e.Message}");
            return "Не удалось открыть список снаряжения.";
        }
    }

    private static void ShowQuote(PveLoadoutQuoteComponent quote, List<string[]> rows)
    {
        foreach (var group in quote.Saved.GroupBy(id => id))
        {
            var count = quote.Missing.Count(id => id == group.Key);
            var label = count == 0 ? $"Уже есть × {group.Count()}" : $"Докупить {count} из {group.Count()}";
            rows.Add([group.Key, "kit-item", label]);
        }
        if (quote.Missing.Length > 0)
            rows.Add([$"Подтвердить: сборка {quote.Slot} · ${quote.Price}", "confirm", quote.Token]);
        else
            rows.Add([$"Сборка {quote.Slot} в наличии · $0", "kit-complete", ""]);
    }

    private static string[] MissingItems(string[] wanted, List<string> carried) =>
        wanted.Where(id => !carried.Remove(id)).ToArray();

    private List<string> CarriedStock(EntityUid user, Dictionary<string, int> stock)
    {
        var items = new List<string>();
        var pending = new Queue<EntityUid>();
        var slots = _inventory.GetSlotEnumerator(user);
        while (slots.NextItem(out var worn))
            pending.Enqueue(worn);
        foreach (var held in _hands.EnumerateHeld(user))
            pending.Enqueue(held);
        while (pending.TryDequeue(out var item))
        {
            if (TerminatingOrDeleted(item) || EntityManager.IsQueuedForDeletion(item))
                continue;
            var proto = MetaData(item).EntityPrototype;
            if (proto != null && stock.ContainsKey(proto.ID))
                items.Add(proto.ID);
            // Count factory contents with their parent, but keep separately fitted parts in the list.
            if (TryComp(item, out StorageComponent? bag) &&
                proto?.TryGetComponent<StorageFillComponent>("StorageFill", out _) != true)
            {
                foreach (var child in bag.Container.ContainedEntities)
                    pending.Enqueue(child);
            }
            if (TryComp(item, out ItemSlotsComponent? slotsComp) &&
                _loadoutSlots.TryGetSlot(item, "gun_magazine", out var magazine, slotsComp) &&
                magazine.Item is { } inserted && magazine.StartingItem?.Id != MetaData(inserted).EntityPrototype?.ID)
                pending.Enqueue(inserted);
            if (!TryComp(item, out AttachableHolderComponent? holder) || !TryComp(item, out ContainerManagerComponent? manager))
                continue;
            foreach (var container in _containers.GetAllContainers(item, manager))
            {
                var slotId = container.ID;
                if (!slotId.StartsWith("rmc-aslot-", StringComparison.Ordinal) || container.ContainedEntities is not [var mod])
                    continue;
                var defaults = holder.StartingAttachments;
                if (!defaults.TryGetValue(slotId, out var original) || original.Id != MetaData(mod).EntityPrototype?.ID)
                    pending.Enqueue(mod);
            }
        }
        return items;
    }

    private string IssueLoadout(EntityUid user, Guid owner, PveTraining training, string[] missing, int price)
    {
        if (missing.Length == 0)
            return "Комплект уже при вас. Занятые слоты оставлены как есть.";
        if (_stash.Cash(user).Sum(c => (long) c.Comp.Count) < price)
            return $"Не хватает наличных. Нужно ${price}.";
        var issued = new List<EntityUid>();
        try
        {
            foreach (var id in missing)
            {
                var item = Spawn(id, Transform(user).Coordinates);
                issued.Add(item);
                if (!PlaceLoadoutItem(user, item))
                    return $"Нет места: {Loc.GetString($"pve-stock-{id}")}. Заказ отменён.";
            }
            if (!TryComp(user, out ActorComponent? actor) || actor.PlayerSession.UserId.UserId != owner ||
                !TryComp(user, out PveClassComponent? role) || role.Training != training ||
                missing.Any(id => !CanBuy(user, id)) || issued.Any(item => !Carried(item)) || !Charge(user, price))
                return "Заказ отменён. Проверьте снаряжение и наличные.";
            issued.Clear();
            return $"Получено предметов: {missing.Length}. Списано: ${price}.";
        }
        finally
        {
            for (var i = issued.Count - 1; i >= 0; i--)
            {
                if (Exists(issued[i]))
                    Del(issued[i]);
            }
        }

        bool Carried(EntityUid item)
        {
            while (!TerminatingOrDeleted(item) && !EntityManager.IsQueuedForDeletion(item) &&
                   _containers.TryGetContainingContainer(item, out var parent))
            {
                if (parent.Owner == user)
                    return true;
                item = parent.Owner;
            }
            return false;
        }
    }

    private bool PlaceLoadoutItem(EntityUid user, EntityUid item)
    {
        if (TryComp(item, out ClothingComponent? clothing) && _inventory.TryGetSlots(user, out var slots))
        {
            foreach (var slot in slots)
            {
                if ((slot.SlotFlags & clothing.Slots) != 0 && !_inventory.TryGetSlotEntity(user, slot.Name, out _) &&
                    _inventory.TryEquip(user, item, slot.Name, silent: true))
                    return true;
            }
        }
        foreach (var slot in new[] { "belt", "back", "pocket1", "pocket2", "outerClothing" })
        {
            if (_inventory.TryGetSlotEntity(user, slot, out var bag) && TryComp(bag, out StorageComponent? storage) &&
                MetaData(bag.Value).EntityPrototype?.TryGetComponent<StorageFillComponent>("StorageFill", out _) != true &&
                _loadoutStorage.CanInsert(bag.Value, item, user, out _, storage, ignoreStacks: true) &&
                _loadoutStorage.Insert(bag.Value, item, out _, user, storage, playSound: false, stackAutomatically: false))
                return true;
        }
        return !_inventory.TryGetSlotEntity(user, "pocket1", out _) && _inventory.TryEquip(user, item, "pocket1", silent: true) ||
            !_inventory.TryGetSlotEntity(user, "pocket2", out _) && _inventory.TryEquip(user, item, "pocket2", silent: true) ||
            _hands.TryPickupAnyHand(user, item, animate: false);
    }
}
