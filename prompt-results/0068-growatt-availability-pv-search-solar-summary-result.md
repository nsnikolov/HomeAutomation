# Резултат: HomeAutomation — Growatt Availability, PV Generation, Device Search and Solar Installation Aggregation Fixes

- **Промпт:** [docs/prompts/0068-growatt-availability-pv-search-solar-summary.md](../docs/prompts/0068-growatt-availability-pv-search-solar-summary.md)
- **Дата и час:** 2026-11-27 21:58 (Europe/Sofia)
- **Инструмент:** Claude Code
- **Commit-и:** `4e8c7d3` (2026-11-27 21:58) Derive device availability, PV state and the solar summary from evidence
- **Статус:** завършено
- Възстановено от историята на сесиите на 2026-11-30.

## Резюме

All four issues are fixed and committed locally as `4e8c7d3`. Nothing was pushed or deployed, and none of it has been checked against your real Growatt data yet. Builds and tests pass.

### 1. Root causes
- **Growatt shown Offline with fresh data:** the device status was Growatt's own `lost` flag whenever its status was recent, and the readings were ignored. Growatt sets `lost` in the same record as current data; earlier live checks found it set on both inverters. The alert rule engine read the same flag, so a "device offline" rule would have fired for communicating inverters.
- **"PV generating" at 1 W:** any fresh power above 0 W counted as generating, and a 0 V PV voltage was ignored.
- **Search not filtering:** the search reached only the provider device cards. Logical devices, the hardware tab and "Devices in your other properties" never got the query, and the empty message only counted provider cards.
- **Solar installation Unavailable:** the summary looked for installation-wide values, but the Growatt V4 adapter never produces any. Each tile had its own gap:
  - **PV production:** only built behind the `SumIndependentPv` setting (off by default), and only with exactly equal timestamps.
  - **Household consumption:** needed a whole-site load reading that V4 never sends.
  - **Grid availability:** nothing produces it, by design.
  - **Grid import:** the summary asked for a metric V4 doesn't send; Growatt only reports each inverter's own AC input power.

### 2–3. Changed components
- **Backend:**
  - a new domain file, `DerivedState.cs`, holding the availability, PV, grid supply and summary rules;
  - the shared device model gains availability and PV fields;
  - the monitoring reader and the rule engine's signal reader both use the new availability;
  - the grid outage templates now take their 10 V / 180 V thresholds from shared constants.
- **Frontend:**
  - `Devices.tsx`: status badge and search;
  - `GrowattPanel.tsx`: summary and PV badge;
  - `LogicalDevices.tsx` and `DeviceManagement.tsx`: search;
  - `DashboardWidgets.tsx`: PV display;
  - new shared search and display helpers.

### 4. Online calculation
| Status | Rule |
|---|---|
| Online | A valid reading within the window, or a recent Online report from the provider |
| Offline | A recent provider Offline report that is newer than the latest reading (a confirmed disconnection) |
| Stale | There was evidence, but none within the window; this never counts as Offline |
| Unknown | No evidence at all |

- **Window:** for Growatt it is `PollSeconds × 1.5`, which is 450 s at the default 5-minute poll. So readings 4 and 6 minutes old show Online, and 8 minutes old shows Stale.
- **Timestamps:** only source times count, so a poll that returns old data again doesn't refresh anything. Timestamps more than 2 minutes in the future are ignored.
- **The Growatt flag:** it stays visible as a diagnostic in the badge tooltip and on the inverter card.

### 5. PV thresholds
- **Display:** 0–10 W shows as 0 W; negative values show as Invalid.
- **Generating:** starts above 20 W and stops at 10 W or below. In between it keeps the previous state, taken from up to 12 samples from the last 3 hours; with no previous state it shows not generating. A fresh 0 V always means not generating.
- **Stored data:** raw readings, history and energy are unchanged; the card's tooltip shows the raw value.

### 6. Devices search
It filters every section by every word you type, ignoring case and extra spaces. It matches custom and provider names, model, manufacturer, provider, room, channel names and `#id`. It works on data already loaded, so typing sends no requests. When nothing matches anywhere the page says "No matching devices for …".

### 7. Solar installation formulas
| Tile | Value |
|---|---|
| PV production | Sum of both inverters' PV power, each shown with the 10 W rule |
| Inverter output | Sum of both inverters' output power; covers only loads supplied through the inverters |
| AC input supply | Present when an inverter reads above 180 V; absent only when every inverter reads 10 V or less |
| AC input power | Sum of both inverters' AC input power; 0 W displays as 0 W |

- **Complete values:** a tile is complete only when both inverters have current readings within one poll interval of each other. Otherwise it says partial, stale or unavailable, with the reason.
- **Whole-installation readings:** if Growatt ever sends one, it is used instead.
- **AC supply limitation:** this is measured after the transfer switch, so "present" means AC supply reaches the inverters, not that it comes from the utility grid.
- **Consumption limitation:** loads wired outside the inverters are not included.

### 8. Notification rules
- **Connectivity signal:** it uses the same availability, and Stale is a new state it can report. Existing rules that compare with Online, Offline or Unknown keep working.
- **Effect on incidents:** Growatt's flag on fresh data no longer opens incidents.
- **Renamed event:** the provider's own "went offline" event now reads "reported offline (provider)".

### 9–10. Tests and builds
| Run | Passed | Failed | Skipped |
|---|---|---|---|
| Backend with disposable test databases (two clean runs) | 394 | 0 | 11 |
| Backend without test databases | 345 | 0 | 60 |
| Frontend | 157 | 0 | 0 |

- **Builds:** the backend built with zero warnings and the frontend build passed. The main frontend bundle is now 529.7 kB; it was already over the size warning.
- **New tests:** 36 backend unit cases, 1 test on a real database and 12 frontend tests.
- **Changed assertions:** I changed four existing test assertions because the wording deliberately changed: three Growatt badge texts and one validation message.

### 11. Limitations
- **Possible flicker:** if Growatt's data timestamps lag more than 7.5 minutes, inverters will flip to Stale between polls.
- **Two freshness windows:** an inverter can show Stale while its individual readings still count as fresh, which they do for up to 15 minutes. The tooltip explains which applies.
- **Other providers:** Daikin, eWeLink and Tuya keep their existing windows, and their own pages and relay controls are unchanged. Applying 1.5× to them would be a separate decision.

### 12. Deployment
No migration, permission or setting change. Restart the API and deploy the rebuilt frontend. Then check Live Growatt: both inverters should show Online while Growatt still flags them, and the summary should show four values.

### Confirmations
- **Credentials:** vault credentials and OAuth behaviour were not modified.
- **Databases:** no real database records were modified. All database work used the throwaway local MySQL server, which is shut down again.
- **Destructive behaviour:** I found none to report.
- **Git:** nothing was pushed.
