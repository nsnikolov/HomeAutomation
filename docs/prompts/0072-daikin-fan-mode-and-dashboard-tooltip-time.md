# Задача: (1) Смяна на режима на вентилатора за климатиците Daikin и (2) премахване на UTC часа от tooltip-а на таблото

Date: 2026-11-29

## Original prompt

Задача: (1) Смяна на режима на вентилатора за климатиците Daikin и (2) премахване на UTC часа от tooltip-а на таблото

ЧАСТ 1: РЕЖИМ НА ВЕНТИЛАТОРА (Авто / Тихо / Фиксирана 1–5)

ПРОБЛЕМ
На страницата Daikin ONECTA:
- Устройства с вентилатор на „Тихо“ (Bedroom, DaikinAP43391) показват само етикет без меню, с tooltip „Приложението може да задава само фиксирана скорост, и то когато вентилаторът вече е на фиксиран режим“.
- Устройствата на фиксирана скорост имат меню само с „Фиксирана 1–5“, без „Авто“ и „Тихо“.
Причината е, че приложението може да праща само фиксирана скорост, а не смяна на режима на вентилатора. Това е липсваща функция, не ограничение на климатиците.

КАКВО ДА СЕ НАПРАВИ
1. Провери в данните, които приложението вече получава от ONECTA (climateControl → fanControl → operationModes → <текущ режим> → fanSpeed), какви стойности има currentMode (обикновено auto/quiet/fixed), кои са разрешени (values) и какъв е диапазонът за fixed (min/max/step). Провери и дали опциите се различават по режим на работа (отопление/охлаждане).
2. Backend: добави команда за смяна на режима на вентилатора (fanSpeed currentMode) по същия път, по който работят сега командите за скорост, температура и захранване: същите права за запис, проверка на достъпност в ONECTA, потвърждение, логване и обработка на грешки. Валидирай стойността спрямо разрешените за устройството и текущия режим на работа.
3. Избор на „Фиксирана N“ от друг режим: първо смяна на режима на fixed, после задаване на скорост N. Ако втората стъпка се провали, покажи ясна грешка и реалното състояние след refresh. Ако ONECTA позволява да се зададе скорост за fixed, докато режимът е друг, ползвай по-простия и надежден ред и опиши избора в резюмето.
4. UI: менюто на вентилатора съдържа всички налични опции в един списък, с иконите, които вече ползваш: Авто, Тихо, Фиксирана 1–5. Текущата е маркирана. Показвай само опциите, които устройството поддържа според данните. Етикетът без меню и tooltip-ът за ограничението се махат. Етикет остава само ако устройството наистина не позволява промяна (например записът е забранен).
5. Pending/успех/грешка: същото поведение като другите контроли на картата.

ЧАСТ 2: TOOLTIP-ИТЕ НА ТАБЛОТО
- В tooltip-а на плочките в Dashboard махни UTC часа. Остава само местното време на имота (Europe/Sofia), например „29 Nov 2026, 22:55“.
- Форматът на датата да е един и същ в tooltip-а и в Detailed изгледа. Ползвай съществуващия helper за форматиране на дати, ако има такъв.
- Провери дали UTC се показва и в други tooltip-и със същия компонент/helper. Ако да, махни го и там и го спомени в резюмето.
- Не променяй как се записват и пазят времената (те остават в UTC в базата/API-то), само показването.

ТЕСТОВЕ
- Unit/integration тестове с МОКНАТ ONECTA клиент: Тихо → Фиксирана 3, Фиксирана 3 → Авто, Авто → Тихо, Тихо → Фиксирана 3 с грешка на втората стъпка, недопустима стойност (отказ преди изпращане).
- Component тест: менюто на вентилатора показва Авто/Тихо/1–5 само когато са налични, и праща команда само при изричен избор.
- Тест за tooltip-а на плочката: показва местно време (Europe/Sofia) и не съдържа UTC.
- Пусни lint, type-check, тестовете и build-а и оправи грешките.

ОГРАНИЧЕНИЯ
- НЕ пращай реални команди към устройствата по време на работата и тестовете. Само мокове. Ще го пробвам ръчно.
- Не пипай другите контроли и логиката им.
- Не прави commit/push. Накрая дай кратко резюме: какви пътища/стойности ползва ONECTA за режима на вентилатора, какъв ред на командите избра за „Тихо → Фиксирана N“, къде е махнат UTC и променените файлове.

## Execution summary

Implemented 2026-11-29, not committed (the prompt asked for no commit or push). No real ONECTA request or device command was made.

- **ONECTA shape and paths:** `fanControl.value.operationModes.<operating mode>.fanSpeed` holds `currentMode` (`value`, `settable`, `values`, normally `auto`/`quiet`/`fixed`) and `modes.fixed` (`value`, `settable`, `minValue`/`maxValue`/`stepValue`). Options are per operating mode; the mapping reads only the active mode's entry. A fan-mode change is `PATCH …/management-points/{embeddedId}/characteristics/fanControl` with `{"path":"/operationModes/<mode>/fanSpeed/currentMode","value":"quiet"}`; a fixed speed uses path `…/fanSpeed/modes/fixed` with a number (unchanged). The repository had no captured live `fanControl` payload; the paths were confirmed against the open-source `daikin-onecta` client library (`set_fan_mode`, `set_fixed_fan_speed`) because the ONECTA developer portal could not be read. They match the path the existing fixed-speed command already used.
- **Backend:** [DaikinMapping.cs](../../src/backend/HomeAutomation.Infrastructure/Daikin/DaikinMapping.cs) reads the writable `currentMode.values` into `DaikinControls.FanModes`, keeps the stored fixed speed in `DaikinDevice.FixedFan`, and exposes the fixed range whenever fixed is selectable (previously only in fixed mode). `Validate` adds `fanMode` (value must be advertised, operating mode must carry fan settings) and allows a fixed speed outside fixed mode only when fixed is selectable. [DaikinService.cs](../../src/backend/HomeAutomation.Infrastructure/Daikin/DaikinService.cs) adds `PlanManualChange` and `DispatchAsync`; `CommandAsync` keeps the same ownership, write flag, preflight read, freshness, permission recheck, budget, audit, readback and failure handling, now per step. `fanMode` is mode-scoped like temperature and fan (`expectedMode`, `modeChanged`, readback in the same mode). [DaikinStore.cs](../../src/backend/HomeAutomation.Infrastructure/Daikin/DaikinStore.cs) `Blocks`: fan speed and fan mode wait for each other, and operating-mode changes conflict with fan mode as with fan speed. No migration (operation is `VARCHAR(32)`, e.g. `fanMode:heating`), no API or grant change. Older stored snapshots without `FanModes` still deserialize.
- **Order for Тихо → Фиксирана N:** first `currentMode = fixed`, then `modes/fixed = N`, each audited as its own command; the speed write is skipped when the stored fixed speed already equals N. Both PATCHes are budgeted before the first is sent; the second is not sent if the first is rejected (failed) or ambiguous (uncertain). This is the order the client library uses. Writing the speed first could avoid a brief intermediate speed, but nothing confirms ONECTA accepts `modes/fixed` while another fan mode is active, so the documented order was kept. If the speed step fails, the card says “Вентилаторът мина на фиксиран режим, но скорост N не е зададена.”, the accepted switch stays awaiting confirmation, and the scheduled readback (about 30 s) shows the real state.
- **Frontend:** [DaikinPanel.tsx](../../src/frontend/home-automation-web/src/features/DaikinPanel.tsx) fan menu lists Авто, Тихо and Фиксирана N from `controls.fanModes` and the range; Авто/Тихо send `fanMode`, a speed sends `fan`. Busy, feedback and retry cover both operations; `blocked()` mirrors the server rule. The label remains only when writes are unavailable or nothing is writable. The Auto icon's “A” moved to CSS so it stays out of the text and accessible name. [model.ts](../../src/frontend/home-automation-web/src/features/daikin/model.ts): `fanChoices(device)`, `fixedSpeeds`, `fanOperation`.
- **Dashboard time:** [DashboardWidgets.tsx](../../src/frontend/home-automation-web/src/features/DashboardWidgets.tsx) tooltip no longer appends the raw ISO instant and no longer uses the full/long format with a zone name; both tooltip and Detailed text use the shared `formatMoment` in the property time zone. The ISO instant stays only in `<time dateTime>`. A search of the frontend found no other tooltip showing a UTC or raw timestamp. Stored and API times are unchanged.
- **Docs:** [daikin-onecta.md](../integrations/daikin-onecta.md) describes the fan paths, the two-step order and the conflict rule.
- **Verification:** `dotnet build HomeAutomation.slnx -c Release` 0 warnings; `dotnet test` 288 + 72 passed, 57 + 3 opt-in skips (15 new Daikin tests: per-mode discovery and legacy snapshots; Тихо → Фиксирана 3 with ordered PATCH paths, per-step audit and readback; stored speed skip; Фиксирана 3 → Авто, Авто → Тихо, Тихо → Авто; second-step rejection; ambiguous first step; six invalid requests refused before sending; conflict rules), all over a mocked ONECTA HTTP handler. `npm.cmd test` 219 passed (new fan menu, legacy and read-only label, partial-failure tests; tile tooltip in Europe/Sofia without UTC; updated dashboard assertion). `npm.cmd run build` (with `tsc --noEmit`) passed. No lint script exists. Live ONECTA behaviour is unverified until the operator tries it.
