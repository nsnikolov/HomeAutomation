# eWeLink: експорти на дневната консумация

Ръчни експорти от приложението eWeLink (Statistics → Export), дневни kWh с два знака след запетаята.

| Файл | Реле (PSF-X67, Стъргел) | Период с данни |
|---|---|---|
| 2026-12-31-inverter-in.xlsx | Inverter In | 23.09–31.12.2026 |
| 2026-12-31-inverter-out.xlsx | Inverter out | 23.09–31.12.2026 |
| 2026-12-31-boiler.xlsx | Boiler | 23.09–31.12.2026 |
| 2026-12-31-cooker.xlsx | Cooker | 23.09–31.12.2026 |

Бележки:
- Експортът е направен на 31.12.2026 около 17:40 ч., затова 31.12 е непълен ден.
- Приложението показва само последните 100 дни, които пази релето (днес и 99 дни назад). Дните преди 23.09 са 0,00, защото са извън този буфер, а не защото не е имало консумация.
- Колоната `cost` идва от тарифата в приложението и не се използва.
- Heatpump няма експорт: релето е повредено и демонтирано, а историята му се пази само в самото реле.
- Тези файлове са измерени стойности на доставчика. При импорт в HomeAutomation да се пазят отделно от оценките от мощността.

## Импорт в архива на измерените дни (prompt 0094)

Командата `--import-ewelink-export` записва дните в `device_energy_measured_days` със source `export`. Тя взима само дните от exported-on − 99 до exported-on − 1 (тук 23.09–30.12.2026; 31.12 е непълен), вмъква само липсващите дни и никога не заменя стойност, дошла от самото реле (`device`). Повторното пускане е безопасно. Нужна е миграция 032.

### 1. Device id на релетата

От страницата **Устройства** (номерът `#id` в реда на устройството) или със SELECT в базата:

```sql
SELECT d.id, COALESCE(d.display_name, d.name) AS name, d.model, d.property_id
FROM devices d
WHERE d.inventory_key LIKE 'ewelink:%' AND d.retired_at_utc IS NULL
ORDER BY d.id;
```

На NAS-а:

```sh
sudo docker exec homeautomation-db bash -c 'mysql --defaults-extra-file=<(printf "[client]\nuser=root\npassword=%s\n" "$MYSQL_ROOT_PASSWORD") -e "SELECT d.id, COALESCE(d.display_name, d.name) AS name, d.model FROM devices d WHERE d.inventory_key LIKE '"'"'ewelink:%'"'"' AND d.retired_at_utc IS NULL ORDER BY d.id" "$MYSQL_DATABASE"'
```

### 2. Команди

Замени `<id …>` с номерата от стъпка 1. Първо с `--dry-run` (показва колко дни ще се вмъкнат и сумата им, нищо не записва), после без него.

Локално (от корена на репото, срещу базата от настройките):

```powershell
dotnet run --project src/backend/HomeAutomation.Api -- --import-ewelink-export=data/ewelink-exports/2026-12-31-inverter-in.xlsx --device=<id Inverter In> --exported-on=2026-12-31 --dry-run
dotnet run --project src/backend/HomeAutomation.Api -- --import-ewelink-export=data/ewelink-exports/2026-12-31-inverter-out.xlsx --device=<id Inverter out> --exported-on=2026-12-31 --dry-run
dotnet run --project src/backend/HomeAutomation.Api -- --import-ewelink-export=data/ewelink-exports/2026-12-31-boiler.xlsx --device=<id Boiler> --exported-on=2026-12-31 --dry-run
dotnet run --project src/backend/HomeAutomation.Api -- --import-ewelink-export=data/ewelink-exports/2026-12-31-cooker.xlsx --device=<id Cooker> --exported-on=2026-12-31 --dry-run
```

На NAS-а (след deploy с миграция 032): копирай четирите файла в `${HA_BASE}/imports/` (например `/volume1/docker/homeautomation/imports/`) и от папката на проекта пусни командата в еднократен контейнер на `app` (без портове, без фоновите услуги):

```sh
cd /volume1/docker/homeautomation
sudo docker compose run --rm --no-deps -v "$PWD/imports:/imports:ro" app --import-ewelink-export=/imports/2026-12-31-inverter-in.xlsx --device=<id Inverter In> --exported-on=2026-12-31 --dry-run
sudo docker compose run --rm --no-deps -v "$PWD/imports:/imports:ro" app --import-ewelink-export=/imports/2026-12-31-inverter-out.xlsx --device=<id Inverter out> --exported-on=2026-12-31 --dry-run
sudo docker compose run --rm --no-deps -v "$PWD/imports:/imports:ro" app --import-ewelink-export=/imports/2026-12-31-boiler.xlsx --device=<id Boiler> --exported-on=2026-12-31 --dry-run
sudo docker compose run --rm --no-deps -v "$PWD/imports:/imports:ro" app --import-ewelink-export=/imports/2026-12-31-cooker.xlsx --device=<id Cooker> --exported-on=2026-12-31 --dry-run
```

Очаквано за Inverter In при празна таблица: 99 дни в прозореца 2026-09-23…2026-12-30, 1079.74 kWh. Ако архивът вече е прибрал данните от релето, тези дни се броят като „already stored“ и не се променят.
