# 0004 — Milestone 2 — Growatt Read-Only Integration

- Промпт: [`0004-growatt-read-only-integration.md`](../docs/prompts/0004-growatt-read-only-integration.md)
- Дата и час: 2026-11-21 21:26:56 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `43d2de6ad9b7` (2026-11-21 21:26:46, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

Implemented the **read-only Growatt monitoring foundation** and committed it as `43d2de6`. The simulator remains operational, and the working tree is clean. Live Growatt monitoring remains disabled pending authorized access and a verified SPF 5000 ES read contract.

### Research and decision

Growatt documents third-party API access and installer-managed tokens. The ShinePhone account has no exposed token, and the available documentation did not establish this account’s eligibility or confirm the telemetry contract for both inverters. Home Assistant’s token compatibility list omits the SPF 5000 ES. That establishes a limitation of its integration while leaving official vendor coverage open. The research also covers community libraries and supported local options. [Growatt installer manual](https://cdn.growatt.com/pdf/Installer%20Operation%20Manual.pdf) · [Home Assistant compatibility](https://www.home-assistant.io/integrations/growatt_server/) · [Integration research](../docs/integrations/growatt.md)

### What changed

- The [read contract](../src/backend/HomeAutomation.Application/Growatt.cs) maps explicit Master and Slave identities and one shared battery. Measurements retain their source timestamps, and installation totals avoid summing mirrored readings.
- The [polling worker](../src/backend/HomeAutomation.Api/GrowattWorker.cs) uses sequential polls, timeouts, backoff, and server-provided retry delays. Growatt and simulator data use separate identities and telemetry sources in the existing MySQL schema.
- The [dashboard panel](../src/frontend/home-automation-web/src/features/GrowattPanel.tsx) displays configuration status and keeps Growatt readings separate from the simulator. The [prompt archive](../docs/prompts/0004-growatt-read-only-integration.md) records the original brief and execution results.

### Verification and next milestone

Both builds passed, along with **19 backend tests and 4 frontend tests**. An isolated MySQL 8.0 fixture passed fresh and repeat migrations, synthetic Growatt write/readback, deduplication, receipt timestamp checks, and simulator isolation. The updated local API reported healthy readiness and resumed simulator persistence.

**Next milestone:** Ask Growatt or the installer to confirm read-only authorization for the account’s region and both SPF units. Obtain the official read contract, rate limits, and sanitized responses, then implement and verify the live transport against those responses. [Enablement checklist](../docs/integrations/growatt.md)

## Файлове в commit

- `README.md`
- `docs/architecture/05-integrations.md`
- `docs/integrations/growatt.md`
- `src/backend/HomeAutomation.Api/GrowattWorker.cs`
- `src/backend/HomeAutomation.Api/MonitoringEndpoints.cs`
- `src/backend/HomeAutomation.Api/Program.cs`
- `src/backend/HomeAutomation.Application/Growatt.cs`
- `src/backend/HomeAutomation.Application/Monitoring.cs`
- `src/backend/HomeAutomation.Domain/Devices.cs`
- `src/backend/HomeAutomation.Domain/Telemetry.cs`
- `src/backend/HomeAutomation.Infrastructure/Growatt/GrowattMapper.cs`
- `src/backend/HomeAutomation.Infrastructure/Growatt/GrowattOptions.cs`

Пълен списък: `git show --name-only 43d2de6ad9b7`.

Ръчни команди и отворени въпроси: виж финалното резюме.
