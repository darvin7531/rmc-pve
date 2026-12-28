using System.Linq;
using Content.Shared._RMC14.ParaDrop;
using Content.Shared._RMC14.Armor;
using Content.Shared._RMC14.TacticalMap;
using Content.Shared.Inventory;
using Robust.Shared.Prototypes;
using Content.Server.Administration.Systems;
using Content.Shared._RMCPvE;
using Content.Shared.ActionBlocker;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Stacks;
using Content.Shared.Weapons.Ranged.Components;
using Content.Server.Stack;
using Robust.Shared.Containers;
using Robust.Shared.Player;

namespace Content.Server._RMCPvE;

public sealed partial class PveRaidSystem
{
    [Dependency] private readonly SharedUserInterfaceSystem _ui = default!;
    [Dependency] private readonly SharedHandsSystem _hands = default!;
    [Dependency] private readonly InventorySystem _inventory = default!;
    [Dependency] private readonly ActionBlockerSystem _blocker = default!;
    [Dependency] private readonly RejuvenateSystem _medical = default!;

    [Dependency] private readonly StackSystem _stacks = default!;
    [Dependency] private readonly IPrototypeManager _catalog = default!;
    [Dependency] private readonly SharedSolutionContainerSystem _solutions = default!;

    // Free goods have no resale value; everything else is bought back at half price.
    internal static readonly Dictionary<PveService, (string Category, string Id, int Price)[]> Supplies = BuildSupplies();

    private static Dictionary<PveService, (string Category, string Id, int Price)[]> BuildSupplies()
    {
        var stock = BaseStock();
        foreach (var group in PveClassEquipment.AdditionalStock.GroupBy(entry => entry.Service))
            stock[group.Key] = [.. stock[group.Key], .. group.Select(s => (s.Category, s.Id, s.Price))];
        return stock;
    }

    private static Dictionary<PveService, (string Category, string Id, int Price)[]> BaseStock() => new()
    {
        [PveService.Arms] =
        [
            ("Винтовки", "RMCWeaponRifleM54CStripped", 0),
            ("Пистолеты", "CMWeaponPistolM1984", 0),
            ("ПП", "WeaponSMGM63", 350),
            ("ПП", "RMCWeaponSMGM63ExtendedFilled", 450),
            ("Дробовики", "WeaponShotgunM42A1", 300),
            ("Дробовики", "RMCWeaponShotgunM42A2Filled", 400),
            ("Винтовки", "RMCWeaponRifleM54CE2", 900),
            ("Снайпер", "CMM96SSniperRifle", 1000),
            ("Разведчик", "WeaponRifleM4SPRCustom", 750),
            ("Гренадёр", "WeaponLauncherM83", 1100),
            ("Подрывник", "RMCWeaponLauncherM5ATL", 1200),
            ("Огнемёты", "RMCWeaponFlamer", 600),
            ("Огнемёты", "RMCWeaponFlamerSpec", 850),
        ],
        [PveService.Ammo] =
        [
            ("M54C", "CMMagazineRifleM54C", 0),
            ("M54C", "CMMagazineRifleM54CExt", 60),
            ("M54C", "CMMagazineRifleM54CAP", 80),
            ("M54C", "RMCMagazineRifleM54CIncendiary", 120),
            ("M54C", "RMCMagazineRifleM54CHEAP", 150),
            ("M1984", "CMMagazinePistolM1984", 0),
            ("M1984", "RMCMagazinePistolM1984HP", 30),
            ("M1984", "RMCMagazinePistolM1984AP", 40),
            ("M63", "CMMagazineSMGM63", 30),
            ("M63", "CMMagazineSMGM63Ext", 60),
            ("M63", "CMMagazineSMGM63AP", 80),
            ("Дробь", "CMShellShotgunBuckshot", 20),
            ("Дробь", "CMShellShotgunSlugs", 20),
            ("M54CE2", "CMMagazineRifleM54CE2", 180),
            ("Снайпер", "CMMagazineSniperM96S", 150),
            ("Разведчик", "RMCMagazineRifleM4SPRA19", 100),
            ("Гранаты", "CMGrenadeFrag", 80),
            ("Гранаты", "CMGrenadeHighExplosive", 80),
            ("Подрывник", "RMCRocket84mm", 240),
            ("Топливо", "RMCTankFlamer", 80),
            ("Топливо", "RMCTankFlamerLarge", 200),
            ("Топливо", "PveWeldingFuel", 64),
        ],
        [PveService.Mods] =
        [
            ("Прицелы", "RMCAttachmentS5RedDotSight", 100),
            ("Прицелы", "RMCAttachmentS6ReflexSight", 100),
            ("Прицелы", "RMCAttachmentS5MicroRedDotSight", 80),
            ("Прицелы", "RMCAttachmentS42xTelescopicMiniscope", 180),
            ("Прицелы", "RMCAttachmentS84xTelescopicScope", 250),
            ("Прицелы", "RMCAttachmentRailFlashlight", 40),
            ("Прицелы", "RMCAttachmentMagneticHarness", 150),
            ("Ствол", "RMCAttachmentSuppressor", 120),
            ("Ствол", "RMCAttachmentSuppressorCompact", 90),
            ("Ствол", "RMCAttachmentExtendedBarrel", 150),
            ("Ствол", "RMCAttachmentBarrelCharger", 200),
            ("Ствол", "RMCAttachmentRecoilCompensator", 150),
            ("Ствол", "RMCAttachmentShotgunChoke", 120),
            ("Рукояти", "RMCAttachmentVerticalGrip", 100),
            ("Рукояти", "RMCAttachmentAngledGrip", 100),
            ("Рукояти", "RMCAttachmentLaserSight", 100),
            ("Рукояти", "RMCAttachmentBipod", 120),
            ("Рукояти", "RMCAttachmentGyroscopicStabilizer", 180),
            ("Подствольные", "RMCAttachmentU1GrenadeLauncher", 400),
            ("Подствольные", "RMCAttachmentU7UnderbarrelShotgun", 350),
            ("Подствольные", "RMCAttachmentMiniFlamethrower", 350),
            ("Подствольные", "RMCAttachmentUnderbarrelExtinguisher", 100),
            ("Приклады", "RMCAttachmentM54CStockCollapsible", 80),
            ("Приклады", "RMCAttachmentM54CStockSolid", 80),
            ("Приклады", "RMCAttachmentM63StockCollapsible", 80),
            ("Приклады", "RMCAttachmentM42A2CollapsibleStock", 80),
        ],
        [PveService.Gear] =
        [
            ("Броня", "CMArmorM3Light", 0),
            ("Броня", "CMArmorM3Medium", 0),
            ("Броня", "CMArmorM3Heavy", 0),
            ("Броня", "ArmorHelmetM10", 0),
            ("Сумки", "CMBackpackMarine", 0),
            ("Сумки", "CMSatchelMarine", 0),
            ("Сумки", "CMSatchelMarineIntel", 240),
            ("Пояса", "CMBeltMarine", 0),
            ("Пояса", "RMCM276ShotgunShellLoadingRig", 130),
            ("Пояса", "CMBeltMedical", 150),
            ("Подсумки", "RMCPouchMagazine", 0),
            ("Подсумки", "RMCPouchMagazineLarge", 90),
            ("Подсумки", "RMCPouchMagazinePistolLarge", 70),
            ("Подсумки", "RMCPouchShotgunLarge", 80),
            ("Подсумки", "RMCPouchMedical", 100),
            ("Подсумки", "RMCPouchGeneralLarge", 120),
            ("Форма", "JumpsuitMarine", 0),
            ("Форма", "CMBootsBlackFilled", 0),
            ("Форма", "CMHandsBlackMarine", 0),
            ("Форма", "RMCFlashlight", 0),
            ("Связь и карта", "CMHeadsetAlpha", 0),
            ("Инженер", "CMFoldingBarricade", 180),
            ("Инженер", "RMCTacticalPrybar", 100),
            ("Инженер", "RMCWelderIndustrialHighCapacity", 240),
            ("Инженер", "RMCWeldingGogglesSuperior", 120),
        ],
        [PveService.Food] =
        [
            ("Питание", "CMMRE", 0),
            ("Питание", "CMDrinkWEYAWaterBottle30", 0),
        ],
        [PveService.Med] =
        [
            ("Перевязка", "CMGauze10", 0),
            ("Перевязка", "CMOintment10", 0),
            ("Инъекторы", "CMTricordrazineAutoInjectorNoSkill", 0),
            ("Инъекторы", "CMInaprovalineAutoInjector", 0),
            ("Аптечки", "CMFirstAidKitFilled", 1000),
            ("Медик", "CMSurgicalLine", 200),
            ("Медик", "CMSynthGraft", 200),
            ("Медик", "CMDefibrillator", 500),
            ("Питание приборов", "PveDefibPack", 100),
        ],
    };

    private static readonly Dictionary<string, int> Prices = Supplies.Values.SelectMany(s => s).ToDictionary(s => s.Id, s => s.Price);

    private TimeSpan _nextBriefing;

    private void RefreshPanels()
    {
        var terminals = EntityQueryEnumerator<PveTerminalComponent>();
        while (terminals.MoveNext(out var uid, out var terminal))
        {
            if (terminal.Service is PveService.Locker or PveService.Call)
                continue;
            foreach (var player in _players.Sessions)
            {
                if (player.AttachedEntity is { } user && _ui.IsUiOpen(uid, PveTerminalKey.Main, user))
                    ShowPanel((uid, terminal), user, "", "");
            }
        }
    }

    private bool InDropship(EntityUid user, EntityUid deck)
    {
        var xf = Transform(user);
        return xf.ParentUid == deck && xf.GridUid == deck && CanTravel(user) &&
            !HasComp<ParaDroppableComponent>(user) &&
            xf.LocalPosition is { X: >= 23 and < 26, Y: >= 21 and < 28 };
    }

    internal int ResaleValue(EntityUid item)
    {
        // Cash left inside a sold kit goes back to the seller.
        if (TryComp(item, out StackComponent? bills) && bills.StackTypeId == "Dollar")
            return bills.Count;
        var id = MetaData(item).EntityPrototype?.ID;
        if (id != null && _catalog.TryIndex<PveSalvagePrototype>(id, out var salvage))
            return salvage.Price;
        var value = id == null ? 0 : Prices.GetValueOrDefault(id) / 2;
        if (id != null && (id == "CMFirstAidKitFilled" || PveClassEquipment.CorpsmanStock.Any(row => row.Id == id)))
            value = CorpsmanValue(item, id, value);
        else if (id != null && PveClassEquipment.EngineerStock.Any(row => row.Id == id))
            value = EngineerValue(item, id, value);
        else if (id is "RMCKitLoader" or "RMCKitSpotter")
            value = 0; // A kit's contents are priced individually; its empty shell is not for resale.
        else if (id == "RMCBeltGrenadeLargeFilled")
            value = Prices["RMCBeltGrenadeLarge"] / 2;
        else if (id == "RMCBackpackBroiler")
            value -= (Prices["RMCTankFlamerLarge"] + Prices["RMCTankFlamerLargeB"] + Prices["RMCTankFlamerLargeX"]) / 2;
        else if (id is "CMFireExtinguisher" or "CMFireExtinguisherPortable" or "RMCTankFlamerLargeB" or "RMCTankFlamerLargeX")
        {
            var solution = id.StartsWith("CMFireExtinguisher") ? "spray" : "rmc_flamer_tank";
            if (!_solutions.TryGetSolution(item, solution, out _, out var fluid))
                return 0;
            value = (fluid.Volume * value).Int() / fluid.MaxVolume.Int();
        }
        else if (id == "CMFoldingBarricade")
            value *= _stacks.GetCount(item);
        else if (id == "RMCWeaponFlamer")
            value -= Prices["RMCTankFlamer"] / 2; // The included tank is valued as a child below.
        else if (id is "RMCTankFlamer" or "RMCTankFlamerLarge" or "PveWeldingFuel" or
                 "RMCWelderIndustrialHighCapacity" or "RMCAttachmentMiniFlamethrower")
        {
            var welding = id is "PveWeldingFuel" or "RMCWelderIndustrialHighCapacity";
            if (!_solutions.TryGetSolution(item, welding ? "Welder" : "rmc_flamer_tank", out _, out var fuel))
                return 0;
            // Pay the same rate per unit in the tool and in its refill.
            var refill = welding ? "PveWeldingFuel" : "RMCTankFlamer";
            var capacity = welding ? 80 : 100;
            var empty = id is "RMCAttachmentMiniFlamethrower" or "RMCWelderIndustrialHighCapacity"
                ? value - Prices[refill] / 2 * fuel.MaxVolume.Int() / capacity : 0;
            value = empty + (fuel.Volume * (Prices[refill] / 2)).Int() / capacity;
        }
        else if (id is "CMDefibrillator" or "PveDefibPack")
        {
            var charge = new Content.Server.Power.Components.GetChargeEvent();
            RaiseLocalEvent(item, ref charge);
            var pack = Prices["PveDefibPack"] / 2;
            value = value - pack + (int) (pack * charge.CurrentCharge / 1000);
        }
        else if (id is "WeaponLauncherM83" or "RMCWeaponLauncherM5ATL")
        {
            // Factory rounds are counters. Reloaded rounds are physical children, valued below.
            var round = id == "WeaponLauncherM83" ? "CMGrenadeHighExplosive" : "RMCRocket84mm";
            value += Comp<BallisticAmmoProviderComponent>(item).UnspawnedCount * (Prices[round] / 2);
        }
        else if (id != null && Supplies[PveService.Ammo].Any(s => s.Id == id))
        {
            if (TryComp(item, out BallisticAmmoProviderComponent? magazine))
                value = magazine.Capacity > 0 ? value * magazine.Count / magazine.Capacity : 0;
            else if (TryComp(item, out StackComponent? shells))
                value = value * shells.Count / 5;
        }
        if (!TryComp(item, out ContainerManagerComponent? containers))
            return value;
        foreach (var container in _containers.GetAllContainers(item, containers))
        {
            foreach (var child in container.ContainedEntities)
                value += ResaleValue(child);
        }
        return value;
    }

    // Keep the original stock groups for pricing and weapon validation, but serve them at a single counter.
    private static readonly (string Category, string Id, int Price)[] Outfitter =
        new[] { PveService.Arms, PveService.Ammo, PveService.Mods, PveService.Gear }
            .SelectMany(group => Supplies[group].Select(entry =>
            {
                var section = group switch
                {
                    PveService.Arms => "Оружие",
                    PveService.Ammo => "Боеприпасы",
                    PveService.Mods => "Обвесы",
                    _ => "Снаряжение",
                };
                return ($"{section}/{entry.Category}", entry.Id, entry.Price);
            })).ToArray();

    private static (string Category, string Id, int Price)[] Stock(PveService service) =>
        service == PveService.Arms ? Outfitter : Supplies[service];

    // Filter before sending rows: hidden items must not produce tabs or search results.
    internal IEnumerable<(string Category, string Id, int Price)> VisibleStock(EntityUid user, PveService service)
    {
        var offers = Stock(service).Where(entry => CanBuy(user, entry.Id));
        // The client opens the first category of each department.
        if (service != PveService.Arms || !TryComp(user, out PveClassComponent? assigned) ||
            assigned.Training.Class != PveClass.Specialist)
            return offers;
        return offers.OrderByDescending(entry => PveClassEquipment.RequiredTraining(entry.Id) == assigned.Training);
    }

    private bool CanBuy(EntityUid user, string prototype) =>
        PveClassEquipment.RequiredTraining(prototype) is not { } required ||
        TryComp(user, out PveClassComponent? assigned) && PveClassEquipment.Qualifies(assigned.Training, prototype, required);

    internal bool Buy(EntityUid user, PveService service, string prototype)
    {
        var offer = Stock(service).FirstOrDefault(s => s.Id == prototype);
        if (offer.Id == null || !CanBuy(user, offer.Id))
            return false;

        if (_stash.Cash(user).Sum(c => (long) c.Comp.Count) < offer.Price)
            return false;

        var item = Spawn(prototype, Transform(user).Coordinates);
        if (_hands.TryPickupAnyHand(user, item) && _hands.IsHolding(user, item) &&
            CanBuy(user, offer.Id) && Charge(user, offer.Price))
            return true;
        Del(item);
        return false;
    }

    private bool Charge(EntityUid user, int due)
    {
        var cash = _stash.Cash(user);
        if (cash.Sum(c => (long) c.Comp.Count) < due)
            return false;
        foreach (var bills in cash)
        {
            if (due == 0)
                break;
            var paid = Math.Min(due, bills.Comp.Count);
            _stacks.SetCount(bills, bills.Comp.Count - paid, bills.Comp);
            due -= paid;
        }
        return true;
    }

    private int Quote(EntityUid item, PveService service)
    {
        if (!_stash.Supported(item) || MetaData(item).EntityPrototype is not { } proto)
            return 0;
        if (_catalog.TryIndex<PveSalvagePrototype>(proto.ID, out var salvage))
            return service == PveService.Arms ? salvage.Price : 0;
        return Stock(service).Any(s => s.Id == proto.ID) ? ResaleValue(item) : 0;
    }

    private string SaleToken(EntityUid item, int amount) => $"{GetNetEntity(item)}:{amount}";

    private int Sell(EntityUid user, PveService service, string token)
    {
        if (_hands.GetActiveItem(user) is not { } item || !_hands.CanDrop(user, item) ||
            _hands.GetActiveItem(user) != item || TerminatingOrDeleted(item))
            return 0;

        var value = Quote(item, service);
        if (value <= 0 || token != SaleToken(item, value))
            return 0;

        PayForItem(user, item, value);
        return value;
    }

    private void PayForItem(EntityUid user, EntityUid item, int value)
    {
        Del(item);
        _stacks.TryMergeToHands(_stacks.Spawn(value, "Dollar", Transform(user).Coordinates), user);
    }

    private void OnSelect(Entity<PveTerminalComponent> ent, ref PveSelect msg)
        => ShowPanel(ent, msg.Actor, msg.Action, msg.Value);

    private void ShowPanel(Entity<PveTerminalComponent> ent, EntityUid user, string action, string value)
    {
        var service = ent.Comp.Service;
        if (!_ui.IsUiOpen(ent.Owner, PveTerminalKey.Main, user) || !CanTravel(user) ||
            !_blocker.CanInteract(user, ent.Owner) || !_interaction.InRangeUnobstructed(user, ent.Owner) ||
            !TryComp(user, out ActorComponent? actor))
            return;

        if (service is not (PveService.Call or PveService.Return) && !HasComp<PveHubMapComponent>(Transform(user).MapUid))
            return;

        var rows = new List<string[]>();
        void Add(string label, string action, string value = "") => rows.Add([label, action, value]);
        var result = "";
        var heading = "";
        string? contract = null;
        PveQuestOffer[]? offers = null;
        var canPlan = false;
        long balance = 0;
        string brief;
        switch (service)
        {
            case PveService.Call:
            case PveService.Return:
                var call = service == PveService.Call;
                heading = "Маяк эвакуации";
                brief = "Встаньте между огнями. После вызова дождитесь открытия ворот.";
                if (call)
                    Add("Вызвать «Аламо»", "flight");
                else
                {
                    if (Transform(user).MapUid is not { } sector || !TryComp(sector, out PveRaidMapComponent? flight) || flight.Closed ||
                        !flight.Accounts.ContainsKey(user) || flight.Alamo is not { } ship || Transform(ent.Owner).ParentUid != ship)
                        return;

                    heading = Loc.GetString(flight.Quest.Title);
                    brief = Loc.GetString("pve-evac-brief");
                    var cargo = new List<EntityUid>();
                    CollectCargo(ship, cargo);
                    foreach (var (member, tag) in flight.Tags)
                    {
                        if (Exists(member) && !_mobs.IsDead(member))
                            continue;
                        if (Exists(member) && InReturnAisle(member, ship))
                            Add(Loc.GetString("pve-body-aboard", ("name", Name(member)), ("pay", $"${BodyPay}")), "recovery");
                        if (Aboard(tag, flight, cargo, ship))
                            Add(Name(tag), "recovery");
                    }
                    if (flight.Objectives.Count > 0)
                    {
                        var account = flight.Accounts[user].UserId;
                        var mentor = flight.Mentors.Contains(account);
                        var reward = PayoutFor(flight, account, Reward(flight, cargo, ship, Add, mentor));
                        var payee = flight.Mentors.Count > 0 ? "вам" : "каждому";
                        Add(mentor ? "Наставничество" : "Выплата", "objective", reward > 0 ? $"${reward} {payee}" : "");
                    }
                    var waiting = false;
                    var patients = 0;
                    foreach (var passenger in flight.Accounts.Keys)
                    {
                        if (!Exists(passenger))
                            continue;
                        var medical = MedicalStatus(passenger, ship);
                        if (medical == null && !MustWait(sector, flight, passenger))
                            continue;
                        var inAisle = InReturnAisle(passenger, ship);
                        if (medical != null)
                            patients++;
                        waiting |= !inAisle && medical == null;
                        var status = medical ?? (inAisle ? "aboard" : _buckle.IsBuckled(passenger) ? "buckled" : "away");
                        Add(passenger == user ? $"{Name(passenger)}  ·  вы" : Name(passenger), "passenger", status);
                    }
                    if (HasUnlistedPassenger(flight, ship))
                    {
                        brief = Loc.GetString("pve-evac-unlisted");
                        waiting = true;
                    }
                    else if (patients > 1)
                        brief = Loc.GetString("pve-evac-full");
                    Add("Вернуться на Waypoint", waiting || patients > 1 ? "" : "flight");
                }
                if (action == "flight")
                {
                    if (call ? TryCall(user) : TryReturn(user))
                    {
                        _ui.CloseUi(ent.Owner, PveTerminalKey.Main, user);
                        return;
                    }
                    result = call ? "Проверьте позицию и наличие корабля." : "Дождитесь отряда и отстегните ремни.";
                }
                break;
            case PveService.Locker:
                Add("Положить из активной руки", "put");
                if (action is "put" or "take")
                {
                    string[] order = action == "put" ? ["put"] : ["take", value];
                    result = _stash.Execute(user, order, actor.PlayerSession, _ => { }) ?
                        (action == "put" ? "Сохранено" : "Получено") : "Проверьте руку и содержимое предмета.";
                }
                if (!_stash.Execute(user, ["list"], actor.PlayerSession, text =>
                    {
                        if (text != Loc.GetString("cmd-pvestash-empty"))
                            _chat.DispatchServerMessage(actor.PlayerSession, text);
                    }, (id, proto, label) => rows.Add([label, "take", id.ToString("N"), proto?.ID ?? ""])))
                    result = "Хранилище недоступно";
                heading = rows.Count == 1 ? "Шкаф пуст" : $"На хранении: {rows.Count - 1}";
                brief = rows.Count == 1 ? "Возьмите в руку вещь, которую хотите оставить на базе." :
                    "Чтобы забрать вещь, освободите активную руку.";
                break;
            case PveService.Ops:
            case PveService.Launch:
                var aboard = service == PveService.Launch;
                if (action == "contract" && aboard && value != QuickQuest.ID)
                    return;
                if (action is "invite" or "join" or "contract" or "leave" or "ready" or "unready")
                {
                    if (!SquadOrder(user, action is "invite" or "join" or "contract" ? [action, value] : [action]))
                        result = "Состав изменился. Выберите действие ещё раз.";
                }
                _squads.TryGetValue(user, out var squad);
                var leader = squad == null || squad.Members[0] == user;
                if (aboard && action == "launch" && squad != null && leader)
                {
                    if (TryDeploy(user, out _))
                    {
                        _ui.CloseUi(ent.Owner, PveTerminalKey.Main, user);
                        return;
                    }
                    result = "Соберитесь в проходе и подтвердите готовность.";
                }
                contract = squad?.Quest.ID;
                if (!aboard)
                    offers = Offers(squad?.Members ?? [user], actor.PlayerSession.UserId.UserId);
                canPlan = !aboard && leader;
                heading = !aboard && squad == null ? "Доступные операции" : Loc.GetString((squad?.Quest ?? QuickQuest).Title);
                brief = (aboard, squad == null) switch
                {
                    (true, true) => "Быстрый вылет. Другие задания доступны за тактическим столом.",
                    (true, false) => "Встаньте между пультами. Не садитесь в кресла.",
                    (false, true) => "Примите задание. Затем можно пригласить до трёх бойцов или вылететь одному.",
                    _ => "Подтвердите готовность и идите на север к корме «Аламо».",
                };
                var locked = squad == null ? null : Locked(squad.Quest, squad.Members);
                if (locked != null)
                    brief = locked;
                else if (aboard && squad != null && IsMentor(squad.Quest, actor.PlayerSession.UserId.UserId))
                    brief = Loc.GetString("pve-mentor-terms", ("pay", $"${squad.Quest.MentorReward}")) + " " + brief;
                if (!aboard)
                {
                    bool Protected(string slot) => _inventory.TryGetSlotEntity(user, slot, out var item) && HasComp<CMArmorComponent>(item);
                    Add("Броня", "gear", Protected("outerClothing") ? "Надета" : "");
                    Add("Шлем", "gear", Protected("head") ? "Надет" : "");
                    Add("Гарнитура", "gear", HasComp<TacticalMapUserComponent>(user) ? "Карта доступна" : "");
                }
                if (squad != null)
                {
                    var boarded = true;
                    foreach (var member in squad.Members)
                    {
                        var missing = aboard && !InDropship(member, Transform(ent.Owner).ParentUid);
                        boarded &= !missing;
                        var name = Username(member) + (member == user ? "  ·  вы" : "") + (member == squad.Members[0] ? "  ·  лидер" : "");
                        var confirmed = squad.Ready.Contains(member);
                        Add(name, "member", missing ? (confirmed ? "ready-away" : "away") : (confirmed ? "ready" : "waiting"));
                    }
                    var ready = squad.Ready.Contains(user);
                    var allReady = squad.Ready.SetEquals(squad.Members);
                    Add(ready ? "Снять готовность" : "Готов к высадке", ready ? "unready" : "ready");
                    if (leader && aboard)
                        Add("Начать высадку", boarded && allReady && locked == null ? "launch" : "");
                    Add("Покинуть отряд", "leave");
                }
                foreach (var player in _players.Sessions)
                {
                    if (player.AttachedEntity is not { } target || target == user || !CanTravel(target) ||
                        Transform(target).MapUid != Transform(user).MapUid)
                        continue;
                    if (!_squads.TryGetValue(target, out var other))
                    {
                        if (leader && (squad != null ? squad.Members.Count < 4 : aboard))
                        {
                            if (squad != null && !CanJoin(squad, target))
                            {
                                Add(player.Name, "ineligible");
                                continue;
                            }
                            var sent = squad?.Invitations.Contains(target) == true;
                            var candidate = squad != null && IsMentor(squad.Quest, player.UserId.UserId)
                                ? $"{player.Name}  ·  {Loc.GetString("pve-mentor-role", ("pay", $"${squad.Quest.MentorReward}"))}"
                                : player.Name;
                            Add(candidate, sent ? "invited" : "invite", player.Name);
                        }
                    }
                    else if (squad == null && other.Members[0] == target && other.Invitations.Contains(user) &&
                             other.Members.Count < 4 && CanJoin(other, user))
                    {
                        var invitation = Loc.GetString(other.Quest.Title);
                        if (IsMentor(other.Quest, actor.PlayerSession.UserId.UserId))
                            invitation += "  ·  " + Loc.GetString("pve-mentor-role", ("pay", $"${other.Quest.MentorReward}"));
                        Add($"{player.Name}  ·  {invitation}", "join", player.Name);
                    }
                }
                if (aboard && squad == null)
                    Add($"Выбрать: {Loc.GetString(QuickQuest.Name)}", "contract", QuickQuest.ID);
                break;
            case PveService.Liaison:
            case PveService.Dispatcher:
                ShowJob(user, actor.PlayerSession.UserId.UserId, service, action, value, Add, out heading, out brief, out result);
                break;
            default:
                if (service == PveService.Med)
                {
                    Add("Пройти лечение", "heal");
                    if (action == "heal")
                    {
                        _medical.PerformRejuvenate(user);
                        result = "Лечение завершено";
                    }
                }
                if (action == "issue" && !CanBuy(user, value))
                    result = "Этот товар доступен другому классу.";
                else if (action == "issue")
                    result = Buy(user, service, value) ? $"Выдано: {Loc.GetString($"pve-stock-{value}")}" :
                        "Проверьте баланс и освободите руку.";
                else if (action == "insure" && service == PveService.Arms)
                    result = Loc.GetString(Insure(user, value) ? "pve-covered" : "pve-cover-failed");
                else if (action == "sell")
                {
                    var paid = Sell(user, service, value);
                    result = paid > 0 ? $"Продано за ${paid}" : "Этот предмет здесь не купят.";
                }
                if (service == PveService.Arms)
                    result = Loadouts(ent.Owner, user, action, value, rows) ?? result;
                balance = _stash.Cash(user).Sum(c => (long) c.Comp.Count);
                heading = $"Наличные: ${balance}";
                var full = _hands.CountFreeHands(user) == 0;
                brief = full ? "Руки заняты" : "Можно брать снаряжение";
                if (_hands.GetActiveItem(user) is { } offered && Quote(offered, service) is > 0 and var worth)
                {
                    var id = MetaData(offered).EntityPrototype!.ID;
                    var label = _catalog.HasIndex<PveSalvagePrototype>(id) ? Name(offered) : Loc.GetString($"pve-stock-{id}");
                    if (service == PveService.Arms && PolicyPrice(offered) is > 0 and var price)
                        Add(Loc.GetString("pve-cover-offer", ("fee", $"${price / 10}"), ("pay", $"${price / 2}")),
                            "insure", SaleToken(offered, price / 10));
                    else if (TryComp(offered, out PvePolicyComponent? policy))
                        Add(Loc.GetString(policy.Owner == actor.PlayerSession.UserId.UserId.ToString("N")
                            ? "pve-covered" : "pve-cover-other"), "");
                    Add($"Продать: {label} за ${worth}", "sell", SaleToken(offered, worth));
                }
                foreach (var (category, id, price) in VisibleStock(user, service))
                    rows.Add([_catalog.Index<EntityPrototype>(id).Name, balance < price ? "" : full ? "full" : "issue", id, id, price.ToString(), category]);
                break;
        }
        _ui.ServerSendUiMessage(ent.Owner, PveTerminalKey.Main,
            new PvePanel(service, Name(ent.Owner), heading, brief, result, rows.ToArray(), contract, canPlan, balance, offers), user);
    }
}
