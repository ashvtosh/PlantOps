# Application behavior and assumptions

Machines, readings and operating limits are fictional assessment data, not validated pharmaceutical operating procedures.

## Roles and authentication

| Capability | Operator | Supervisor |
| --- | --- | --- |
| View machines, history, alerts and maintenance | Yes | Yes |
| Acknowledge an incident | Yes | Yes |
| Change simulation scenarios or generate readings | No | Yes |
| Create, start or complete maintenance | No | Yes |
| Close an eligible alert | No | Yes |

ASP.NET Core Identity supplies cookie authentication. API policies enforce roles independently of visible buttons. Unsafe requests require antiforgery tokens. Production cookies are Secure, HttpOnly and SameSite Strict. Login requests are rate-limited; five failed passwords can lock an account for five minutes. Failure responses do not disclose account existence or lockout details. Audit actors come from the authenticated server identity.

## Machine readings

Five seeded machines have temperature, pressure and speed limits. A background worker generates readings every five seconds. Supervisors can select Normal, HighTemperature, Stopped or Maintenance scenarios. Scenarios change simulated conditions, not physical equipment, and do not create maintenance work records by themselves.

Threshold boundaries are inclusive; only values outside the range are breaches. Operating-range checks are suppressed while stopped or under maintenance. Missing readings show NoData; readings older than 30 seconds show Stale. Refresh failures are not presented as healthy readings.

Simulated history defaults to 24-hour retention; readings referenced by alerts are preserved. Simulator/workflow coordination is in process and requires one active API instance. Multiple simulator instances would need distributed coordination.

## Alerts

Temperature, pressure and speed are evaluated separately. A SQL filtered unique index enforces one open incident per machine/metric. Acknowledged alerts remain open. Repeated breaches retain the same incident; a breach after closure can create a new one.

The original reading, timestamp, value, threshold and severity are retained. Current conditions are displayed separately. Severity is Critical when the deviation is at least 10% of the configured operating-range width; smaller deviations are Warning.

Both roles may acknowledge an alert. Repeated acknowledgement preserves the first committed actor/time. Returning a machine to normal does not automatically close its incident.

## Maintenance and closure

Work states are Open -> In progress -> Completed. Completing Open work without starting it is rejected. Starting work places the machine under maintenance; completing it does not automatically restart operation. Creator, starter, completer, timestamps and completion notes are saved. Linked work must belong to the same machine as its alert.

Supervisor closure requires acknowledgement, no incomplete work linked to the alert, a running machine with a fresh normal running reading, valid notes and the expected row version. A reading must be no more than 30 seconds old or five seconds ahead of server time. An acknowledged recovered incident can close without a work order when no linked work is pending.

SQL row versions detect stale mutations, which receive safe conflict responses. Closed incidents retain their original evidence and response history. New work cannot be linked to a closed incident.

## Webhook delivery

When sending is enabled, a new alert and its notification job/payload commit together. A separate dispatcher claims due jobs using database leases; expired leases can be recovered after interruption.

HTTP 2xx means receiver acceptance, not that a person read a message. Network errors, timeouts, throttling and server failures receive bounded retries. Other client errors and redirects are permanent failures. The default limit is five attempts; failed jobs remain as audit data, and sending failures do not erase alerts.

Delivery is at least once. A crash after receiver acceptance but before status persistence may repeat a POST. Stable event IDs and Idempotency-Key support receiver-side deduplication; exactly-once transport is not claimed. Repeated readings for an open incident do not enqueue another job.

Operational responses do not expose the destination URL or stored payload. HTTPS is required outside explicitly allowed Development loopback tests. Redirects and HTTP cookies are disabled.

## Persistence and API organization

EF Core migrations define machines, readings, alerts, maintenance, notification jobs and Identity tables. Foreign keys, SQL constraints and row versions protect relationships and concurrency. The runtime identity has data permissions rather than schema ownership; migrations run through explicit setup commands.

REST controllers expose `/api/machines`, `/api/dashboard`, `/api/simulation`, `/api/alerts`, `/api/maintenance` and `/api/auth`. Lists/history use bounded limits and filters. Operational reads require authentication; scenario changes, maintenance mutations and closure require Supervisor authorization.
