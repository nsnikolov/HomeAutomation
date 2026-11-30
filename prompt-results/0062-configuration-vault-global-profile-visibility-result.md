# Резултат: Configuration Vault global profile visibility in Settings

- **Промпт:** [docs/prompts/0062-configuration-vault-global-profile-visibility.md](../docs/prompts/0062-configuration-vault-global-profile-visibility.md)
- **Дата и час:** 2026-11-26 23:46 (Europe/Sofia)
- **Инструмент:** Claude Code
- **Commit-и:** `b19d763` (2026-11-26 23:46) Show installation-wide vault profiles on property Settings
- **Статус:** завършено
- Възстановено от историята на сесиите на 2026-11-30.

## Резюме

Your credentials are stored correctly; the Settings page was misreporting them. It's fixed and committed locally as `b19d763` (not pushed). No database records were touched and the scope rules are unchanged.

**Root cause**
- **The API filter is not the bug.** Global profiles (`scope_id = 0`) belong to the whole installation; property profiles (`scope_id = N`) belong to one property and are stored separately, with no inheritance. Daikin, eWeLink and Tuya each have one installation-wide account kept in the global profile, and the configuration guide states a property profile can't stand in for it. Loading property 1 therefore correctly reads only `scope_id = 1` rows.
- **The page caused the misreport:**
  - It listed all four providers under the property heading. Daikin, eWeLink and Tuya have no property rows there, so they showed "Not configured" and "Staged configuration incomplete", even though their global profiles hold credentials.
  - The "Global configuration" section, where those credentials are, only appears for the designated installation administrator. For everyone else the API returns 404 and the page hides it.
  - Daikin had the same problem; it just wasn't in your report.

**Why I didn't make property views inherit global profiles**

That would change the documented rules. The property form would then display global values while saving into the property profile, which would mislead and could expose global identifiers to people who aren't allowed to see them.

**The fix**
- **Backend:** each provider on a property page now also reports whether a global profile exists and what it holds. That's only its revision plus yes/no flags for each credential and identifier; no secrets, identifier values or encrypted data. Providers with one installation-wide account are marked as such.
- **Settings page:** cards for Daikin, eWeLink and Tuya on a property page now show:
  - "Installation-wide profile complete", "incomplete" or "No installation-wide profile";
  - which global fields are configured;
  - that the fields underneath set up a separate property profile;
  - "Not staged for this property" instead of "Not configured" for empty property fields.

  Growatt and the administrator's global section are unchanged.
- **Unchanged:** saving still goes to the scope you're editing.

With your data, the property 1 page will show eWeLink, Tuya and Daikin as "Installation-wide profile complete", provided their global identifiers are also present.

**Tests**
- **Backend:** the Release build had no warnings. With the throwaway MySQL 8.0.46 test databases, 321 tests passed and 11 were skipped (opt-in suites without their databases set up). Without those databases, 293 passed and 39 were skipped.
- **New regression test:** it recreates your layout (three global profiles plus a Growatt property profile) and runs as the limited runtime database account. It checks that:
  - the property view stays scoped and reports the global profiles as present;
  - no values or encrypted data leak into the property view;
  - the global view is still administrator-only;
  - saving a property eWeLink profile leaves the global row unchanged.
- **Frontend:** the production build passed and all 95 Vitest tests passed, including 2 new Settings tests.

I updated the configuration vault guide and the handoff, and archived the prompt as 0062.
