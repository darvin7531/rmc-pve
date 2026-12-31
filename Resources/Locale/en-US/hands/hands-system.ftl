# Examine text after when they're holding something (in-hand)
comp-hands-examine = { CAPITALIZE(RU-SUBJECT($user)) } { RU-CONJUGATE-BE($user) }держит в руках { $items }.
comp-hands-examine-empty = { CAPITALIZE(RU-SUBJECT($user)) } { RU-CONJUGATE-BE($user) }ничего не держит в руках.
comp-hands-examine-wrapper = { RU-INDEFINITE($item) }[color=paleturquoise]{$item}[/color]

hands-system-blocked-by = Мешает: