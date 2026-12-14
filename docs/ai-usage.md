# AI usage disclosure

OpenAI Codex provided substantial assistance with this assessment, including application implementation, test development, debugging, deployment tooling, CI/CD configuration and documentation.

AI-assisted work includes React screens, ASP.NET Core services/controllers, EF Core persistence and migrations, authentication/role policies, simulation and incident workflows, webhook delivery, automated tests, Docker files, Bicep and Azure Pipelines YAML. Official ASP.NET Core and Vite React/TypeScript templates were used as starting points.

Verification included local builds/tests, isolated SQL/HTTP/webhook integration checks, Azure deployment and restart checks, authenticated browser workflows, real telemetry ingestion and successful hosted CI. The hosted suite reports 77 unit tests and 44 integration tests. These checks are evidence of the tested behavior, not a claim of production readiness or independently authored code.

Credentials and private runtime configuration are excluded from source. Fictional business rules, single-instance coordination and operational limitations are documented in [business-rules.md](business-rules.md) and [architecture.md](architecture.md).
