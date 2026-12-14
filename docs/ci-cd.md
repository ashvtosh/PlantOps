# Azure DevOps pipeline

`azure-pipelines.yml` runs from `main` in the private [PlantOps repository](https://dev.azure.com/ashutosh-plantops-1128/PlantOps/_git/PlantOps).

[Hosted run 20261128.2](https://dev.azure.com/ashutosh-plantops-1128/PlantOps/_build/results?buildId=2) passed on an Ubuntu agent at revision `81206e2b5d63fbed8a0f941a3d85ef236f62b473`: **77 unit tests, 44 integration tests, 0 failures**. .NET build, React lint/build, Bicep compilation, both Docker builds and ZIP/artifact publishing passed. TRX results were published. Later documentation-only commits do not change that tested application code.

The Ubuntu job installs .NET 10 and Node 26, builds the solution, runs NUnit unit tests and isolated SQL/HTTP/webhook integration tests, lints/builds React, compiles Bicep, builds both Docker images and publishes a combined API/UI ZIP plus infrastructure files and TRX results. `.ci/integration.sh` creates its own SQL container, random credentials and temporary test database; its EXIT cleanup removes only the resources it owns. It requires `CI=true` and a free local port 1433 on the disposable hosted agent.

The pipeline does not need a subscription for BuildTest. Hosted-agent parallelism/availability depends on the Azure DevOps account; free hosted access may need activation. Do not purchase capacity without approval.

## Setup and optional deployment

1. The private repository already contains the clean source. Clone it using your own authorized account; keep `.local`, `.env`, build output and credentials excluded.
2. The PlantOps YAML pipeline is connected. Run it under Pipelines with `deployDemo=false` (the default). Code changes on main trigger CI automatically; changes limited to README/docs do not consume another hosted run. The maintained Node installer is `UseNode@1`.
3. If deployment is wanted, create a workload identity federation Azure service connection with only the permissions needed for the existing web app (for example Website Contributor at that app scope). Do not commit credentials or subscription tokens.
4. Create environment `plantops-demo` and configure its approval/checks in Azure DevOps. YAML comments do not enforce approval; the environment settings do.
5. Review migrations separately, then explicitly enable `deployDemo` on main and supply the service connection name. Deployment updates the existing app ZIP and checks `/health/ready`. It does not create resources, grant SQL rights or migrate a schema.

The ZIP deploy command uses the Entra-authenticated config-zip route verified on this demo, with `--track-status true`. That CLI command is deprecated upstream; recheck compatibility before adopting this template as a long-term production pipeline. Rollback requires a retained known-good ZIP and a schema-compatible database. No automatic rollback or zero-downtime deployment is claimed.

`scripts/connect-hosted-ci.ps1` imports only the reviewed source ZIP into the expected empty private repository, creates the YAML pipeline if absent and queues BuildTest with deployment disabled. It uses a short-lived Entra token rather than a new PAT. It will not overwrite an existing populated branch. A queued run still needs successful completion and evidence review.

See [local setup](local-setup.md) to reproduce tests, and [Azure deployment](azure-deployment.md) for the deployed topology.
