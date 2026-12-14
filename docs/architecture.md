# PlantOps architecture — four slides

## 1. System architecture

A React/TypeScript client calls the ASP.NET Core API through one origin. Identity cookies and CSRF protect mutations. EF Core persists users, machines, readings, alerts, maintenance and notification jobs in SQL Server. A simulator/background worker produces readings; threshold evaluation records alerts and outbox jobs in the same transaction. A separate dispatcher sends generic demo events to a private webhook receiver.

Local: Nginx frontend and API containers plus SQL and a one-shot initialization container. Azure: compiled React assets are served by the API on one Linux App Service; Azure SQL replaces the local database. A background worker is the assessment's permitted alternative to an Azure Function.

## 2. Incident and maintenance workflow

Supervisor chooses a mock scenario. The worker stores a reading; an out-of-range metric opens an incident if one is not already active. Both roles can acknowledge it. Supervisor creates maintenance, starts and completes work, and restores normal running conditions. Closure requires acknowledgement, completion of any linked work and a fresh normal reading, with an audit note. State changes are authorized at the API; concurrency conflicts return safely. Notification delivery retries independently through leased outbox jobs.

Rules and machine limits are fictional assessment assumptions. Equality at a threshold is valid. Operating-range checks are suppressed for stopped/maintenance machines. A normal reading does not automatically close the incident.

## 3. Azure security and operations

One B1 Linux app and Basic SQL database run in Central India. The app uses a system-assigned managed identity and a restricted SQL DML user. SQL admits the app's exact outbound IPs; setup access is temporary. HTTPS/TLS, disabled SCM basic authentication and persisted session keys support operation. The full App Service/SQL Bicep template compiles; its monitoring module was applied separately. Application Insights is enabled with approval; real telemetry ingestion is verified in the linked workspace.

## 4. Validation and tradeoffs

NUnit/Moq unit tests cover business rules and error behavior. HTTP/SQL integration tests use a dedicated temporary database and loopback receiver. Live Azure checks cover roles, persistence, incident workflow and restart recovery. The real Azure Monitor exporter has a local ingestion test. Hosted CI runs from the private Azure Repos repository and has passed build, tests, Docker images and packaging. Azure deployment remains opt-in.

This is a one-instance assessment demo with fictional data. Scaling the simulator needs distributed coordination; production would also require operational alerting, recovery testing and independently reviewed business/security requirements. AI assistance is disclosed in [ai-usage.md](ai-usage.md).

See [business rules](business-rules.md) for roles and incident/delivery behavior, and [local setup](local-setup.md) for reproduction.
