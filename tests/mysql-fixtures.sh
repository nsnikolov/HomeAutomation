#!/usr/bin/env bash
# Prepares the disposable MySQL fixtures of the opt-in backend tests (HOMEAUTOMATION_*_TEST_MYSQL) on a throwaway server
# and writes the environment variables they read.
#
# Never point this at a real database: it DROPS and recreates every homeautomation_*_test schema and the fixture accounts.
# The server must listen on loopback and not on port 3306 (the configuration and provider fixtures refuse 3306).
#
#   FIXTURE_MYSQL_PORT=3307 FIXTURE_MYSQL_ROOT_PASSWORD=fixture-root tests/mysql-fixtures.sh > fixture.env
#   set -a; . ./fixture.env; set +a; dotnet test HomeAutomation.slnx -c Release --no-build
#
# In GitHub Actions the variables are appended to $GITHUB_ENV instead. Needs the mysql client and a Release build of the API
# (the pre-migrated schemas use the API's own --migrate runner, so the ledger and checksums are the real ones).
set -euo pipefail

host=127.0.0.1
port=${FIXTURE_MYSQL_PORT:?Set FIXTURE_MYSQL_PORT (not 3306).}
root_password=${FIXTURE_MYSQL_ROOT_PASSWORD:?Set FIXTURE_MYSQL_ROOT_PASSWORD for the throwaway server.}
mysql_client=${MYSQL_CLIENT:-mysql}
runtime_password=fixture-runtime
repo=$(cd "$(dirname "$0")/.." && pwd)
[ "$port" != 3306 ] || { echo 'Refusing port 3306: use a throwaway server on another port.' >&2; exit 2; }

sql() { MYSQL_PWD="$root_password" "$mysql_client" --protocol=TCP -h "$host" -P "$port" -u root --batch --silent "$@"; }

# Schemas the tests migrate themselves (empty) and those they expect already migrated.
empty_schemas="alerts automation configuration dashboard_save dashboard_sources dashboard device_energy device_settings
  energy_report grants history ownership provider push cleanup"
migrated_schemas="daikin_local daikin_local_profiles heatpump_energy ewelink ewelink_relay tuya logical"

statements=""
for name in $empty_schemas $migrated_schemas; do
  statements+="DROP DATABASE IF EXISTS homeautomation_${name}_test; CREATE DATABASE homeautomation_${name}_test CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci;"
done
# DML-only runtime accounts, like the production runtime account; the tests grant or revoke anything more themselves (to the
# account they connected as). '127.0.0.1': MySQL on Linux matches a TCP loopback client to that, not to 'localhost'.
for entry in logical_runtime:logical:127.0.0.1 dashboard_save_runtime:dashboard_save:127.0.0.1 \
    provider_runtime:provider:127.0.0.1 configuration_runtime:configuration:127.0.0.1; do
  IFS=: read -r user schema account_host <<<"$entry"
  account="'$user'@'$account_host'"
  statements+="DROP USER IF EXISTS '$user'@'localhost'; DROP USER IF EXISTS $account; CREATE USER $account IDENTIFIED BY '$runtime_password';"
  statements+="GRANT SELECT, INSERT, UPDATE ON \`homeautomation_${schema}_test\`.* TO $account;"
done
sql -e "$statements"

for name in $migrated_schemas; do
  Database__Host=$host Database__Port=$port Database__Name="homeautomation_${name}_test" Database__User=root \
    Database__Password="$root_password" Database__SslMode=None DOTNET_ENVIRONMENT=Production ASPNETCORE_ENVIRONMENT=Production \
    dotnet run --project "$repo/src/backend/HomeAutomation.Api" -c Release --no-build --no-launch-profile -- --migrate >/dev/null
  sql -e "SELECT COUNT(*) FROM homeautomation_${name}_test.schema_migrations" >/dev/null
done
# The production runtime grants on two tables (README: dashboard saves and room deletion); the tables exist only after migrating.
sql -e "GRANT DELETE ON homeautomation_logical_test.dashboard_groups TO 'logical_runtime'@'127.0.0.1';
  GRANT DELETE ON homeautomation_logical_test.rooms TO 'logical_runtime'@'127.0.0.1';"

connection() { printf 'Server=%s;Port=%s;Database=homeautomation_%s_test;User=%s;Password=%s;SslMode=None;AllowPublicKeyRetrieval=True' \
  "$host" "$port" "$1" "$2" "$3"; }
# $GITHUB_ENV takes NAME=value literally; a file for the shell needs the value quoted (it contains semicolons).
if [ -n "${GITHUB_ENV:-}" ]; then output=$GITHUB_ENV; quote=''; else output=/dev/stdout; quote="'"; fi
{
  for pair in ALERTS:alerts AUTOMATION:automation CONFIGURATION:configuration DAIKIN_LOCAL_PROFILES:daikin_local_profiles \
      DAIKIN_LOCAL:daikin_local DASHBOARD_SAVE:dashboard_save DASHBOARD_SOURCES:dashboard_sources DASHBOARD:dashboard \
      DEVICE_ENERGY:device_energy DEVICE_SETTINGS:device_settings ENERGY_REPORT:energy_report EWELINK_RELAY:ewelink_relay \
      EWELINK:ewelink GRANTS:grants HEATPUMP_ENERGY:heatpump_energy HISTORY:history LOGICAL:logical OWNERSHIP:ownership \
      PROVIDER:provider PUSH:push TUYA:tuya; do
    printf 'HOMEAUTOMATION_%s_TEST_MYSQL=%s%s%s\n' "${pair%%:*}" "$quote" "$(connection "${pair#*:}" root "$root_password")" "$quote"
  done
  for pair in LOGICAL:logical_runtime:logical DASHBOARD_SAVE:dashboard_save_runtime:dashboard_save \
      PROVIDER:provider_runtime:provider CONFIGURATION:configuration_runtime:configuration; do
    IFS=: read -r variable user schema <<<"$pair"
    printf 'HOMEAUTOMATION_%s_TEST_RUNTIME=%s%s%s\n' "$variable" "$quote" "$(connection "$schema" "$user" "$runtime_password")" "$quote"
  done
} >> "$output"
echo "MySQL fixtures ready on $host:$port." >&2
