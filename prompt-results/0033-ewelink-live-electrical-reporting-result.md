# Milestone 4H — eWeLink UIID 32 Live Electrical Reporting

- Промпт: [`0033-ewelink-live-electrical-reporting.md`](../docs/prompts/0033-ewelink-live-electrical-reporting.md)
- Дата и час: 2026-11-23 20:19:29 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `ddc9f87499d1` (2026-11-23 20:19:18, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

Implemented Milestone 4H in local commit `ddc9f87`. Live electrical reporting is off by default. When enabled, an authorized operator viewing the eWeLink page activates reporting for up to eight verified, online PSF-X67 meters. Visible tabs share the existing account WebSocket and renew each meter’s reporting window about every 50 seconds. Renewal stops when the last viewer leaves.

The dashboard distinguishes **activation accepted** from **live measurements received**. A CoolKit rejection stops activation and displays the provider code. Five-minute HTTP polling and relay protections remain in place. CoolKit only sends electrical reports when readings change enough to cross its reporting thresholds. [CoolKit UIID protocol](https://github.com/CoolKit-Technologies/eWeLink-API/blob/main/en/UIIDProtocol.md#uiid5-power-detection-single-channel-plug)

Both builds passed. Backend tests passed 142 with seven opt-in MySQL tests skipped. All 31 frontend tests passed. No migration was required. Verification used mocks, so live acceptance and reporting on the installed meters remain unverified.

To enable it, set `Ewelink:EnableLiveElectricalReporting=true` alongside `Ewelink:EnableWebSocket=true`, restart the backend, and open the eWeLink page as the linked operator. [Setup and troubleshooting](../docs/integrations/ewelink-cloud.md:48)

## Файлове в commit

- `docs/integrations/ewelink-cloud.md`
- `src/backend/HomeAutomation.Api/EwelinkEndpoints.cs`
- `src/backend/HomeAutomation.Api/Program.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkClient.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkElectricalReporting.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkService.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkSocketProtocol.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkSocketWorker.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkStore.cs`
- `src/frontend/home-automation-web/src/features/EwelinkPanel.test.tsx`
- `src/frontend/home-automation-web/src/features/EwelinkPanel.tsx`
- `src/frontend/home-automation-web/src/features/useEwelinkElectricalViewer.ts`

Пълен списък: `git show --name-only ddc9f87499d1`.

Ръчни команди и отворени въпроси: виж финалното резюме.
