# Local setup

## Docker Compose

Start Docker Desktop with Linux containers. From the project root in PowerShell:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\start-containers.ps1
```

Open http://127.0.0.1:8080. If occupied, add `-WebPort 8088` and open http://127.0.0.1:8088. Reuse the option on subsequent starts.

The script generates missing secrets, preserves existing data/passwords, validates Compose, builds the API/frontend images and starts SQL Server. A one-shot setup service applies migrations and seeds role accounts and five simulated machines. The API waits for setup and the frontend waits for readiness. The script checks both role logins through the proxy. An exited setup container is expected.

Copy local credentials privately from `.local/demo-accounts.txt`; do not copy escaped JSON password values. Cloud passwords are separate. Generated `.env`, `.local` settings and credentials are not included in source.

Nginx proxies API requests under the frontend origin. API/frontend images run as non-root users. SQL data and cookie protection keys use persistent named volumes; physical storage follows Docker Desktop settings. Do not run a host API and container API against the same database concurrently, because both start background workers.

After source changes, rerun startup to rebuild. Inspect or stop workers without deleting data:

```powershell
docker compose --env-file .local/compose.env ps -a
docker compose --env-file .local/compose.env stop frontend api
```

Do not use `down --volumes` unless deliberately erasing database data and session keys. Keep logs and resolved Compose configuration private because they can contain credentials.

## Host development

Requirements: .NET 10 SDK, Node.js 26 (used in CI), npm and local SQL Server. A runtime alone cannot build the solution. The PowerShell SDK wrapper discovers an existing supported SDK installation.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\setup-database.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\initialize-persistence.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\dotnet.ps1 run --project .\backend\PlantOps.Api --launch-profile http
```

The explicit initializer applies migrations/seeding with administrator access and creates a restricted runtime login. Application startup does not automatically apply migrations.

In a separate terminal:

```powershell
cd frontend
npm ci
npm run dev
```

Open http://127.0.0.1:5173. Vite proxies API/health requests to port 5080. Use one hostname consistently: localhost and 127.0.0.1 cookies are separate.

## Notifications

Committed settings disable sending. Configure a private HTTPS receiver with `Notifications__Enabled=true` and `Notifications__Endpoint`. `scripts/configure-test-webhook.ps1` supports an existing private test receiver; its private configuration is not part of a clone. Development-only loopback HTTP requires explicit enablement. Free receivers can expire or reach request limits. Alerts raised while sending is disabled are not backfilled.

## Tests

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\dotnet.ps1 test .\tests\PlantOps.Api.Tests --configuration Release --filter TestCategory=Unit --maxcpucount:1
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\test-authentication.ps1
```

Unit tests do not require a running API. Integration tests require local SQL and use a uniquely named temporary database plus owned API/loopback receiver. Cleanup targets only their test resources, not the application database or external receiver. See [CI verification](ci-cd.md).
