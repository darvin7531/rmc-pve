rmc-medical-examine-unrevivable = [color=purple][italic]{CAPITALIZE(RU-POSS-ADJ($victim))} взгляд застыл. Признаков жизни нет.[/italic][/color]

rmc-medical-examine-headless = [color=purple][italic]{CAPITALIZE(RU-SUBJECT($victim))} {RU-CONJUGATE-BE($victim)}не подаёт признаков жизни. Голова отсутствует.[/italic][/color]

rmc-medical-examine-unconscious = [color=lightblue]{ CAPITALIZE(RU-SUBJECT($victim)) } { GENDER($victim) ->
    [epicene] не реагируют
    *[other] не реагирует
  } на происходящее. Похоже, сознание потеряно.[/color]

rmc-medical-examine-dead = [color=red]{CAPITALIZE(RU-SUBJECT($victim))} {RU-CONJUGATE-BE($victim)}не дышит.[/color]

rmc-medical-examine-dead-simple-mob = [color=red]{CAPITALIZE(RU-SUBJECT($victim))} {RU-CONJUGATE-BE($victim)}не подаёт признаков жизни.[/color]

rmc-medical-examine-dead-xeno = [color=red]{CAPITALIZE(RU-SUBJECT($victim))} {RU-CONJUGATE-BE($victim)}не подаёт признаков жизни. Улей потерял ещё одного бойца.[/color]

rmc-medical-examine-alive = [color=green]{CAPITALIZE(RU-SUBJECT($victim))} {RU-CONJUGATE-BE($victim)}дышит.[/color]

rmc-medical-examine-bleeding = [color=#d10a0a]{CAPITALIZE(RU-SUBJECT($victim))} {RU-CONJUGATE-HAVE($victim)} открытые раны. На {RU-POSS-ADJ($victim)} теле видна кровь.[/color]

rmc-medical-examine-verb = Медицинские действия
