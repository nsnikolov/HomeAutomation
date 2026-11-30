# Резултат: HomeAutomation — Remove Runtime Simulation Data and Implement Safe Cleanup

- **Промпт:** [docs/prompts/0061-remove-runtime-simulation-data.md](../docs/prompts/0061-remove-runtime-simulation-data.md)
- **Дата и час:** 2026-11-26 23:01 (Europe/Sofia)
- **Инструмент:** Claude Code
- **Commit-и:** `b64028a` (2026-11-26 23:01) Remove runtime simulation and add explicit simulator data cleanup
- **Статус:** завършено
- Възстановено от историята на сесиите на 2026-11-30.

## Резюме

The simulator is now off by default. Normal operation shows only real provider data, and there is a separate, explicit command to delete stored simulator data. It's committed locally as `b64028a` (not pushed). Nothing live was touched, and no cleanup has run against your real data.

**What depended on the simulator**
- **It was always running:** `Simulator:Enabled` was `true` by default. Every 10 seconds it wrote six demo devices into Countryside House, your real property, and pushed SignalR updates.
- **Simulator-only pages:** the Devices page cards and the whole Energy page read only simulator data through `/state`, `/devices` and `/history`. Energy also used the simulator's 10-second interval to decide where its charts had gaps.
- **Mixed in elsewhere:** the dashboard source list, history (raw and hourly), logical-device history, and logical-device initialization and auto-provisioning all included simulator data.

**How runtime simulation was disabled**
- **Off by default:** it is now off in code and in `appsettings.json`. It runs only if explicitly enabled, is never a fallback, and the simulator code stays for development and tests.
- **Real data only:** Devices and Energy show real-provider devices, with the latest reading per measurement and freshness from each provider's existing rules. When a reading is missing, the page says so instead of showing a made-up value.
- **Stored simulator data hidden:** existing simulator rows no longer appear on the dashboard, in History or in logical-device history. A saved dashboard widget that used one shows "The source is no longer available for this property" until you edit it.
- **Logical devices:** simulated hardware never gets a logical device and can't be newly assigned.
- **Energy page:** the simulator-only "water heater counter" card is gone, and the battery chart now picks whichever device actually reports battery power.

**The cleanup command**

Run these from the repository root:
- Dry run (writes nothing; the normal runtime account is enough):
  `dotnet run --project src/backend/HomeAutomation.Api -- --cleanup-simulator-data --simulator-property=1`
- Deletion (needs a maintenance account):
  `dotnet run --project src/backend/HomeAutomation.Api -- --cleanup-simulator-data --simulator-property=1 --execute --confirm-simulator-data-deletion`

How it decides and what it does:
- **Ownership by provenance, never device names:** a row counts as simulator-owned only if it hangs off the property's `simulator` connection or `simulator:` inventory keys, or has source `simulator`.
- **Mixed records are kept and listed in the dry run:**
  - a device also bound to a real provider;
  - a logical device that also has real hardware, together with the simulated hardware it references;
  - any simulator series on kept hardware.
- **Order of work:** it deletes raw readings in resumable batches, then everything else in one transaction. If the data changed since the dry run, it refuses and asks for a new dry run. It also refuses to run while the simulator is enabled.
- **Never touched:** dashboard layouts (simulator references are only listed for you to edit), the property, rooms, users, the encrypted settings store and the seeded setup rows.
- **Permissions:** `SELECT, DELETE` on the schema plus `UPDATE` on `properties`. The normal runtime account is unchanged and lacks `DELETE`, so it can't run the deletion. No new migration.

**Tests**
- **Backend:** the Release build had no warnings. With the throwaway MySQL 8.0.46 test databases, 320 tests passed and 11 were skipped (opt-in suites without their databases set up), on two runs in a row. Without those databases, 293 passed and 38 were skipped.
- **Real data preserved:** the new tests confirm that after cleanup, real readings, hourly totals, devices, mixed logical-device history, dashboards and seeded rows are unchanged. They also cover a dry run that writes nothing, a safe rerun, recovery after a failure, and a schema without the optional tables.
- **CLI against the throwaway server:** a dry run worked with the runtime account; deletion worked with an account holding exactly the documented permissions; a rerun found nothing to delete; and deletion with the runtime account was refused without changes.
- **Frontend:** the production build passed and all 93 Vitest tests passed.
- **One test changed:** a logical-device test used a simulator device as its "new hardware". Since simulated hardware is now never auto-provisioned, it uses a Growatt device instead.

**Risks and open items**
- Your live Countryside House property probably holds months of 10-second simulator readings. The deletion may take minutes, but it can be resumed.
- Check that no `Simulator__Enabled=true` environment variable or User Secret is set on the live machine. One would override the new default.
- Deleted rows come back only from a backup; turning the simulator back on just writes new demo data. Dashboard widgets that used simulator data need editing by hand.

**Deployment (only with your approval)**
1. Check what's running and which migrations are applied.
2. Take a full backup and verify it.
3. Apply any pending migrations.
4. Restart with the simulator off.
5. Confirm no new simulator readings appear.
6. Run the dry run.
7. Review the counts, preserved records and dashboard references.
8. With your approval, run the deletion with the maintenance account and keep its output.
9. Check that provider data counts are unchanged.
10. Check Dashboard, Devices, Energy and History.
11. Rerun the dry run to confirm there's nothing left.

The full procedure, including rollback, is in [15-simulator-removal.md](docs/architecture/15-simulator-removal.md). I also updated the README (including a "Remove simulator data" section), docs 09, 10 and 14, ADR 0004, the handoff, and the archived prompt (0061).
