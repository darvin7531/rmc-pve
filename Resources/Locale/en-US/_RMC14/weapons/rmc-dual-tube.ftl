rmc-dual-tube-must-hold = Чтобы сменить магазин, возьмите {RU-THE($gun)} в активную руку!
rmc-dual-tube-overloaded = В магазине нет места! {CAPITALIZE(RU-THE($gun))} выбрасывает патрон из патронника!
rmc-dual-tube-chamber-swap-on = Теперь при переключении магазинов в патронник поступит патрон из другого магазина. Если текущий магазин полон, старый патрон вылетит наружу.
rmc-dual-tube-chamber-swap-off = Теперь при смене магазина патрон останется в патроннике.
rmc-dual-tube-verb = Сменить магазин дробовика

rmc-dual-tube-examine-tube = Активен [bold]{ $second ->
    [true] второй
   *[false] первый
}[/bold] магазин. Боезапас другого магазина: [color=cyan]{$count}[/color] { $count ->
    [one] патрон
   *[other] шт
}.
rmc-dual-tube-examine-chamber-swap = Нажмите [color=cyan]«Сменить режим огня»[/color], чтобы включить или отключить замену патрона при смене магазина. Сейчас замена [bold]{ $active ->
    [true] включена
   *[false] выключена
}[/bold].