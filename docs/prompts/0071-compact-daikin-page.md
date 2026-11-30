# Задача: Нов, по-компактен дизайн на страницата Daikin ONECTA

Date: 2026-11-29

## Original prompt

Задача: Нов, по-компактен дизайн на страницата Daikin ONECTA

КОНТЕКСТ
Страницата Daikin ONECTA (/properties/:id/daikin) показва климатици (dx23, dx4) и термопомпа Altherma (само наблюдение). Картите са дълги, повтарят технически текст и управлението е разпиляно в много бутони. Искам по-събран изглед с икони и по-малко текст. Логиката на командите (права за запис, проверка на достъпност в ONECTA, потвърждения, обработка на грешки) остава СЪЩАТА. Сменя се само UI-ят.

Първо разгледай кода: компонента на Daikin страницата и картите, как се пращат командите (power, mode, target, fan), какви capabilities/диапазони идват от API-то (min/max/step за температура, налични режими, налични скорости на вентилатора), как се показват pending/успех/грешка и какви икони и UI компоненти вече се ползват. Ако вече има икони/компонент за плочки от таблото (getTileIcon или подобно), ползвай ги. Без нови зависимости.

1. ГЛАВА НА КАРТАТА
- Икона на климатик + името на устройството.
- Точка за статус вместо „Online · Fresh“: зелена = онлайн и пресни данни, жълта = остарели, червена = офлайн. Tooltip с модела (dx23/dx4) и „Последни данни: HH:mm“.
- Горе вдясно ЕДИН бутон за захранване (икона power) вместо On/Off:
  - включен: запълнен в акцентния цвят, aria-pressed="true", tooltip „Изключи“;
  - изключен: сив контур, aria-pressed="false", tooltip „Включи“;
  - докато командата върви: спинер, бутонът е заключен;
  - ползвай същия command flow и същите потвърждения като сега.
- Изключеният климатик е визуално приглушен (по-ниска наситеност), но температурите се виждат.

2. ОСНОВНИ СТОЙНОСТИ (компактно)
- Голяма стайна температура с икона на термометър (например „17 °C“).
- До нея целевата температура като степер с икона на мишена: [−] 16.0 °C [+]
  - стойността се вижда винаги;
  - − и + променят СТАДИРАНА стойност и се заключват на min/max от capabilities;
  - когато стадираната стойност се различава от текущата, до нея се появяват „✓“ (приложи) и „✕“ (откажи). Те заменят сегашния „Apply target“ бутон;
  - текстът „Target controls · 10–30 °C · 0.5 °C step“ се маха. Диапазонът и стъпката отиват в tooltip/aria-описание на степера.
- Външната температура: малък ред с икона (термометър с облак/слънце), например „навън −5 °C“.

3. РЕЖИМ: ЕДИН БУТОН С ИКОНА
- Бутонът показва иконата и името на текущия режим: слънце/пламък = Отопление, снежинка = Охлаждане; ако устройството поддържа и други: A = Авто, капка = Изсушаване, вентилатор = Само вентилатор.
- При клик се отваря малко меню (popover/listbox) с наличните режими, всеки с икона. Командата се праща само след изричен избор от менюто. НЕ превключвай режима циклично при клик, защото всеки клик би пратил команда.
- Показвай само режимите, които устройството поддържа според capabilities.

4. ВЕНТИЛАТОР: DROPDOWN С ИКОНИ
- Бутонът показва ТЕКУЩАТА стойност с икона: Авто (вентилатор с „A“), Тихо (луна или лист), Фиксирана 1–5 (вентилатор + 1–5 чертички като сила на сигнала).
- При клик се отваря меню със същите опции, текущата е маркирана. Показвай само наличните за устройството.
- Маха се празното поле и „Set fixed fan speed“.
- Устройствата на „Quiet“ (Bedroom, DaikinAP43391) в момента нямат никакъв контрол за вентилатора. Провери защо. Ако е бъг в определянето на capabilities, оправи го. Ако устройството наистина не позволява промяна, покажи текущата стойност като етикет без меню.

5. ОБРАТНА ВРЪЗКА ОТ КОМАНДИТЕ
- Докато командата върви: спинер на конкретния контрол, той е заключен, останалите работят.
- Успех: кратка отметка или toast, която изчезва след няколко секунди. Текстът „Device state confirmed · Temperature 17“ да не остава постоянно на картата.
- Грешка: кратко съобщение под контрола с „Опитай пак“. Подробностите в tooltip/details.

6. ПО-МАЛКО ТЕКСТ
- „Manual writes enabled · ONECTA reachability checked before dispatch“ се маха от всяка карта. Ако записът е разрешен, не показвай нищо. Ако е забранен, покажи катинар и tooltip с причината, а контролите са заключени.
- Модел, време на последните данни, operating mode и подробности за fan отиват в разгъваемо „Детайли“ (details/summary или икона „i“) в долната част на картата.
- Превключвател за цялата страница „Компактно | Подробно“ (като на Dashboard), пазен в localStorage. Компактно е по подразбиране. Подробно разгъва „Детайли“ на всички карти.

7. ТЕРМОПОМПА (Altherma) – ОТДЕЛЕН ВИД
- Друга карта: икона на термопомпа и етикет „Само наблюдение“ (без контроли).
- Изходяща вода и целева вода с икони (термометър с капка/вълни), външна температура.
- Warning и Emergency като малки статусни чипове: зелено „OK“, при проблем червено/кехлибарено с текст.
- „Heating control“ и „Setpoint mode“ в „Детайли“. „Show water history“ остава като линк/бутон.

8. ПОДРЕДБА НА СТРАНИЦАТА
- Responsive решетка с еднаква ширина на картите (например auto-fill, minmax(280px, 1fr)). Картите в един ред са с еднаква височина, без да прескачат при обновяване на данни.
- Горе на страницата кратко обобщение: „X от Y включени · средно вътре Z °C“, плюс сегашните „Last synchronized“ и „Refresh discovery“.
- Drag-and-drop подреждането и секциите Assigned/Unassigned остават както са.

9. ДОСТЪПНОСТ И ДИЗАЙН
- Иконите в контролите имат aria-label или видим текст. Декоративните икони са aria-hidden.
- Менютата се управляват с клавиатура (стрелки, Enter, Esc). Фокусът е видим.
- Touch targets поне 40–44 px. Контраст на текста поне 4.5:1.
- Цветовете и стилът са от токените на приложението. Иконите са в един стил (stroke, еднаква дебелина). Собствените SVG да са оригинални, не копирани от Daikin.

10. ТЕСТОВЕ И ПРОВЕРКА
- Component тестове с МОКНАТ command слой: бутонът за захранване праща правилната команда и показва pending; степерът не излиза извън min/max и праща само при „✓“; менюто за режим и вентилатора показва само наличните опции и праща команда само при избор; при грешка се показва „Опитай пак“.
- Тест, че картата на термопомпата няма контроли.
- Пусни lint, type-check, тестовете и build-а и оправи грешките.

ОГРАНИЧЕНИЯ
- По време на работата и тестовете НЕ пращай реални команди към устройствата (без включване/изключване, режими, температури, вентилатор). Само мокове.
- Не променяй логиката на командите, правата за запис и проверките в ONECTA. Само UI-ят.
- Не прави commit/push. Накрая дай кратко резюме: променени файлове, какво е оправено за вентилатора на „Quiet“ устройствата и какво остава отворено.

## Execution summary

Implemented 2026-11-29, frontend only, not committed (the prompt asked for no commit or push).

- **Unchanged command logic:** [DaikinPanel.tsx](../../src/frontend/home-automation-web/src/features/DaikinPanel.tsx) keeps the same mutation, `effective`/`visible` outcome merge, `deviceBlocked`, `blocked(operation)`, the `submitting` guard and `expectedMode`. Writes, ONECTA preflight, readback and audit stay on the server. No backend, API or migration change.
- **Air-conditioner card:** air-vent icon, name, status dot (green online and fresh, amber stale or unknown, red offline; tooltip with model and `Последни данни: HH:mm`), one 44 px power toggle (`aria-pressed`, tooltip Изключи/Включи, spinner while busy) that sends the explicit opposite state. Off units are desaturated. Large indoor temperature, a target stepper whose −/+ stage within the advertised range and whose ✓/✕ appear (space reserved, no layout shift) only when the staged value differs; range and step are the stepper's tooltip and accessible description. Outdoor temperature and humidity in a small line. Mode and fan are `ChoiceMenu` buttons ([daikin/ChoiceMenu.tsx](../../src/frontend/home-automation-web/src/features/daikin/ChoiceMenu.tsx), `menuitemradio`, arrows/Home/End/Enter/Esc) that send only on choosing a different item. A lock with a tooltip replaces the write banner when writes are off. Model, data times, raw mode, fan mode, range and recent command outcomes are in **Детайли**.
- **Feedback:** spinner on the affected control (in flight or awaiting confirmation), “Чака потвърждение: …”, a persistent amber line for an uncertain outcome, a 4-second “Потвърдено” only when a command reaches a confirmed state while the card is open, and a short Bulgarian error with **Опитай пак** (resends the same operation and value through `submit`, so all existing blocks apply) and a dismiss button; code and server message in the tooltip.
- **Heat pump:** separate card with a heat-pump glyph, **Само наблюдение**, leaving and target water, outdoor, Warning/Emergency chips (green OK, amber or red when active), the water history button, and heating control and setpoint mode under Детайли. No controls.
- **Page:** `X от Y включени · средно вътре Z °C` over assigned ACs, **Компактно | Подробно** stored in localStorage (`homeautomation:daikin-view`, default compact; Подробно opens every card's details), grid `auto-fill, minmax(280px, 1fr)`; cards in a row share height with Детайли at the bottom. Ordering and the Assigned/Unassigned sections are unchanged. Account actions and their dialogs are unchanged (English).
- **Quiet fan (Bedroom, DaikinAP43391):** not a capability bug. `DaikinMapping.Discover` exposes the fixed-speed range only when `fanSpeed.currentMode` is `fixed`, and the only fan command writes `/operationModes/{mode}/fanSpeed/modes/fixed`; readback confirms against `device.Fan`, which is null outside fixed mode. Offering speeds to a Quiet unit would send writes that cannot switch it out of Quiet and could never confirm, leaving the card blocked. The card now shows the current fan mode (Тихо, Авто or Фиксирана N) as a label with a tooltip, and the menu only in fixed mode. Changing the fan mode needs a new `currentMode` command, validation and readback, which the prompt ruled out.
- **Reused:** `TileIcon` badges and the water and target thermometer glyphs from prompt 0070. New original glyphs: heat pump unit, auto mode, fan level bars.
- **Docs:** [daikin-onecta.md](../integrations/daikin-onecta.md) now describes ✓/✕ staging, the power toggle and the fan label.
- **Verification:** `npm.cmd test` 214 passed (the 8 old Daikin card tests replaced by 22: power command and pending lock, status dot, lock, stepper limits and ✓/✕, dx23/dx4 limits, read-only target, mode and fan menus with keyboard, Quiet label, uncertain and mode-awaiting blocks, error with retry, failed outcome dismiss, confirmation flash and no flash on load, heat-pump card without controls, summary, view toggle persistence). `npm.cmd run build` (with `tsc --noEmit`) passed; main chunk 458 kB. The project has no lint script. A temporary harness with mocked API data (commands stubbed to throw) was screenshotted in headless Chrome at 1280 px compact and detailed and at 390 px, then deleted. No real device or ONECTA request was made. Backend unchanged and not rerun.
