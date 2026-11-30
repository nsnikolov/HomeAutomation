# Задача: Моментна PV мощност в картите на отделните инвертори (изглед „Поток“ на Live Growatt)

Date: 2026-11-30

## Original prompt

Задача: Моментна PV мощност в картите на отделните инвертори (изглед „Поток“ на Live Growatt)

В изгледа „Поток“ на Live Growatt (/properties/:id/growatt) картите „Growatt master“ и „Growatt slave“ под схемата показват Товар, Внос от мрежата и Батерия. Добави към тях и моментната PV мощност на съответния инвертор, същата стойност като „PV input power“ в изгледа „Детайли“.

- Четвърто число „Солар“ до Товар, Внос от мрежата и Батерия: стойността в W (например „120 W“), със същия стил като другите три. Може с малка икона слънце и кехлибарения цвят на солара от схемата.
- Ползвай вече наличните данни за PV input power на всеки инвертор. Без нови заявки и без нови зависимости.
- Подредбата остава четима: 4 колони на широк екран, 2×2 на тесен.
- При остарели данни стойността се приглушава като останалите.
- Не променяй нищо друго: схемата, реда „Днес“ и изгледа „Детайли“.

Тест: картата на master и slave показва PV мощността поотделно, като стойността съвпада с „PV input power“ от „Детайли“. Пусни lint, type-check, тестовете и build-а.

Ако всичко минава: направи commit веднага, без да питаш, в текущия branch („Live Growatt flow: show current PV power per inverter“). Само свързаните файлове, без push. Ако нещо не минава: без commit и опиши защо. Накрая: променените файлове и hash-а на commit-а.

## Execution summary

Implemented 2026-11-30; it had not been done before. Frontend only.

- Each inverter card in the power-flow view ([GrowattFlow.tsx](../../src/frontend/home-automation-web/src/features/growatt/GrowattFlow.tsx)) shows a fourth number, **Солар**, with a small amber sun: the inverter's own `pvPower` reading from the same Growatt query, formatted by the shared `formatReading` that Details' “PV input power” also uses (so 0–10 W shows as 0 W in both), and marked “(остаряло)” when stale, like Товар, Внос от мрежата and Батерия. No request or dependency added.
- The numbers grid has 4 columns and switches to 2×2 when the card is narrower than 440 px (container query) or the screen is a phone (previously one column there). The diagram, the Днес row and Details are unchanged.
- **Verification:** 2 new tests in `GrowattFlow.test.tsx`: in the real panel, master's and slave's Солар (1,200 W and 950 W) equal their PV input power after switching to Details; a stale PV value gets the stale marker. Vitest 227 passed; production build with `tsc --noEmit` passed; the project has no lint script. Backend unchanged (300 + 73 passed).
