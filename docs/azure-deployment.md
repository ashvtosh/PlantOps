# Azure deployment and infrastructure

## Topology and identity

One Linux B1 App Service in Central India serves the compiled React assets and ASP.NET Core API under one HTTPS origin. The app uses Azure SQL Basic and workspace-based Application Insights. Always On supports the background workers. Cookie protection keys persist at `/home/plantops/keys`, outside the deployment package.

The app's system-assigned identity maps to a restricted SQL DML user using its client/application ID. SQL connections validate TLS. Runtime is not a schema owner; explicit migration setup uses a short-lived administrator token. SQL rules permit exact app outbound IPs. Temporary exact-IP setup access/token files are removed afterward. Review coordination and network rules before changing scale/region.

Production sessions use Secure, HttpOnly and SameSite Strict cookies with antiforgery protection. The health probe uses `/health/ready`; resource Running status alone is not proof that database-backed requests are ready.

## Packages and deployment

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\package-azure.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\test-azure-package.ps1
```

Packaging publishes the API with React under `wwwroot` and produces a Linux-compatible ZIP excluding local secrets. The local package check needs local SQL and verifies assets, SPA routing, protected endpoints, readiness and both role logins using an owned temporary host.

`scripts/deploy-azure.ps1` is an operator-only path pinned to the existing demo subscription, resource names and tiers. It applies migrations/seeding with explicit administrator access, configures restricted runtime identity/settings and uploads a package. Review and adapt its targets before using another subscription; it is not a generic reviewer deployment command.

Cloud and local credentials differ. Operators obtain cloud values privately from `.local/azure/demo-accounts.txt`; generated credentials are intentionally absent from a clone. Reviewers use values supplied separately by the submitter. The hosted site needs no local API, frontend or Docker process.

## Bicep scope

`infra/main.bicep` defines hosting, .NET 10, managed identity, Entra-only SQL, exact-IP rules, HTTPS/TLS, disabled FTP/SCM basic authentication and readiness checks. Use `infra/parameters.example.json` as the basis for ignored private parameters.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\azure.ps1 bicep build --file infra/main.bicep --outfile .local/infra-main.json
```

The complete main template has compile verification, but was not applied to the running App Service/SQL setup. The monitoring module was applied separately and cloud ingestion verified. Inspect an incremental-mode what-if and costs before future provisioning.

The template replaces app settings. Preserve the current private webhook endpoint and enabled monitoring configuration when targeting the existing app. Empty `webhookEndpoint` disables sending. Provisioning alone does not migrate schema, seed data, grant the SQL runtime user or publish binaries.

## Verification and operation

Live checks covered HTTPS/readiness, assets, secure sessions, roles/CSRF, advancing readings, incident response and receiver acceptance. An app restart preserved an existing session and saved workflow. Desktop browser checks covered Operator acknowledgement and Supervisor maintenance/closure. Cloud telemetry ingestion was verified separately. Private operational proof files are excluded from source.

Provisioned hosting/database resources remain billable while idle. Closing a laptop or stopping only the web app does not remove those charges. Telemetry ingestion follows Azure Monitor pricing/allowances; sampling and a daily safeguard are not hard budget limits. See [monitoring](monitoring.md).

Automatic pipeline deployment remains disabled and has no configured Azure service connection. Hosted CI does not provision resources, grant SQL rights or apply migrations. See [CI/CD](ci-cd.md).
