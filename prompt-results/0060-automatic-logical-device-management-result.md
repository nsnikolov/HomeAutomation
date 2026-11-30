# Резултат: HomeAutomation — Milestone 7E: Automatic Logical Device Management

- **Промпт:** [docs/prompts/0060-automatic-logical-device-management.md](../docs/prompts/0060-automatic-logical-device-management.md)
- **Дата и час:** 2026-11-26 16:44 (Europe/Sofia)
- **Инструмент:** Claude Code
- **Commit-и:** `ef4348d` (2026-11-26 16:44) Add Milestone 7E logical device management and automatic provisioning
- **Статус:** завършено
- Възстановено от историята на сесиите на 2026-11-30.

## Резюме

Milestone 7E is committed locally as `ef4348d` (not pushed). New hardware now gets a logical device automatically, and the full lifecycle can be managed from the Devices page. Everything was tested only against mocks and a throwaway database; nothing live was touched.

**How new hardware gets a logical device**
- **The check:** every 5 minutes (on by default; `LogicalDevices:AutoProvision`, `LogicalDevices:ProvisionIntervalMinutes`), the backend looks for physical devices that have never had a logical device and that report at least one measurement. Each one gets a logical device marked "auto-created".
- **Only initialized properties:** it only acts on properties that already use logical devices. Deploying this version therefore never bulk-creates identities: the dry-run-first initialization command is still the first step for each property.
- **No duplicates:** each property is handled in one locked transaction, and the database allows only one auto-created logical device per physical device. Repeated discovery, restarts and two runs at once can't create a second one. Hardware that was ever unassigned or moved is never given a new identity.
- **Name, room and history:** it keeps the inventory name, adding the model or a number if that name is taken, and reuses the device's room. The device's existing readings stay with it, as initialization already does.
- **Failures:** a failure retries later with increasing delays and doesn't affect telemetry collection. Growatt's inverter serial check, the providers and eWeLink collection are unchanged.

**When new hardware actually replaced old hardware**
1. On **Devices → Unassigned and new hardware**, choose **Use as replacement for an existing logical device**. This opens the existing replacement form with the new hardware preselected.
2. Before saving, the form shows:
   - how many of the new device's readings fall before the replacement time and will stay with its auto-created logical device;
   - whether that auto-created device would be left without hardware;
   - how many dashboard measurements point at it.
3. You confirm the exact time, and confirm separately if readings will stay behind. The auto-created device can be archived in the same step.

Nothing is merged or deleted. Raw readings, hourly totals and dashboard widgets are never rewritten. A widget pointing at the archived device shows "archived" until you edit it.

**Management on the Devices page**
- Filters by room, provider, kind, assignment and active or archived status, with a badge showing how each device was created.
- Create a logical device, with or without hardware, and edit its details. If someone else saved in the meantime, you're told to reload.
- Assign, replace, unassign at an explicit time, archive with confirmation, and restore. Restoring never reconnects the old hardware.
- Viewers see everything but no actions. Owner and Admin can make changes, enforced on the server, and every change is recorded with who made it; automatic ones show as `system:provision`.

**New APIs and migration**
- Migration 019 adds a `creation` column to `logical_devices` and new history-log actions. Logical devices and History now need 017, 018 and 019 together. No new database permissions.
- New routes:
  - `GET /physical-devices`
  - `GET /{id}/release-preview`
  - `POST /{id}/unassign`
  - `POST /{id}/restore`
- Changes to existing routes:
  - creating a logical device no longer needs hardware;
  - edits can carry `expectedUpdatedAt` to detect conflicting saves;
  - assign and replace accept `releaseFrom`, `acceptReleasedHistory` and `archiveReleased`;
  - new error codes `releaseRequired` (409) and `historyConfirmation` (400).

**Tests**
- **Backend:** the Release build had no warnings. With the throwaway MySQL 8.0.46 test databases, 302 tests passed and 11 were skipped (opt-in suites without their databases set up), on two runs in a row. Without those databases, 281 passed and 32 were skipped.
- **New database tests** ran under the limited runtime database account. They cover the 018 → 019 upgrade, provisioning (including two runs at once and a simulated failure with retry), the management actions with permission checks, and replacement with history continuity at the exact time.
- **Frontend:** the production build passed and all 90 Vitest tests passed, 7 of them new.

**Two intended behavior changes in existing features**
- Choosing hardware that another logical device is using now returns `releaseRequired` instead of a generic conflict. Two 7B tests were updated to match.
- The replacement form now lets you select in-use hardware, with an explanation, instead of disabling it.

**Limitations**
- New hardware is picked up within the 5-minute check interval, not instantly.
- Giving new identity to hardware already used elsewhere has to go through assign or replace with an explicit release.
- Nothing was verified on the live inventory.

**To deploy later (only with your approval)**
1. Back up the database.
2. Apply migrations 017–019.
3. Restart the backend.
4. Run the 7A backfill, dry run first.
5. Run the logical-device initialization, dry run first.
6. Check the Devices page and the dashboard.

Set `LogicalDevices:AutoProvision=false` before restarting if you want automatic provisioning off.

I added [14-logical-device-management.md](docs/architecture/14-logical-device-management.md) and an ADR 0007 addendum, and updated docs 04, 11 and 12, the README deployment steps, the handoff, and the archived prompt (0060). I haven't started another milestone.
