### UI

# Shown when a stack is examined in details range
comp-stack-examine-detail-count = {$count ->
    [one] В стопке [color={$markupCountColor}]{$count}[/color] предмет.
    *[other] Предметов в стопке: [color={$markupCountColor}]{$count}[/color].
}

# Stack status control
comp-stack-status = Количество: [color=white]{$count}[/color]

### Interaction Messages

# Shown when attempting to add to a stack that is full
comp-stack-already-full = Стопка уже полная.

# Shown when a stack becomes full
comp-stack-becomes-full = Стопка заполнена.

# Text related to splitting a stack
comp-stack-split = Вы разделили стопку.
comp-stack-split-halve = Разделить пополам
comp-stack-split-too-small = В стопке слишком мало предметов для разделения.
