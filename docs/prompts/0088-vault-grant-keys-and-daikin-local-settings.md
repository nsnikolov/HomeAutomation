# Един външен ключ: токените на Daikin и eWeLink под ключа на хранилището, настройките на DaikinLocal в базата

Date: 2026-12-12

## Original prompt

Задача: преди пренасянето на Synology (промпт 0089) намали външната конфигурация до минимум. Целта е след тази задача отвън да остават само данните за базата и ключът на хранилището (vault). Тази задача пише код и тестове и след това, с моето изрично одобрение, изпълнява стъпките върху живата инсталация по реда в раздел ИЗПЪЛНЕНИЕ. Нищо върху живата база не се пуска, преди всички тестове да минат.

КОНТЕКСТ
- Настройките на Growatt, Tuya, Daikin и eWeLink вече са в хранилището (`ConfigurationVault:Providers:*:Source = Vault`). Виж `docs/architecture/09-configuration-vault.md`.
- Извън базата има още:
  - `Daikin:TokenKey`: разкодира access/refresh токените на ONECTA в таблиците на Daikin.
  - ASP.NET Core Data Protection key ring: разкодира токените и account key-я на eWeLink. На Windows `DataProtection:KeyDirectory` не е зададен (`Program.cs` ред ~301), така че key ring-ът е в стандартната папка на Windows и е защитен с DPAPI. Не може да се пренесе на Linux.
  - `DaikinLocal:*` в User Secrets (`Enabled`, `PollSeconds`, `Devices:N:Host`, `Devices:N:DeviceId`), от промпт 0086.
- Ако токените на Daikin и eWeLink се прекриптират с ключа на хранилището, докато още сме на Windows, на NAS-а няма да трябват нито `Daikin:TokenKey`, нито старият key ring, и eWeLink няма да се свързва наново.

ИЗИСКВАНИЯ

1. Токените на Daikin и eWeLink под ключа на хранилището
- Нова команда за поддръжка, например `--reencrypt-provider-grants=daikin|ewelink` с `--dry-run`. Тя:
  - разкодира съществуващите токени със стария механизъм (`Daikin:TokenKey` / Data Protection);
  - ги криптира наново със съществуващия envelope на хранилището (AES-256-GCM, активният key ID, nonce ledger и одит), в една транзакция;
  - е идемпотентна: повторно пускане отчита 0 за конвертиране;
  - при грешка не променя нищо (rollback на цялата транзакция) и не показва стойности.
- След конвертирането новите и освежените токени се записват във формата на хранилището, когато източникът е Vault.
- Четенето поддържа и двата формата, докато има стари записи. Когато няма стари записи, startup НЕ изисква `Daikin:TokenKey` и стария key ring. Ако има стари записи, а липсва старият ключ, startup спира с ясна диагностика (fail closed, както досега).
- Командата за ротация на ключовете (`--rotate-configuration-keys`) трябва да обхваща и тези токени.
- Data Protection остава само за cookies и подобни. Нов празен key ring на нова машина е допустим (само нов вход).
- Документирай rollback: преди конвертирането backup на базата и на ключовете; връщане = restore на backup-а и старата конфигурация.

2. DaikinLocal в базата
- Настройките на локалния адаптер (Enabled, PollSeconds, списък `{ Host, DeviceId }`) стават обикновен (не таен) профил в хранилището, по имота на устройствата, със същите проверки като в 0086: само частни адреси (RFC 1918), уникални устройства, устройството да е Daikin от същия имот, граници на интервала.
- Секция в Settings за Owner/Admin на имота: включване/изключване, интервал, устройства (избор от Daikin устройствата на имота) и адрес. Промените да важат без рестарт, ако е лесно (напр. worker-ът чете профила на всеки цикъл или при промяна). Иначе ясно съобщение, че трябва рестарт.
- Команда за импорт от сегашната конфигурация (като другите провайдери, с `--dry-run`).
- Аварийно изключване на ниво инсталация: ако `DaikinLocal:Enabled=false` е зададено изрично в конфигурацията, то има предимство пред профила. Това трябва за NAS-а в София, където адресите от Стъргел не са достъпни.
- Без профил и без конфигурация поведението е като досега (изключено).

3. Документация
- Обнови `09-configuration-vault.md`, `daikin-local.md` и AI_HANDOFF. Добави ред за промпта в `docs/prompts/README.md`.
- Опиши реда от раздел ИЗПЪЛНЕНИЕ и rollback-а, за да може да се повтори ръчно.

ТЕСТОВЕ (без реални заявки към провайдери и устройства)
- Прекриптиране: dry-run не пише; реалното конвертира и одитира; повторното отчита 0; грешка по средата → нищо не е променено; липсващ стар ключ → ясна грешка.
- След конвертирането: refresh записва във формата на хранилището; startup минава без `Daikin:TokenKey` и без стария key ring; стар запис без ключ → fail closed.
- Ротацията обхваща токените.
- DaikinLocal: валидация, права в Settings API (Owner/Admin, чужд имот → отказ), worker-ът ползва профила, импортът от конфигурацията, аварийното изключване има предимство.
- Всички съществуващи тестове, lint, type-check и build (backend и frontend). Тестове с MySQL на отделна disposable схема, както досега.

ИЗПЪЛНЕНИЕ (с моето изрично одобрение, само след като всички тестове минат и кодът е commit-нат)
Работещият backend е старата версия: тя не може да чете токени в новия формат, а може и да освежи токен по време на прекриптирането. Затова той се спира за цялото време.
Паролата на `home_migrator` е в DPAPI файла на текущия Windows потребител (`%LOCALAPPDATA%\HomeAutomation\secrets\migration-password.dpapi`), който ползва `run-migrations.ps1`. Не питай за парола, не я показвай и не я записвай никъде другаде. Ако файлът липсва, спри преди стъпка 1 и ми кажи. `run-migrations-with-backup.ps1` е интерактивен (иска YES и парола), затова не го ползвай.
1. Миграция, ако има: `run-migrations.ps1` (неинтерактивен: първо backup, после миграции, после рестарт на backend-а). Провери `schema_migrations` (име и checksum).
2. Спри backend-а и направи пълен backup с `backup-homeautomation.ps1`, като му подадеш паролата от същия DPAPI файл като SecureString (`-DbPassword`): базата и външните ключове (vault ключа, а ако скриптът не го покрива, копие на Data Protection key ring-а и на `Daikin:TokenKey` в защитената backup папка). Запиши къде е backup-ът.
3. Импорт на daikin-local: `--dry-run`, после реален.
4. Прекриптиране на Daikin: `--dry-run`, после реално. После същото за eWeLink. Повторен dry-run на двете трябва да отчете 0.
5. Пусни новата версия с `restart-backend.ps1` (с по-дълъг timeout, ако build-ът се бави). Провери startup event 6100 за четирите провайдера и че в рамките на един цикъл Daikin, eWeLink, Growatt и Tuya четат нормално, а локалният Daikin е reachable, ако машината е в мрежата в Стъргел. Иначе unavailable е очаквано.
Спри и НЕ продължавай, ако: backup-ът се провали; dry-run покаже конфликт, грешка или неочакван брой записи; реалната команда върне грешка; новата версия не стартира. В такъв случай пусни отново старата версия, ако е нужно restore от backup-а по документирания rollback, и ми опиши точно какво стана.
Без команди към устройствата (локални или през облака) извън нормалното четене.

ОГРАНИЧЕНИЯ И COMMIT
- По време на разработката и тестовете: без заявки към Daikin, eWeLink и устройствата. След рестарта в ИЗПЪЛНЕНИЕ е позволено само нормалното четене. Без тайни в кода, тестовете, логовете и резюмето.
- Ако трябва миграция: нова номерирана миграция, първо проверена на disposable тестова схема, после приложена по раздел ИЗПЪЛНЕНИЕ.
- Не махай нищо от User Secrets. Само ми кажи кои стават излишни.
- Запиши резултата в `prompt-results/` по правилото от CLAUDE.md.
- Накрая: какво точно е изпълнено и с какъв резултат (бройки от dry-run и реалните команди, без стойности), къде е backup-ът, кои User Secrets стават излишни, как се връщам назад, променените файлове и hash-а на commit-а.

Ако тестовете минат, направи commit.

## Execution summary

2026-12-12, Claude Code. The code, tests and documentation are done. The ИЗПЪЛНЕНИЕ steps ran on 2026-12-12 with approval (see the result file): backup, daikin-local import (1 property, 2 units), Daikin and eWeLink grants re-encrypted (1 each, repeated dry runs 0), new backend started with all four providers `Valid`. No migration was needed.

- **Grants:** `ProviderGrantVault` (vault format `HAG` v1), with `DaikinSecrets` and `EwelinkVault` reading both formats and writing the vault format with the `Vault` source. `DaikinOptions.VaultGrants` makes `Daikin:TokenKey` optional. Fail-closed startup diagnostics name the command. `--reencrypt-provider-grants=daikin|ewelink [--dry-run]` lives in `ProviderGrantStore.cs`; `--rotate-configuration-keys` covers the grants.
- **DaikinLocal:** `DaikinLocalProfiles` (validation, rights, revisions, audit, import), `DaikinLocalEffective` precedence, and `DaikinLocalWorker` applying profiles without a restart. Settings card **Daikin локално (LAN)**, routes `GET/PUT /api/v1/configuration/properties/{id}/daikin-local`, `--import-provider=daikin-local`. `appsettings.json` no longer sets `DaikinLocal:Enabled`, so the shipped default does not act as the emergency switch.
- **Tests:** `ProviderGrantMySqlTests`, `DaikinLocalProfileMySqlTests` (with the HTTP route and the worker), `DaikinLocalSettings.test.tsx`. The full backend and frontend suites passed.
- **Docs:** [09-configuration-vault](../architecture/09-configuration-vault.md#oauth-grants-under-the-vault-key) (order on a live installation and rollback), [daikin-local](../integrations/daikin-local.md#configuration), the handoff, and the [result](../../prompt-results/0088-vault-grant-keys-and-daikin-local-settings-result.md).
