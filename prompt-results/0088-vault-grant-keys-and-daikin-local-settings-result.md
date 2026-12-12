# Един външен ключ: токените на Daikin и eWeLink под ключа на хранилището, настройките на DaikinLocal в базата — резултат

- **Дата и час:** 2026-12-12 02:40 (Europe/Sofia)
- **Инструмент:** Claude Code
- **Commit:** този commit (`Vault-key OAuth grants and DaikinLocal settings profiles`)
- **Статус:** завършено. Кодът е в `5876622`. ИЗПЪЛНЕНИЕ е пуснато на 2026-12-12 (вижте раздела най-отдолу) и е записано в следващия commit на задачата.

## Какво е направено

**1. Токените на Daikin и eWeLink под ключа на хранилището**

- **Формат:** нов клас `ProviderGrantVault` с формат на хранилището: `HAG` + версия 1 + key ID + nonce + tag + шифриран текст.
  - Криптирането е AES-256-GCM. Провайдерът и собственикът (`oauthGrant:<owner>`) се удостоверяват като associated data.
  - Nonce-ът се резервира в `configuration_nonces`.
  - Токените остават в същите колони `token_envelope`. Няма миграция и няма промяна в правата.
- **Четене:** `DaikinSecrets` и `EwelinkVault` четат и двата формата.
  - При източник `Vault` новите и освежените токени се записват във формата на хранилището.
  - При `Legacy` се записват в стария формат, както досега.
- **Startup:** `DaikinOptions.VaultGrants` прави `Daikin:TokenKey` незадължителен при източник Vault.
  - Стар запис без ключа си спира startup-а (fail closed). Съобщението казва коя команда да се пусне.
  - Нов празен Data Protection key ring е допустим. Той пази само cookies и antiforgery, така че потребителите влизат наново.
- **Команда `--reencrypt-provider-grants=daikin|ewelink [--dry-run]`:**
  - Разкодира със стария механизъм и криптира наново с активния ключ на хранилището.
  - Проверява кръговото разкодиране, заменя реда само ако е непроменен и записва одит (`oauthGrant` / `credentialRotated`). Всичко е в една транзакция.
  - Идемпотентна е: повторното пускане отчита 0 за конвертиране.
  - Логва само бройки (event 6110). При грешка нищо не се променя.
- **Ротация:** `--rotate-configuration-keys` вече обхваща и токените във формата на хранилището.

**2. DaikinLocal в базата**

- **Профил:** по един профил `daikin-local` за всеки имот в `configuration_profiles`. Настройките са в `operational_settings`, без тайни.
  - Проверки: правилата от 0086, плюс „текущ климатик Daikin от този имот“ и най-много 16 уреда.
  - Ревизии и одит по настройка.
- **Settings:** нова карта **Daikin локално (LAN)** за Owner и Admin, през HTTPS.
  - Съдържа превключвател, интервал и уреди с избор от климатиците на имота и IP адрес. Показва и състоянието на всеки уред.
  - Маршрутите са `GET/PUT /api/v1/configuration/properties/{id}/daikin-local`.
  - Промените важат **без рестарт**: worker-ът чете профилите на всеки 30 s, а запис го събужда веднага.
- **Предимство:**
  1. изрично `DaikinLocal:Enabled=false` в конфигурацията (аварийното изключване);
  2. профилите;
  3. конфигурацията;
  4. нищо (изключено).
- **Поправка в `appsettings.json`:** махнах `DaikinLocal:Enabled=false`. Иначе на NAS без User Secrets стойността по подразбиране щеше да действа като аварийно изключване и Settings нямаше да има ефект. „Изключено по подразбиране“ вече идва от кода. Има тест за това.
- **Импорт:** `--import-provider=daikin-local [--dry-run] [--replace-revision=N]` създава профил за всеки имот на устройствата от конфигурацията.

**3. Документация**

- `docs/architecture/09-configuration-vault.md`: нови раздели за формата, командата, локалните профили, реда от ИЗПЪЛНЕНИЕ и rollback-а.
- `docs/integrations/daikin-local.md`: разделът „Configuration“ е пренаписан (Settings, предимство, импорт).
- Обновени са `docs/AI_HANDOFF.md`, редът 88 в `docs/prompts/README.md` и резюмето в промпт файла.

**Още:** `EwelinkCollectionTests.LostAcknowledgementsBackOffPerMeterThenReconnectTheSocket` беше нестабилен в пълния suite. Частта само за viewer вече подновява lease-а детерминирано при всяко сканиране.

## Проверки

- **Backend:** `dotnet build HomeAutomation.slnx -c Release` мина с 0 предупреждения. `dotnet test` мина: 365 unit и 82 integration теста (MySQL тестовете се пропускат без fixtures).
- **MySQL** (disposable схеми на локалния MySQL 8.0.46):
  - `ProviderGrantMySqlTests` на празна `homeautomation_grants_test` мина. Покрива:
    - липсващ или грешен стар ключ, липсващ AppId и липсващ ключ на хранилището → ясна грешка, нищо не е записано;
    - dry-run не пише;
    - грешка преди commit → rollback и на nonce-а, и на одита;
    - реалното пускане конвертира 1+1 и одитира; повторното отчита 0;
    - refresh записва във формата на хранилището;
    - зареждане без `TokenKey` и със съвсем нов key ring;
    - стар запис без ключ → fail closed с името на командата;
    - ротация k1 → k2 заедно с ред `daikin-local`, после старият ключ е изтрит и всичко се чете.
  - `DaikinLocalProfileMySqlTests` на мигрирана `homeautomation_daikin_local_profiles_test` мина. Покрива:
    - валидацията (9 невалидни случая);
    - правата: чужд имот → 404, Viewer и Operator → 403, Owner и Admin → записват;
    - конфликт на ревизии и одит;
    - импорт: отказ без `--replace-revision`, would replace, replaced, unchanged, would create, created;
    - HTTP маршрута: 401, 404, 403, 426 без HTTPS, 400 без antiforgery и при невалиден адрес, 204, 409;
    - worker-ът ползва профила, следва промяна веднага и спира при изключване;
    - аварийното изключване има предимство.
  - Засегнатите съществуващи suites минаха: DaikinLocal, WebPush, eWeLink, configuration scope, device settings.
- **Frontend:**
  - `npm.cmd test` мина: 294 теста, от тях 6 нови за картата.
  - Едно пускане, паралелно с бекенд тестовете, имаше 1 провал. Не се повтори в 3 последователни пускания, така че е тест, зависим от натоварването.
  - `npm.cmd run build` мина. Предупреждението за размера на главния chunk е отпреди.
- **Lint:** проектът няма отделен lint script. Type-check-ът (`tsc`) е част от build-а.
- **Без външни заявки:** нито една заявка към Daikin, eWeLink, CoolKit или уредите. Живата и dev базата не са пипани.

## Променени файлове

- Backend:
  - `Infrastructure/Configuration/ProviderGrantVault.cs` (нов), `ProviderGrantStore.cs` (нов), `ConfigurationKeys.cs`, `ProviderConfigurationStore.cs`, `ProviderRuntimeStore.cs`, `ProviderOptionMapping.cs`;
  - `Infrastructure/Daikin/DaikinSecrets.cs`, `DaikinOptions.cs`, `DaikinService.cs`; `Infrastructure/Ewelink/EwelinkService.cs`;
  - `Infrastructure/DaikinLocal/DaikinLocalProfiles.cs` (нов), `DaikinLocalOptions.cs`, `DaikinLocalPoller.cs`, `DaikinLocalRegistration.cs`;
  - `Api/Program.cs`, `ProviderConfigurationStartup.cs`, `ConfigurationEndpoints.cs`, `DaikinLocalWorker.cs`, `appsettings.json`.
- Frontend: `features/DaikinLocalSettings.tsx` (нов) и тестът му, `ConfigurationSettings.tsx` и тестът му, `shared/api.ts`, `shared/types.ts`, `styles.css`.
- Тестове: `IntegrationTests/ProviderGrantMySqlTests.cs` (нов), `IntegrationTests/DaikinLocalProfileMySqlTests.cs` (нов), `UnitTests/EwelinkCollectionTests.cs`.
- Документи: `docs/architecture/09-configuration-vault.md`, `docs/integrations/daikin-local.md`, `docs/AI_HANDOFF.md`, `docs/prompts/README.md`, `docs/prompts/0088-…md`, този файл.

## Какво остава

ИЗПЪЛНЕНИЕ върху живата инсталация, само с изрично одобрение и по реда от `09-configuration-vault.md#order-on-a-live-installation-and-rollback`:

1. **Миграции:** не са нужни. Проверява се `schema_migrations` (014–016).
2. **Backup:** спиране на backend-а и пълен backup с `backup-homeautomation.ps1 -DbPassword` (от DPAPI файла): базата, vault ключа и копие на Data Protection key ring-а и на `Daikin:TokenKey`.
3. **Импорт:** `--import-provider=daikin-local --dry-run`, после реален.
4. **Daikin:** `--reencrypt-provider-grants=daikin --dry-run` (очаква 1), после реално.
5. **eWeLink:** същото. Повторен dry-run на двата трябва да отчете 0.
6. **Старт:** `restart-backend.ps1`, после проверка на event 6100 за четирите провайдера и на нормалното четене.

Команди (от корена на repo-то, при спрян backend):

```powershell
dotnet run --project src/backend/HomeAutomation.Api -- --import-provider=daikin-local --dry-run
dotnet run --project src/backend/HomeAutomation.Api -- --import-provider=daikin-local
dotnet run --project src/backend/HomeAutomation.Api -- --reencrypt-provider-grants=daikin --dry-run
dotnet run --project src/backend/HomeAutomation.Api -- --reencrypt-provider-grants=daikin
dotnet run --project src/backend/HomeAutomation.Api -- --reencrypt-provider-grants=ewelink --dry-run
dotnet run --project src/backend/HomeAutomation.Api -- --reencrypt-provider-grants=ewelink
```

**User Secrets, които стават излишни след успешното изпълнение** (нищо не е махнато; пази ги, докато са нужни на backup-ите отпреди конвертирането):

- `Daikin:TokenKey`;
- старият Data Protection key ring (за токените; cookies ще имат нов);
- `DaikinLocal:Enabled`, `DaikinLocal:PollSeconds`, `DaikinLocal:Devices:*`. `DaikinLocal:Enabled=false` се оставя само там, където служи за аварийно изключване (например на NAS-а в София).

**Rollback:**

1. Спри API-то.
2. Restore на backup-а на базата от стъпка 2, заедно със старата конфигурация и ключовете.
3. Пусни старата версия.

Старата версия не чете новия формат. Затова без restore Daikin и eWeLink трябва да се оторизират наново.

## Изпълнение — 2026-12-12 10:33–10:40 (Europe/Sofia)

С изрично одобрение, след commit `5876622`. Първият опит (02:45) спря, преди да промени каквото и да е: старият backend отказа спиране (Access is denied). Потребителят го спря чрез рестарт на лаптопа.

| Стъпка | Резултат |
| --- | --- |
| 1. Миграции | Не са нужни. Командите сами проверяват 014–016 и минаха. |
| 2. Backup | Backend-ът не работеше. Backup-ът на базата е създаден и проверен: `C:\Users\Lenovo\AppData\Local\HomeAutomation\Backups\homeautomation_20261212-103336_665185a5.sql.gz` (SHA-256 `73C084BD…AFCF11`). Ключовете са в `…\Backups\keys_20261212-103336_665185a5\`: `vault-keys` (1 файл), `DataProtection-Keys` (7 файла) и `user-secrets.json` (съдържа `Daikin:TokenKey` и старата конфигурация). Копията са сверени по hash, а папката е само за текущия потребител. Backup-ът не е криптиран (gzip). |
| 3. daikin-local | Dry-run: имот 1, 2 уреда, would create. Реален: created, revision 1. Повторен dry-run: unchanged. |
| 4. Daikin | Dry-run: 1 grant, 1 в стария формат. Реален: 1 конвертиран. Повторен dry-run: 0 в стария формат, 1 вече в новия. |
| 4. eWeLink | Dry-run: 1 / 1. Реален: 1 конвертиран. Повторен dry-run: 0 в стария формат, 1 вече в новия. |
| 5. Старт | `restart-backend.ps1`: слуша на 5080, `/health/ready` е 200 Healthy, stderr е празен. Event 6100: growatt (Property 1), daikin, ewelink и tuya са Vault и **Valid**. |

В първите 4 минути:
- **Growatt:** прочете двата инвертора.
- **eWeLink:** WebSocket-ът се удостовери, а inventory-то върна 6 устройства. Токените и account key-ят се четат от новия формат.
- **Daikin и Tuya:** нямаше предупреждение „poll deferred“. Тези worker-и логват само при неуспех.
- **Локален Daikin:** чете профила (2 уреда, 60 s). И двата са „unavailable (timeout)“, което е очаквано извън мрежата в Стъргел.

Нямаше команди към устройствата.

**Излишни User Secrets (нищо не е махнато):**
- `Daikin:TokenKey`;
- старият Data Protection key ring (за токените);
- `DaikinLocal:Enabled`, `DaikinLocal:PollSeconds`, `DaikinLocal:Devices:*`.

Пази ги, докато пазиш backup-а отпреди конвертирането.

**Rollback:**
1. Спри backend-а.
2. Възстанови `homeautomation_20261212-103336_665185a5.sql.gz` с акаунта за миграции.
3. Върни `user-secrets.json` и DP ring-а от папката с ключовете (ако са променяни).
4. Пусни старата версия (`git checkout de4ee74`, после `restart-backend.ps1`).

Без restore старата версия не чете новите токени и Daikin и eWeLink трябва да се свържат наново.
