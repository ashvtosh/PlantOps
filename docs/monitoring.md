# Observability

The API has structured application logs, `/health` and SQL readiness at `/health/ready`. It also implements Application Insights instrumentation using Microsoft's Azure Monitor OpenTelemetry distribution. Monitoring is opt-in: committed `Monitoring:Enabled` is false. When disabled no Azure Monitor exporters are registered, even if an ambient connection string is present.

When enabled, provide `APPLICATIONINSIGHTS_CONNECTION_STRING` through private platform settings. Startup rejects a missing connection string or invalid sampling ratio. Trace sampling defaults to 10%; Live Metrics and disk offline storage are disabled. Telemetry delivery is best effort; an exporter outage can lose samples. Health request traces are filtered. Metrics and logs have their own SDK export behavior; trace sampling is not a cost cap.

Request spans retain route templates and status rather than raw URLs/query strings. Automatic outbound HTTP spans are filtered because webhook destinations are secret. Webhook dispatch instead emits a generic `alert.notification.send` span and `plantops.notification.attempts` counter with a fixed outcome and status. SQL text, user identifiers, IP addresses and request/response header attributes are removed from spans. Do not add credentials, telemetry payloads or sensitive plant data to logs. These controls reduce exposure; they are not a compliance certification.

## Verification without Azure charges

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\test-monitoring.ps1
```

The test uses the real Azure Monitor exporter, a dummy instrumentation key and a loopback ingestion receiver. It verifies request telemetry arrives and that a private query canary is absent from the exported payload. The private proof is `.local/monitoring-test/export-proof.json`. This test passed locally; it does not prove ingestion into the real Azure service. Four NUnit unit tests also cover opt-in behavior and redaction.

The Central India workspace-based Application Insights deployment is enabled with 10% trace sampling. Real requests, dependencies, logs and metrics were verified in Log Analytics. Workspace retention is 30 days with a 1 GB daily safeguard. No availability tests or paid alert rules were provisioned.

Use `scripts/test-cloud-monitoring.ps1` for a real cloud check. It sends a small anonymous request batch and queries request counts with the signed-in owner identity; no application passwords are sent by this probe. Allow ingestion time before interpreting an empty result as failure.

## Queries after cloud enablement

In the linked Log Analytics workspace, review the schema before using these examples:

```kusto
AppRequests
| where TimeGenerated > ago(1h)
| summarize Requests=count(), Failures=countif(Success == false) by bin(TimeGenerated, 5m)
```

```kusto
AppDependencies
| where TimeGenerated > ago(1h)
| where Name == "alert.notification.send"
| project TimeGenerated, Name, Success, ResultCode
```

Alerts on failure rate/availability are future operational configuration, not currently provisioned Azure alert rules. Review sampling and data retention before interpreting counts as totals.

The shared first 5 GB/month free allowance may cover this small demo; usage beyond it is billable. Daily caps can overrun; closing the laptop does not disable cloud telemetry. Sources: https://azure.microsoft.com/en-us/pricing/details/monitor/ and https://learn.microsoft.com/en-us/azure/azure-monitor/logs/daily-cap .
