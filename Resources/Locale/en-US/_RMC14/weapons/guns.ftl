cm-gun-unskilled = Похоже, вы не умеете обращаться с {RU-THE($gun)}.
cm-gun-no-ammo-message = Боеприпасы закончились!
cm-gun-use-delay = До следующего выстрела осталось {$seconds} с!
cm-gun-pump-examine = [bold]Перед выстрелом передёрните цевьё клавишей [color=cyan]«Уникальное действие»[/color] (по умолчанию пробел).[/bold]
cm-gun-pump-first-with = Сначала передёрните цевьё клавишей {$key}!
cm-gun-pump-first = Сначала передёрните цевьё!

rmc-breech-loaded-open-shoot-attempt = Сначала закройте затвор!
rmc-breech-loaded-not-ready-to-shoot = Сначала откройте и закройте затвор!
rmc-breech-loaded-closed-load-attempt = Сначала откройте затвор!
rmc-breech-loaded-closed-extract-attempt = Сначала откройте затвор!
rmc-breech-loaded-toggle-attempt-cooldown = Подождите немного, прежде чем снова {$action} затвор!
rmc-breech-loaded-open = открыть
rmc-breech-loaded-close = закрыть

rmc-wield-use-delay = Подождите {$seconds} с, прежде чем взять {RU-THE($wieldable)} обеими руками!
rmc-shoot-use-delay = Подождите {$seconds} с, прежде чем стрелять из {RU-THE($wieldable)}!

rmc-shoot-harness-required = Нужна подвесная система
rmc-wear-smart-gun-required = Сначала экипируйте смартган.
rmc-gun-arc-blocked = Цель вне сектора обстрела.

rmc-shoot-id-lock-unauthorized = Спуск заблокирован. Нет доступа.
rmc-id-lock-unauthorized = Действие запрещено. Нет доступа.
rmc-id-lock-authorization = Вы поднимаете {$gun} и регистрируетесь как владелец.
rmc-id-lock-authorization-combat = {$gun} издаёт звуковой сигнал. Теперь вы зарегистрированы как владелец.
rmc-id-lock-toggle-lock = Вы {$action} блокировку по ID на {$gun}.

rmc-id-lock-color-unauthorized = red
rmc-id-lock-color-authorized = chartreuse
rmc-id-lock-toggle-on = включаете
rmc-id-lock-toggle-off = отключаете

rmc-iff-toggle = Вы {$action} систему «свой-чужой» (IFF) на {$gun}.
rmc-iff-toggle-off = отключаете
rmc-iff-toggle-on = включаете

rmc-revolver-spin = Вы раскручиваете барабан.

rmc-examine-text-weapon-accuracy = Множитель точности: [color={$colour}]{TOSTRING($accuracy, "F2")}[/color].

rmc-examine-text-scatter-max = Максимальный разброс: [color={$colour}]{TOSTRING($scatter, "F1")}[/color]°.
rmc-examine-text-scatter-min = Минимальный разброс: [color={$colour}]{TOSTRING($scatter, "F1")}[/color]°.
rmc-examine-text-shots-to-max-scatter = Выстрелов до максимального разброса: [color={$colour}]{$shots}[/color].
rmc-examine-text-iff = [color=cyan]Выстрелы из этого оружия проходят сквозь союзников, не задевая их![/color]
rmc-examine-text-id-lock-no-user = [color=chartreuse]Оружие не зарегистрировано. Поднимите его, чтобы стать владельцем.[/color]
rmc-examine-text-id-lock = [color=chartreuse]Владелец: [/color][color={$color}]{$name}[/color][color=chartreuse].[/color]
rmc-examine-text-id-lock-unlocked = [color=chartreuse]Владелец: [/color][color={$color}]{$name}[/color][color=chartreuse]. Стрелять может кто угодно.[/color]
rmc-examine-text-execute = [color=red]При наличии нужного навыка этим оружием можно казнить людей![/color]

rmc-gun-rack-examine = [bold]Перед выстрелом передёрните затвор клавишей [color=cyan]«Уникальное действие»[/color] (по умолчанию пробел).[/bold]
rmc-gun-rack-first-with = Сначала передёрните затвор клавишей {$key}!
rmc-gun-rack-first = Сначала передёрните затвор!

rmc-assisted-reload-fail-angle = Встаньте позади {$target}, чтобы перезарядить {RU-POSS-ADJ($target)} оружие!
rmc-assisted-reload-fail-full = {CAPITALIZE(RU-POSS-ADJ($target))} оружие ({$weapon}) уже заряжено.
rmc-assisted-reload-fail-mismatch = Боеприпасы {$ammo} не подходят для {$weapon}!
rmc-assisted-reload-start-user = Вы помогаете {$target} перезарядить {$weapon}. Не двигайтесь...
rmc-assisted-reload-start-target = {$reloader} начинает перезаряжать ваше оружие ({$weapon}). Боеприпасы: {$ammo}. Не двигайтесь...

rmc-gun-stacks-hit-single = В яблочко!
rmc-gun-stacks-hit-multiple = В яблочко! Попаданий подряд: {$hits}!
rmc-gun-stacks-reset = {$weapon} издаёт звуковой сигнал. Данные о цели потеряны, восстановлен обычный режим стрельбы.

rmc-gun-shoot-air-self = ВЫ СТРЕЛЯЕТЕ ИЗ { CAPITALIZE($weapon) } В ВОЗДУХ!
rmc-gun-shoot-air-other = { CAPITALIZE(RU-THE($user)) } СТРЕЛЯЕТ ИЗ { CAPITALIZE(RU-THE($weapon)) } В ВОЗДУХ!
rmc-gun-shoot-air-blocked = Крыша над вами слишком прочная.
rmc-gun-shoot-air-examine = [bold]Нажмите клавишу [color=cyan]«Уникальное действие»[/color] (по умолчанию пробел){$harm ->
    [true] {" в боевом режиме"}
    *[false] {""}
    } для выстрела в воздух.[/bold]

rmc-flare-gun-examine = Метка последней выпущенной сигнальной ракеты: [color=#ad3b98][bold]{$id}[/bold][/color]

expendable-light-starshell-ash-empty-name = пепел осветительного снаряда
expendable-light-starshell-ash-empty-desc = Всё, что осталось от сгоревшего осветительного снаряда.
rmc-heavy-revolver-buildup = Мы едва держимся на ногах!
rmc-heavy-revolver-knockdown = От мощного удара мы теряем равновесие!