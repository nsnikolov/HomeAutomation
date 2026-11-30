# HomeAutomation — Fix Initial Property Ownership

- Промпт: [`0042-fix-initial-property-ownership.md`](../docs/prompts/0042-fix-initial-property-ownership.md)
- Дата и час: 2026-11-24 15:39:32 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `5e33da313f3f` (2026-11-24 15:39:24, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

Confirmed that your account is the **sole Viewer** of Countryside House (property 1). Migration 002 seeded the property, and account bootstrap granted Viewer access separately. Your live membership is still Viewer.

**To promote your account to Owner**, confirm the backend points to the intended Home Automation database, then run this from the repository root in PowerShell:

```powershell
$env:PropertyAdmin__AccountEmail = Read-Host 'Your dashboard sign-in email'
try {
    dotnet run --project src/backend/HomeAutomation.Api -- --promote-initial-owner
} finally {
    Remove-Item Env:PropertyAdmin__AccountEmail
}
```

The command rechecks that the email belongs to the sole Viewer of the seeded property before updating that one membership. After success, reload the dashboard to see **Configure dashboard**. The new `--create-property` command creates the property and assigns its creator as Owner in one transaction. [Administration guide](../README.md#assign-the-initial-owner-of-countryside-house)

The Release build passed, along with **163 backend tests**. Eight unrelated opt-in tests were skipped. Both commands were verified against isolated MySQL 8.0.46. Committed locally as `5e33da3` without pushing.

## Файлове в commit

- `README.md`
- `src/backend/HomeAutomation.Api/Program.cs`
- `src/backend/HomeAutomation.Api/PropertyAdminCommands.cs`
- `src/backend/HomeAutomation.Infrastructure/MySql/PropertyAdministration.cs`
- `tests/HomeAutomation.UnitTests/PropertyAdministrationMySqlTests.cs`
