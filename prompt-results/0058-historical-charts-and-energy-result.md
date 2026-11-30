# Резултат: HomeAutomation — Milestone 7C: Historical Charts, Energy Visualization and Device Comparisons

- **Промпт:** [docs/prompts/0058-historical-charts-and-energy.md](../docs/prompts/0058-historical-charts-and-energy.md)
- **Дата и час:** 2026-11-26 09:36 (Europe/Sofia)
- **Инструмент:** Claude Code
- **Commit-и:** `33a2c5c` (2026-11-26 08:50) Add Milestone 7C history charts with energy provenance and comparisons
- **Статус:** завършено
- Възстановено от историята на сесиите на 2026-11-30.

## Резюме

Milestone 7C is implemented and committed locally as `33a2c5c` (not pushed). It is **not deployed**: I didn't touch the live database, didn't restart the backend, and contacted no provider or device. I've shut down the throwaway MySQL test server; your MySQL80 service is untouched.

**History page**
- There's a new **History** entry in the navigation, and each logical device on the Devices page has a "View history" link.
- You pick a logical device, a measurement and a time range. A measurement the current device no longer reports stays selectable and is labelled.
- The filters are part of the page address, so a history view can be shared or bookmarked.
- The page loads on demand as a separate 34 kB file, so the rest of the app doesn't get heavier.

**Ranges and resolutions** (all dates in the property's time zone):

| Range | Default | Also available |
| --- | --- | --- |
| Last 24 hours | Hourly | Individual readings (up to 5,000, with a notice if there are more) |
| Last 7 days | Hourly | Daily |
| Last 30 days | Daily | Hourly |
| Last 12 months | Monthly, built from daily data | Daily |
| Custom | Chosen automatically | Kept within the API limits (31 days hourly, 366 days daily) |

**Charts**
- **Temperature, humidity, power, voltage, current:** an average line with a shaded minimum-to-maximum band.
- **Energy:** measured (from device counters) as solid bars; estimated (from power readings) as hatched bars in a separate, labelled chart. The two are never stacked or added together. Partial periods are translucent with a dashed outline.
- **Relays:** hours ON, OFF and with no data, per period.
- **Individual readings:** the line breaks wherever readings are further apart than the device's normal reporting interval, and at every device replacement.

**Data quality**
- Each period is marked complete, incomplete (below 80% coverage), no reading, not yet aggregated, or not reported by the assigned device. Each state has its own pattern, a count and a short explanation.
- Real zero readings stay zero. Missing data is never shown as zero.
- Summaries for the whole range (and the monthly values) weight averages by how much time was actually covered; they never average the averages. A partial total is labelled as partial.
- Every chart also has a hidden table for screen readers.

**Replacements:** each device change inside the range is listed with its exact time (with UTC offset) and the old → new device names, and marked on the chart. On hourly or daily charts the marker sits on the period containing the change; on individual readings it's at the exact moment. If the current device doesn't report the chosen measurement, the page says so and the earlier readings stay visible.

**Comparison:** you can add up to three more logical devices that record the same measurement. Each keeps its own gaps and coverage on a shared time axis, lines are distinguished by colour and dash pattern, and values are never added together.

**Before deployment:** until migrations 017 and 018 are applied, History shows "History is not available yet". That's distinct from "No readings were recorded", "Not yet aggregated" and a general load failure. Without logical devices, the page points to the initialization command.

**Backend changes**
- I added two optional fields to the existing logical-device API: the measurements recorded for each logical device, and each source's reporting interval (used to break lines at gaps). There is no new endpoint and no migration.
- Both fields are covered by database and API tests.

**Verification**
- **Frontend:** the production build passed with no size warnings; 82 Vitest tests passed (24 new history tests, plus a test for the Devices link).
- **Backend:** Release build with 0 warnings; 265 tests passed and 11 were skipped (other opt-in database suites), run against the throwaway MySQL 8.0.46 instance.

Three real bugs turned up while testing and are fixed:
- The date formatting combined two options that browsers reject, which would have broken the page in real browsers too.
- A test file that imported shared fixtures was running another test file's tests a second time.
- The main bundle crossed Vite's size warning, which lazy-loading the page fixed.

**Not included**
- **eWeLink power:** continuous collection is a separate milestone. Until then its history shows the real, often low, coverage, and nothing is filled in.
- **Interactions:** there's no zoom or drag-to-select beyond the range picker, and no export.
- **Comparisons and coverage:** comparing different measurements isn't supported, and devices without a logical identity have no history page.

Full details are in `docs/architecture/12-history-charts.md`; the README, handoff and prompt 0058 are updated.
