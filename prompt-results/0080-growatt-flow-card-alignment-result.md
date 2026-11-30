# Подравняване и икони в изгледа Live Growatt „Поток“

- Промпт: [0080-growatt-flow-card-alignment.md](../docs/prompts/0080-growatt-flow-card-alignment.md)
- Дата и час: 2026-11-30 12:10:16 +02:00 (Europe/Sofia)
- Инструмент: Codex
- Commit: този commit
- Статус: завършено

## Финално резюме

- Картите на инверторите имат четири 16 px икони в цветовете на потоците. Етикетите и стойностите са на общи grid редове в четири колони или 2×2. Остарелите стойности и съответните икони са приглушени.
- Картите „Днес“ имат икони, еднаква височина и подравнени заглавия, стойности и подзаглавия. „От консумацията“ има пояснение с мишка и клавиатурен фокус.
- Променени са [GrowattFlow.tsx](../src/frontend/home-automation-web/src/features/growatt/GrowattFlow.tsx), [GrowattFlow.test.tsx](../src/frontend/home-automation-web/src/features/growatt/GrowattFlow.test.tsx), [styles.css](../src/frontend/home-automation-web/src/styles.css), handoff и архивът на промптовете.
- Type-check и build минаха, както и всичките 227 Vitest теста. Chrome потвърди подравняването, еднаквите височини и достъпа до пояснението при 1440 и 390 px. Репото няма lint script, затова `npm.cmd run lint --if-present` го пропусна. Vite отчете предупреждение за главния chunk над 500 kB.
- Няма ръчни команди за внедряване.
