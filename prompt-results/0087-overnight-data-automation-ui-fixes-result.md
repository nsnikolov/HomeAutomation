# Нощна задача: поправки по данните, автоматизациите и интерфейса — резултат

- **Дата и час:** 2026-12-05 22:20 (Europe/Sofia)
- **Инструмент:** Claude Code
- **Commit-и:** `4979733`, `3ea7016`, `015fac1`, `6258776`, `7d896e9`, `cfd7422`, `77e3eed` и този commit (обобщение, handoff)
- **Статус:** завършено (всички точки 0–8). Подробностите по точки и решенията са в [прогреса](overnight-2026-12-05-progress.md).

## Какво е направено

| Точка | Резултат | Commit |
| --- | --- | --- |
| 0 Състояние | Епизодите, проверката на ефекта, шаблонът за излишък, отчетът и Web Push са налични | — |
| 1 Офлайн и стари стойности | Едно правило (`DeviceAvailability`, ONECTA кешира при офлайн). Таблото и Daikin/eWeLink/Tuya картите показват приглушени стойности, червена точка и „Офлайн от …“. Старата Daikin команда е с дата. | `4979733` |
| 2 Еднозначни имена | `deviceLabel`: „Име · Доставчик тип“ в редакторите, историята, епизодите, Отчета и History | `3ea7016` |
| 3 Дял на солара | „Дял на солара“ = PV ÷ консумация и „Без внос от мрежата“ на едно място (бекенд и `energyShares.ts`), с tooltip с формулата. Броячът на slave идва от Growatt; Отчетът маркира несъответстващ брояч като съмнителен. | `015fac1` |
| 4 Автоматизации и известия | Текстовете на правилата на български; шаблоните само в „Автоматизации“; Отчетът намира правилото за излишък по шаблон; eWeLink чип „оценка X%“ / „няма данни“ | `6258776` |
| 5 Довършване на автоматизациите | Нищо не липсваше; всичко остава simulate | — |
| 6 Таблото | Етикети до 2 реда с „…“, решетка по цялата ширина, общият „Компактно \| Подробно“ | `7d896e9` |
| 7 Devices | Компактни редове: икона, име, доставчик, стая, статус, свежест; действията в „⋯“; само UI | `cfd7422` |
| 8 eWeLink честота | Причината и вариантите са в прогреса. Корекция: непотвърдено `uiActive` вече не спира отчитането до рестарт, а дава back-off само на метъра. | `77e3eed` |

## Променени файлове (основни)

- **Бекенд:**
  - `Domain/DerivedState.cs`, `MonitoringReader.cs`, `AlertSignalReader.cs`, `DashboardSources.cs`, `MonitoringDashboard.cs`;
  - `DaikinStore.cs`, `DaikinService.cs`, `DaikinLocalView.cs`;
  - `EnergyReport*.cs`, `AutomationStore.cs`, `AutomationTemplates.cs`, `Domain/Automations.cs`;
  - `Ewelink/EwelinkElectricalReporting.cs`.
- **Фронтенд:**
  - `shared/Freshness.tsx`, `shared/deviceLabels.ts`, `shared/energyShares.ts`, `shared/alerts.ts`;
  - `features/dashboard/DashboardTile.tsx`, `Dashboard.tsx`, `DaikinPanel.tsx`, `EwelinkPanel.tsx`, `TuyaPanel.tsx`;
  - `Devices.tsx`, `LogicalDevices.tsx`, автоматизациите и алармите, `report/EnergyReportPage.tsx`, `styles.css`.
- **Тестове:** `OfflineDisplayTests.cs`, `EnergyReportTests`, `EwelinkCollectionTests`; Vitest за таблото, картите, имената, Отчета, Devices и логическите устройства.
- **Документация:** `docs/integrations/ewelink-cloud.md`, `docs/AI_HANDOFF.md`, прогресът и този файл.

## Проверка

- **Бекенд:** Release build 0 предупреждения. Тестове 365 + 78 passed. MySQL пакетите за таблото, алармите, Daikin, отчета, push и автоматизациите минаха на временни схеми.
- **Фронтенд:** Vitest 288 passed, production build passed.
- **Ръчен преглед:** временни HTML страници с реалния CSS в headless Chrome (таблото и Devices, на широк екран и на телефон).
- **Безопасност:** не са пращани команди към устройства или CoolKit. Не са включвани `allowAutomation` или реално изпълнение. Правилата и потребителските данни не са променяни.

## Отворено и ръчни стъпки

- **Рестарт:** рестартирай API-то и пресъбери фронтенда. Няма нови миграции.
- **eWeLink:** по желание включи фоновото събиране (`Ewelink:ContinuousElectricalCollection=true`, 900 s) по 24-часовата проверка в `docs/integrations/ewelink-cloud.md`.
- **Твои решения:** `hundredDaysKwh` за измерена дневна енергия на eWeLink; дали съмнителният брояч на slave да се изключва от сумите.
- **Данните за slave (34.7 kWh)** не са четени от базата, защото достъпът беше отказан. Кодът не дублира стойността.
