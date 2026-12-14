# PlantOps

A manufacturing operations assessment application using React/TypeScript, ASP.NET Core 10, EF Core and SQL Server. It demonstrates simulated telemetry, threshold alerts, role-based incident response, audited maintenance and durable webhook notifications.

- [GitHub source repository](https://github.com/ashvtosh/PlantOps)
- [Original private Azure DevOps repository](https://dev.azure.com/ashutosh-plantops-1128/PlantOps/_git/PlantOps)
- [Previously successful hosted CI run](https://dev.azure.com/ashutosh-plantops-1128/PlantOps/_build/results?buildId=2)

The Azure trial demo is being retired to avoid ongoing hosting costs. Use the Docker quick start below for a complete local demonstration. The source includes Azure deployment definitions for future redeployment; GitHub stores the source and does not host the full application. Review credentials are supplied privately. Cloud and local accounts have separate passwords.

## Features

- Five simulated machines with saved temperature, pressure and speed history.
- Threshold alerts with original-reading preservation and duplicate-open-incident prevention.
- Operator/Supervisor authentication and server-enforced policies.
- Audited acknowledgement, maintenance states and controlled closure.
- Transactional webhook outbox, leased dispatch, bounded retries and delivery status.
- Local Docker images/Compose, Azure App Service/SQL with managed identity, and Application Insights.
- Bicep definitions and a passing Azure DevOps build/test/package pipeline.

All readings and operating rules are fictional assessment data. This is a single-instance demonstration, not a validated pharmaceutical production system.

## Quick start

Start Docker Desktop with Linux containers. From the project root in PowerShell:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\start-containers.ps1
```

Open http://127.0.0.1:8080. If occupied, add `-WebPort 8088` and use http://127.0.0.1:8088. Setup preserves data/passwords, applies migrations through a setup service and checks both role logins. The first run downloads/builds images.

Open generated `.local/demo-accounts.txt` privately for local credentials. Do not commit `.env`, `.local`, local appsettings or authentication caches. [Local setup](docs/local-setup.md) includes host development, notification configuration and data-preserving shutdown.

## Tests and verification

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\dotnet.ps1 test .\tests\PlantOps.Api.Tests --configuration Release --filter TestCategory=Unit --maxcpucount:1
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\test-authentication.ps1
```

Host development requires .NET 10 SDK, Node.js 26 (used in CI), npm and local SQL. Integration tests use a separate temporary database and loopback receiver, not the application database or external receiver.

Hosted CI passed **77 unit and 44 integration tests**, React lint/build, Bicep compilation, both Docker builds and artifact packaging. [Verification details](docs/ci-cd.md). Live browser, restart and telemetry ingestion checks also passed.

## Documentation

| Document | Purpose |
| --- | --- |
| [Architecture](docs/architecture.md) | Components, workflow, Azure topology and limitations |
| [Local setup](docs/local-setup.md) | Docker, development, credentials and tests |
| [Business rules](docs/business-rules.md) | Roles, thresholds, incident lifecycle and delivery semantics |
| [Azure deployment](docs/azure-deployment.md) | Hosting, identity, packaging and infrastructure scope |
| [CI/CD](docs/ci-cd.md) | Hosted evidence and optional deployment configuration |
| [Monitoring](docs/monitoring.md) | Health, telemetry privacy, queries and limits |
| [AI usage disclosure](docs/ai-usage.md) | Scope of OpenAI Codex assistance |

## Source layout

```text
backend/PlantOps.Api/        API, security, services and EF migrations
frontend/                   React/TypeScript interface
tests/PlantOps.Api.Tests/   NUnit unit and integration tests
tests/PlantOps.TestDatabase/ Isolated integration database setup/cleanup
tests/PlantOps.WebhookReceiver/ Test-only local receiver
infra/                      Bicep and example parameters
scripts/                    Setup, deployment and verification helpers
.ci/                        Linux CI and package helpers
docs/                       Technical documentation
compose.yaml                Local container topology
azure-pipelines.yml         Hosted CI and opt-in deployment
```

The full App Service/SQL template is compile-verified; only its monitoring module was deployed as Bicep. The running app was deployed separately. Automatic pipeline deployment defaults to disabled and has no configured Azure deployment service connection.

`python .ci/package_source.py` creates a source ZIP next to the project directory using an explicit allowlist, excluding private state and generated output. Reviewer access and recording/slides are supplied separately with the submission.
