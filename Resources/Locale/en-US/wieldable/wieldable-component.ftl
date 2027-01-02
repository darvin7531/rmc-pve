### Locale for wielding items; i.e. two-handing them

wieldable-verb-text-wield = Взять обеими руками
wieldable-verb-text-unwield = Взять одной рукой

wieldable-component-successful-wield = Вы берёте { RU-THE($item) } обеими руками.
wieldable-component-failed-wield = Теперь вы держите { RU-THE($item) } одной рукой.
wieldable-component-successful-wield-other = { CAPITALIZE(RU-THE($user)) } берёт { RU-THE($item) } обеими руками.
wieldable-component-failed-wield-other = { CAPITALIZE(RU-THE($user)) } теперь держит { RU-THE($item) } одной рукой.
wieldable-component-blocked-wield = { CAPITALIZE(RU-THE($blocker)) } мешает вам взять { RU-THE($item) } обеими руками.

wieldable-component-no-hands = Вам не хватает рук!
wieldable-component-not-enough-free-hands = {$number ->
    [one] Освободите руку, чтобы взять { RU-THE($item) } обеими руками.
    *[other] Освободите руки (нужно: { $number }), чтобы взять { RU-THE($item) } обеими руками.
}
wieldable-component-not-in-hands = { CAPITALIZE(RU-THE($item)) } у вас не в руках!

wieldable-component-requires = { CAPITALIZE(RU-THE($item))} нужно держать обеими руками!

gunwieldbonus-component-examine = Если держать это оружие обеими руками, точность повышается.

gunrequireswield-component-examine = Из этого оружия можно стрелять только с двух рук.