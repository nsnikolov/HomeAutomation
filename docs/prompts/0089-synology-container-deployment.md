# Пакетиране за Synology DS225+ (Container Manager), достъп през VPN, пренасяне на базата и ключовете

Date: 2026-12-12

## Original prompt

Задача: подготви приложението за постоянна работа на Synology DS225+ в Container Manager и опиши пренасянето на сегашната база и външните ключове от Windows. Изпълнява се след промпт 0088 (токените на Daikin и eWeLink под ключа на хранилището, DaikinLocal в базата). Ако 0088 още не е в кода, спри и го кажи. Тази задача само подготвя файлове, скриптове и документация. НЕ се свързвай с NAS-а, НЕ пипай живата база и НЕ спирай работещия backend.

КОНТЕКСТ
- NAS: Synology DS225+ (Intel Celeron J4125, linux/amd64), DSM 7 с Container Manager (Projects от compose файл). Намира се в София. Достъп само през VPN (Tailscale пакет на DSM или VPN Server на DSM), без отворени портове към интернет.
- VPN до Стъргел още няма. Локалният Daikin адаптер (0086) остава изключен на NAS-а чрез аварийното изключване от 0088 (`DaikinLocal__Enabled=false`), въпреки че профилът му идва с базата. Подсказка за документацията: ако мрежата в София също е 192.168.0.0/24, ще има конфликт с мрежата в Стъргел при бъдещ VPN. Само го опиши, не го решавай.
- Сегашното: `compose.yaml` и `docker/Dockerfile` са за локална проба (build на място, симулаторът включен по подразбиране, портове само на loopback, bootstrap на потребител).
- След 0088 външната конфигурация на NAS-а е само:
  - `Database:*`
  - `ConfigurationVault:KeyDirectory`, `ConfigurationVault:ActiveKeyId` (+ файлът с ключа), `ConfigurationVault:Providers:{tuya,growatt,ewelink,daikin}:Source` (= Vault) и `ConfigurationVault:Providers:growatt:PropertyId`
  - `DaikinLocal__Enabled=false` (аварийно изключване)
  - Legacy настройките на Tuya/Growatt/Ewelink/Daikin и `DaikinLocal:*` от User Secrets на Windows не се пренасят. Провери, че при `Source=Vault` и конвертирани токени никоя от тях не се изисква.
- `Daikin:TokenKey` и Data Protection key ring-ът от Windows (DPAPI, непреносим) не трябват, ако прекриптирането от 0088 е минало (0 стари записи). Добави в процедурата проверка за това преди експорта (dry-run на командата от 0088 отчита 0). На NAS-а се създава нов празен key ring само за сесии: единствената последица е нов вход. Ако все пак има стари записи, процедурата спира: първо се довършва 0088. Не отслабвай fail-closed поведението.
- Forwarded headers се приемат само за dev адреса от loopback (`Program.cs` ред ~472). Зад reverse proxy (DSM reverse proxy или `tailscale serve`) схемата трябва да идва от доверения proxy.

ИЗИСКВАНИЯ

1. Compose за Synology (`deploy/synology/`)
- `compose.synology.yaml` с готов образ `homeautomation:${HA_VERSION}`, без `build`. Услуги: `db` (mysql:8.4), `migrate` (еднократно `--migrate`, без bootstrap по подразбиране, защото потребителите идват с пренесената база) и `app`.
- Bind mount-ове под `${HA_BASE:-/volume1/docker/homeautomation}`: `mysql/` (данни), `dataprotection/` (rw), `vault-keys/` (ro), `backups/`. Опиши нужните UID/GID и права (потребителят `app` в образа на aspnet, `mysql` в образа на MySQL) и команди за DSM.
- `TZ=Europe/Sofia`, симулаторът изключен, `DaikinLocal__Enabled=false`, health check-ове, `restart: unless-stopped`.
- Портът на app е на конфигурируем адрес на хоста (по подразбиране `127.0.0.1`, за reverse proxy на същия хост). MySQL никога не се публикува извън хоста.
- `.env.synology.example` само с имена и празни стойности: `Database__*`, `ConfigurationVault__*` (KeyDirectory = пътят в контейнера), `DataProtection__KeyDirectory`, `DaikinLocal__Enabled=false`, `HA_VERSION`, `HA_BASE`, адрес и порт на app, настройките за reverse proxy. Без тайни в репото. Добави нужните `.gitignore` правила.

2. Reverse proxy в backend-а
- Нови настройки, например `ReverseProxy:Enabled` (default false), `ReverseProxy:KnownProxies` / `KnownNetworks` (IP / CIDR) и при нужда `ReverseProxy:PublicOrigin`. Когато са включени, `X-Forwarded-Proto` (и `X-Forwarded-For`, ако е нужно) се приемат само от тези адреси. Сегашното dev поведение за `ha-dev.britishlab.org` остава непроменено.
- OAuth callback-ите (Daikin, eWeLink) и cookies (`Secure`) трябва да работят коректно зад proxy. Провери откъде идват redirect URI-тата при vault профилите и опиши поддържания начин да се сменят за новия HTTPS адрес (Settings или re-import с `--replace-revision`).
- Тестове: доверен proxy → схемата се приема; недоверен → игнорира се; изключено → поведението е като досега.

3. Build и export на образа (Windows)
- `deploy/synology/build-image.ps1`: `docker build --platform linux/amd64` от `docker/Dockerfile`, таг с версия (git short hash) и `docker save` + gzip в gitignored папка (напр. `artifacts/synology/`). Ясна грешка, ако няма Docker. Опиши зареждането в Container Manager (Image → Add → From file) и алтернатива по SSH (`docker load`).

4. Пренасяне на базата и ключовете (само скриптове и документация, НЕ ги изпълнявай)
- `deploy/synology/export-database.ps1`: `mysqldump --single-transaction --routines --triggers --set-gtid-purged=OFF` на схемата от `Database:Name` с акаунт за миграции. Паролата се въвежда скрито, не в историята. Изходът е в gitignored папка, със SHA-256.
- Процедура за restore в контейнера ПРЕДИ първия старт на app. После `migrate`, който трябва да е no-op за приложените миграции. Проверка на `schema_migrations` и checksum-ите. Ако името на схемата се различава, опиши как.
- Чеклист за ключовете: потвърждение, че няма стари записи (0088), копиране на vault ключа в `vault-keys/` с ограничени права, нов празен Data Protection key ring.
- Rollback: спиране на NAS-а и пускане на Windows backend-а. Опиши риска от разминаване на базите (освежени OAuth токени).

5. Скрипт за деплой с автоматично връщане назад (`deploy/synology/deploy.ps1`)
- Прави винаги едно и също: build на образа с таг от git (използва `build-image.ps1`) → копиране на NAS-а (`scp`) → `docker load` → смяна на `HA_VERSION` в `.env` на NAS-а → `docker compose up -d` (`migrate`, после `app`) → проверка на `/health/ready` с timeout.
- Ако проверката не мине или `migrate` се провали: автоматично връщане към предишния таг (пази се в `.env` / отделен файл на NAS-а) и ясна грешка. Миграциите не се връщат автоматично: при провалена миграция скриптът спира app и казва кой backup да се ползва. Преди всяко пускане на `migrate` прави backup на базата чрез `backup-mysql.sh` на NAS-а.
- Параметри: адрес на NAS-а, SSH потребител, път до ключа (по подразбиране `~/.ssh/synology_deploy`), `HA_BASE`. Без пароли в скрипта и в аргументите. Ползва ssh-agent, ако ключът е с парола.
- `-DryRun` показва стъпките без да ги изпълнява. Стари образи на NAS-а: пазят се последните 3 тага, по-старите се трият.
- Документирай SSH настройката: ключът се създава на Windows (`ssh-keygen -t ed25519`), публичната част отива в `authorized_keys` на отделен DSM потребител за деплой; включване на SSH и на user home в DSM; правата, които DSM изисква (home ≤ 755, `.ssh` 700, `authorized_keys` 600); как този потребител получава достъп до Docker (опиши вариантите и рисковете им, напр. `sudo` с ограничение или група за `docker.sock`, и какво се губи при обновяване на DSM). Препоръчай вариант.
- Тест: синтактична проверка и `-DryRun` срещу измислен адрес без мрежа (без реална връзка).

6. Резервни копия
- `deploy/synology/backup-mysql.sh` за DSM Task Scheduler: `docker exec` + `mysqldump` → gzip в `backups/` със срок на пазене (по подразбиране 14 дни). Без пароли в командния ред на процеса, ако може (напр. option file в контейнера).
- В документацията: Hyper Backup на `${HA_BASE}` и отделно, криптирано копие на vault ключовете.

7. Документация `docs/deployment/synology.md`
- Първото пренасяне (еднократно, стъпка по стъпка) и рутинните обновявания с `deploy.ps1` като отделни раздели.
- Стъпка по стъпка за първото: SSH ключ и потребител → папки и права → зареждане на образа → `.env` → restore на базата → Project в Container Manager → старт → проверка (health, startup event 6100 за всяка интеграция, страниците).
- Достъп през VPN: Tailscale пакет (+ `tailscale serve` за HTTPS) или reverse proxy в DSM със сертификат. Плюсове и минуси, кратко.
- Смяна на redirect URI в Daikin и eWeLink.
- Превключване: първо спиране на Windows backend-а. Никога две инстанции едновременно, защото делят токени и лимити (ONECTA 200 заявки на ден).
- По-късно, при VPN до Стъргел: включване на DaikinLocal и бележката за подмрежите.
- Връзка от README и AI_HANDOFF.

ТЕСТОВЕ
- Unit тестове за reverse proxy настройките.
- `docker compose -f deploy/synology/compose.synology.yaml config` с примерен `.env`, ако има Docker. Иначе го отбележи.
- Синтактична проверка на PowerShell скриптовете (parser) и на shell скрипта (`sh -n`).
- Всички съществуващи тестове, lint, type-check и build (backend и frontend), плюс build на образа, ако има Docker.

ОГРАНИЧЕНИЯ И COMMIT
- Без връзка с NAS-а (и без реално пускане на `deploy.ps1`), без промени по живата база, без изпълнение на експорта, без спиране на работещия backend, без push.
- Без тайни в репото, в примерите и в резюмето.
- Без миграции, освен ако се окажат неизбежни. Тогава нова номерирана миграция и командата в резюмето.
- Добави ред за този промпт в `docs/prompts/README.md` и запиши резултата в `prompt-results/` по правилото от CLAUDE.md.
- Накрая: точните стъпки за мен в ред (какво пускам на Windows, какво копирам на NAS-а, какво правя в Container Manager), какво става с входа, как се връщам назад, променените файлове и hash-а на commit-а.

Ако тестовете минат, направи commit.

## Execution summary

2026-12-12, Claude Code. Files, scripts, the backend reverse proxy option, tests and documentation are prepared. Nothing touched the NAS, the live database or the running backend; no migration and no push.

- **Reverse proxy:** `ReverseProxySettings` in the API (`ReverseProxy:Enabled` default false, `KnownProxies`, `KnownNetworks`, optional `PublicOrigin`), applied in `Program.cs` before the rest of the pipeline; the Development rule for `ha-dev.britishlab.org` is unchanged. Tests: `ReverseProxyTests` (15).
- **Synology files:** `deploy/synology/` with `compose.synology.yaml`, `.env.synology.example`, `mysql-init/01-accounts.sh`, `build-image.ps1`, `export-database.ps1`, `deploy.ps1` and `backup-mysql.sh`; `.gitignore` ignores `artifacts/` and keeps the example.
- **Docs:** [Synology deployment](../deployment/synology.md), links from the README, the security guide and the handoff, and the [result](../../prompt-results/0089-synology-container-deployment-result.md).
- **Not verified:** Docker is not installed here, so the image build and `docker compose config` did not run.
