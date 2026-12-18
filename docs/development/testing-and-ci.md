# Tests and continuous integration

GitHub Actions runs [.github/workflows/ci.yml](../../.github/workflows/ci.yml) on every push and pull request, on every branch. The workflow has no secrets and no deploy step, and it never reaches the NAS or a real provider. A deploy to the NAS is still a manual run of `deploy/synology/deploy.ps1`.

| Job | Steps |
| --- | --- |
| `backend` | Restore, Release build, a throwaway `mysql:8.4` container in the runner, [tests/mysql-fixtures.sh](../../tests/mysql-fixtures.sh), and `dotnet test`. Every opt-in MySQL test runs. On failure, the `.trx` files are uploaded as `backend-test-results`. |
| `frontend` | `npm ci`, `npm run lint`, `npm run typecheck`, `npm test` (Vitest), and `npm run build`. |

NuGet packages are cached by `actions/cache`, keyed by the project files. npm downloads are cached by `actions/setup-node`.

## See the results in GitHub

- **Commits:** a green check, red cross or yellow dot appears next to a pushed commit on the repository page and in the commit list. Select it to see the jobs.
- **Actions tab:** **Actions → CI** lists every run. Open a run, then a job, to read each step's log. **Re-run jobs** repeats a failed run.
- **Pull requests:** the checks are listed at the bottom of the conversation tab.
- **Artifacts:** a failed run lists its uploaded files under **Artifacts** at the bottom of the run summary. They are kept for 14 days.

## Run the same checks locally

Backend, from the repository root:

```powershell
dotnet build HomeAutomation.slnx -c Release
dotnet test HomeAutomation.slnx -c Release --no-build
```

Without the `HOMEAUTOMATION_*_TEST_MYSQL` variables, the MySQL tests are skipped. To run them, use a throwaway MySQL server that listens on loopback on a port other than 3306, never the development or NAS database. The script drops and recreates every `homeautomation_*_test` schema and its fixture accounts. Run it from Git Bash after a Release build. Rerun it before each test run, because the tests leave their schemas changed.

```bash
FIXTURE_MYSQL_PORT=3307 FIXTURE_MYSQL_ROOT_PASSWORD=<throwaway> tests/mysql-fixtures.sh > fixture.env
set -a; . ./fixture.env; set +a
dotnet test HomeAutomation.slnx -c Release --no-build
```

The runtime fixture accounts are `'<name>'@'127.0.0.1'`, so the tests must connect from the server's own loopback address:

- **Windows:** a separate `mysqld --no-defaults --initialize-insecure` data directory on, for example, port 3399.
- **Docker:** the tests must run in a container that shares the MySQL container's network (`docker run --network container:<mysql>`). A port published to Windows makes the client the Docker bridge address.

`MYSQL_CLIENT` can name a different client, for example a wrapper around `docker exec -i <mysql> mysql`.

Frontend, from `src/frontend/home-automation-web`. On Windows, run it from a working directory spelled with an upper-case `C:\`, or Vitest fails to find its suites.

```powershell
npm.cmd ci
npm.cmd run lint
npm.cmd run typecheck
npm.cmd test
npm.cmd run build
```

`npm run lint` is a dependency-free script ([scripts/lint.mjs](../../src/frontend/home-automation-web/scripts/lint.mjs)). It flags focused tests (`.only`), `debugger`, `console.log`, `@ts-ignore`/`@ts-nocheck` and merge-conflict markers. ESLint was not added because the project takes no new dependencies for this. `npm run typecheck` is `tsc --noEmit`, the same check that `npm run build` runs first.

The deploy-script checks (`tests/synology-deploy.tests.ps1`) and the startup diagnostics checks (`tests/startup-diagnostics.tests.ps1`) need Windows PowerShell 5.1, so they are run locally, not in CI:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tests/synology-deploy.tests.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File tests/startup-diagnostics.tests.ps1
```
