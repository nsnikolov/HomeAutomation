# Резултат: HomeAutomation — Remove redundant room assignment controls

- **Промпт:** [docs/prompts/0064-remove-redundant-room-controls.md](../docs/prompts/0064-remove-redundant-room-controls.md)
- **Дата и час:** 2026-11-27 13:27 (Europe/Sofia)
- **Инструмент:** Claude Code
- **Commit-и:** `ae1df1d` (2026-11-27 13:27) Remove inline room controls from provider device cards
- **Статус:** завършено
- Възстановено от историята на сесиите на 2026-11-30.

## Резюме

I removed the room dropdown and **Save room** button from the Daikin, eWeLink and Tuya device cards and committed the change locally as `ae1df1d`. Nothing was pushed. Growatt cards never had these controls.

**What changed:**
- **Assign here:** still shown on cards for devices not yet in any property. It now assigns the device with no room, through the same assign endpoints as before. eWeLink and Tuya show it only to users who can manage devices, as before; Daikin shows it on every unassigned card, as before. A failed assignment shows an error on the card.
- **Changing a room:** now done only through **Change room…** in the device's menu on the Devices page, which is unchanged.
- **One difference to note:** you can no longer pick a room at the moment you click Assign here. The device joins the property with no room, and you set the room afterwards from Devices.
- **Cleanup:** removed the room state, room loading and "Rooms could not be loaded" alerts that only those controls used. The three cards now share one small Assign here component instead of three copies.
- **Backend:** no API, database or migration changes. No destructive backend behavior was involved, so there was nothing to report under that constraint.

**Tests:**
- **Build:** the frontend production build passed. The large main-bundle warning was already there before this change.
- **Test suite:** all 113 frontend tests passed, including 5 new ones. They check, for Daikin, eWeLink and Tuya, that:
  - only unassigned cards show Assign here, and it sends no room;
  - the page refreshes after assigning, without a reload;
  - no card has a room dropdown or Save room;
  - rooms are no longer fetched on these pages;
  - viewers don't see Assign here.
- **Backend tests:** not rerun, because no backend code changed.
- **Running the tests on Windows:** they only work when started from a folder path written with an upper-case `C:\`. From a lower-case `c:\` path or Git Bash, every test file fails with "Vitest failed to find the current suite" before any test runs. I added this to the handoff.

The handoff, the property-management and frontend architecture docs, and prompt 0064 with its index entry are updated in the same commit. Vault credentials, OAuth flows and all databases were not touched. Graphify isn't installed here, so the knowledge graph wasn't updated.
