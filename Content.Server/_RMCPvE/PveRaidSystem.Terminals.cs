using System.Linq;
using Robust.Shared.Prototypes;
using Content.Server.Administration.Systems;
using Content.Shared._RMCPvE;
using Content.Shared.ActionBlocker;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Storage;
using Robust.Shared.Player;

namespace Content.Server._RMCPvE;

public sealed partial class PveRaidSystem
{
    [Dependency] private readonly SharedUserInterfaceSystem _ui = default!;
    [Dependency] private readonly SharedHandsSystem _hands = default!;
    [Dependency] private readonly SharedInteractionSystem _interaction = default!;
    [Dependency] private readonly ActionBlockerSystem _blocker = default!;
    [Dependency] private readonly RejuvenateSystem _medical = default!;

    private static readonly Dictionary<PveService, string[]> Supplies = new()
    {
        [PveService.Arms] = ["RMCWeaponRifleM54CStripped", "CMMagazineRifleM54C", "CMWeaponPistolM1984", "CMMagazinePistolM1984"],
        [PveService.Gear] = ["CMBackpackMarine", "CMSatchelMarine", "ArmorHelmetM10", "CMArmorM3Light", "CMArmorM3Medium", "CMArmorM3Heavy"],
        [PveService.Food] = ["CMMRE", "CMDrinkWEYAWaterBottle30"],
        [PveService.Med] = ["CMGauze10", "CMOintment10", "CMTricordrazineAutoInjectorNoSkill", "CMInaprovalineAutoInjector"],
        [PveService.Trade] = ["RMCWeaponSMGM63ExtendedFilled", "CMMagazineSMGM63Ext", "RMCWeaponShotgunM42A2Filled", "CMMagazineRifleM54CAP"],
    };

    private bool InDropship(EntityUid user, EntityUid terminal)
    {
        var xf = Transform(user);
        var station = Transform(terminal);
        return xf.ParentUid == station.ParentUid && Math.Abs(xf.LocalPosition.X - station.LocalPosition.X) <= 2.5f &&
            xf.LocalPosition.Y - station.LocalPosition.Y is >= -3 and <= 3;
    }

    private bool Issue(EntityUid user, PveService service, string prototype)
    {
        if (!Supplies.TryGetValue(service, out var stock) || !stock.Contains(prototype))
            return false;

        var payment = _hands.GetActiveItem(user);
        if (service == PveService.Trade && (payment == null ||
            MetaData(payment.Value).EntityPrototype?.ID != "CMFirstAidKitFilled" ||
            !TryComp(payment, out StorageComponent? kit) || kit.Container.ContainedEntities.Count != 0 ||
            !_hands.CanDrop(user, payment.Value)))
            return false;

        var item = Spawn(prototype, Transform(user).Coordinates);
        if (!_hands.TryPickupAnyHand(user, item))
        {
            Del(item);
            return false;
        }
        if (service == PveService.Trade)
            Del(payment!.Value);
        return true;
    }

    private void OnSelect(Entity<PveTerminalComponent> ent, ref PveSelect msg)
    {
        var user = msg.Actor;
        var service = ent.Comp.Service;
        if (!_ui.IsUiOpen(ent.Owner, PveTerminalKey.Main, user) || !CanTravel(user) ||
            !_blocker.CanInteract(user, ent.Owner) || !_interaction.InRangeUnobstructed(user, ent.Owner) ||
            !TryComp(user, out ActorComponent? actor))
            return;

        if (service is not (PveService.Call or PveService.Return) && !HasComp<PveHubMapComponent>(Transform(user).MapUid))
            return;

        var rows = new List<string[]>();
        void Add(string label, string action, string value = "") => rows.Add([label, action, value]);
        var action = msg.Action;
        var value = msg.Value;
        var result = "";
        var brief = "Выберите предмет. Нужна свободная рука.";
        switch (service)
        {
            case PveService.Call:
            case PveService.Return:
                var call = service == PveService.Call;
                brief = call ? "Северная полоса  /  Встаньте между огнями.\nЗаберите диск до отправления." :
                    "Все выжившие должны стоять в проходе.\nГруз — в шкафы или на пол прохода.\nЧерез 30 с без связи боец останется на планете.";
                Add(call ? "Вызвать «Аламо»" : "Вернуться на Waypoint", "flight");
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
                brief = "Личный шкаф  /  Оружие, боезапас, медицина, сумки\nДля выдачи освободите активную руку.";
                Add("Убрать предмет из активной руки", "put");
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
                    }, (id, name) => Add($"Забрать  ·  {name}  /  {id.ToString("N")[..6]}", "take", id.ToString("N"))))
                    result = "Хранилище недоступно";
                else if (rows.Count == 1 && result == "")
                    result = "Шкаф пуст";
                break;
            case PveService.Ops:
            case PveService.Launch:
                var aboard = service == PveService.Launch;
                if (action is "invite" or "join" or "contract" or "leave" or "ready" or "unready")
                {
                    if (!SquadOrder(user, action is "invite" or "join" or "contract" ? [action, value] : [action]))
                        result = "Состав изменился. Обновите список.";
                }
                _squads.TryGetValue(user, out var squad);
                var leader = squad == null || squad.Members[0] == user;
                if (aboard && action == "launch" && squad != null && leader)
                {
                    if (squad.Members.All(member => InDropship(member, ent.Owner)) && TryDeploy(user, out _))
                    {
                        _ui.CloseUi(ent.Owner, PveTerminalKey.Main, user);
                        return;
                    }
                    result = "Все должны быть в салоне, стоять и подтвердить готовность.";
                }
                brief = aboard ? "Высадка  /  Соберитесь в проходе, не садитесь." : "Операции  /  После выбора идите на север в «Аламо».";
                if (squad != null)
                {
                    brief += $"\n{ContractName(squad.Contract)}  ·  {squad.Ready.Count}/{squad.Members.Count} готовы";
                    foreach (var member in squad.Members)
                        brief += $"\n{(squad.Ready.Contains(member) ? "✓" : "–")} {Username(member)}{(member == squad.Members[0] ? "  ·  лидер" : "")}";
                    var ready = squad.Ready.Contains(user);
                    Add(ready ? "Снять готовность" : "Готов к высадке", ready ? "unready" : "ready");
                    if (leader && aboard)
                        Add("Начать высадку", "launch");
                    Add("Покинуть отряд", "leave");
                }
                else
                    brief += "\nВыберите задание для себя или примите приглашение.";
                foreach (var player in _players.Sessions)
                {
                    if (player.AttachedEntity is not { } target || target == user || !CanTravel(target) ||
                        Transform(target).MapUid != Transform(user).MapUid)
                        continue;
                    if (!_squads.TryGetValue(target, out var other))
                    {
                        if (leader && (squad == null || squad.Members.Count < 4))
                            Add($"Пригласить  ·  {player.Name}", "invite", player.Name);
                    }
                    else if (squad == null && other.Members[0] == target && other.Invitations.Contains(user))
                        Add($"Вступить  ·  {player.Name}", "join", player.Name);
                }
                if (leader)
                {
                    foreach (var contract in new[] { "lv624", "ambush", "disk", "free" })
                    {
                        if (contract != squad?.Contract)
                            Add(ContractName(contract), "contract", contract);
                    }
                }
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
                if (service == PveService.Trade)
                    brief = "Цена за позицию — один пустой футляр контрактной\nаптечки в активной руке. Освободите вторую руку.";
                foreach (var id in Supplies[service])
                    Add(_catalog.Index<Robust.Shared.Prototypes.EntityPrototype>(id).Name, "issue", id);
                if (action == "issue")
                    result = Issue(user, service, value) ? "Предмет выдан" : "Проверьте свободную руку и условия выдачи.";
                break;
        }
        _ui.ServerSendUiMessage(ent.Owner, PveTerminalKey.Main,
            new PvePanel(Name(ent.Owner), brief, result, rows.ToArray()), user);
    }

    [Dependency] private readonly Robust.Shared.Prototypes.IPrototypeManager _catalog = default!;

    private static string ContractName(string contract) => contract switch
    {
        "lv624" => "LV-624  /  Южная колония · диск · патрули",
        "ambush" => "Засада  /  Диск · контакт через 12 секунд",
        "disk" => "Учебная зона  /  Забрать диск без боя",
        _ => "Свободная высадка  /  Без награды",
    };
}
