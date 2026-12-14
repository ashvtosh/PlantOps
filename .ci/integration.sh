#!/usr/bin/env bash
# Ephemeral Linux CI SQL and local receiver; never use the deployed application's database.
set -euo pipefail
[ "${CI:-}" = "true" ] || { echo 'This script is for an isolated CI agent.' >&2; exit 1; }
cd -- "$(dirname "$0")/.."
root="$PWD"
mkdir -p .local/ci-db .local/test-results
export PLANTOPS_SQL_SA_PASSWORD="Aa1!$(openssl rand -base64 24)"
export PLANTOPS_SQL_APP_PASSWORD="Aa1!$(openssl rand -base64 24)"
export PLANTOPS_OPERATOR_PASSWORD="Aa1!$(openssl rand -base64 24)"
export PLANTOPS_SUPERVISOR_PASSWORD="Aa1!$(openssl rand -base64 24)"
export PLANTOPS_TEST_DATABASE_NAME="PlantOps_Test_$(python3 -c 'import uuid; print(uuid.uuid4().hex)')"
export PLANTOPS_TEST_DATABASE_OUTPUT="$root/.local/ci-db"
export PLANTOPS_TEST_ACCOUNTS="$PLANTOPS_TEST_DATABASE_OUTPUT/demo-accounts.json"
export PLANTOPS_TEST_SETTINGS="$PLANTOPS_TEST_DATABASE_OUTPUT/settings.json"
export PLANTOPS_TEST_BASE_URL='http://127.0.0.1:5083'
export ASPNETCORE_ENVIRONMENT=Development DOTNET_ENVIRONMENT=Development
export Simulator__Enabled=true Monitoring__Enabled=false
export Notifications__Enabled=true Notifications__Endpoint='http://127.0.0.1:5085/receive'
export Notifications__AllowInsecureLoopback=true Notifications__PollSeconds=1
export Notifications__TimeoutSeconds=2 Notifications__RetryBaseSeconds=1 Notifications__MaxAttempts=3
export VSTEST_ARTIFACTS_DIRECTORY="$root/.local/test-results"
container="plantops-ci-$(python3 -c 'import uuid; print(uuid.uuid4().hex[:12])')"
sql_created=false; db_attempted=false; receiver_pid=''; api_pid=''
cleanup() {
  [ -z "$api_pid" ] || kill "$api_pid" 2>/dev/null || true
  [ -z "$receiver_pid" ] || kill "$receiver_pid" 2>/dev/null || true
  if [ "$db_attempted" = true ]; then dotnet tests/PlantOps.TestDatabase/bin/Release/net10.0/PlantOps.TestDatabase.dll --drop || true; fi
  if [ "$sql_created" = true ]; then docker rm --force "$container" >/dev/null; fi
}
trap cleanup EXIT
docker run --detach --name "$container" --publish 127.0.0.1:1433:1433 \
  --env ACCEPT_EULA=Y --env MSSQL_PID=Developer --env MSSQL_SA_PASSWORD="$PLANTOPS_SQL_SA_PASSWORD" \
  mcr.microsoft.com/mssql/server:2022-latest >/dev/null
sql_created=true
sql_ready=false
for attempt in $(seq 1 60); do
  if docker exec --env SQLCMDPASSWORD="$PLANTOPS_SQL_SA_PASSWORD" "$container" \
    /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -C -Q 'SELECT 1' -b -o /dev/null; then sql_ready=true; break; fi
  sleep 2
done
[ "$sql_ready" = true ] || { echo 'CI SQL did not become ready.' >&2; exit 1; }
db_attempted=true
dotnet tests/PlantOps.TestDatabase/bin/Release/net10.0/PlantOps.TestDatabase.dll
export ConnectionStrings__PlantOps="$(python3 -c 'import json,os; print(json.load(open(os.environ["PLANTOPS_TEST_SETTINGS"]))["ConnectionStrings"]["PlantOps"])')"
ASPNETCORE_URLS='http://127.0.0.1:5085' dotnet tests/PlantOps.WebhookReceiver/bin/Release/net10.0/PlantOps.WebhookReceiver.dll >.local/ci-db/receiver.log 2>&1 &
receiver_pid=$!
ASPNETCORE_URLS='http://127.0.0.1:5083' dotnet backend/PlantOps.Api/bin/Release/net10.0/PlantOps.Api.dll >.local/ci-db/api.log 2>&1 &
api_pid=$!
for path in 'http://127.0.0.1:5085/health' 'http://127.0.0.1:5083/health/ready'; do
  ready=false
  for attempt in $(seq 1 40); do
    if curl --fail --silent "$path" >/dev/null; then ready=true; break; fi
    sleep 1
  done
  [ "$ready" = true ] || { echo 'CI test host did not become ready.' >&2; exit 1; }
done
dotnet test tests/PlantOps.Api.Tests --configuration Release --no-build --filter TestCategory=Integration \
  --logger 'trx;LogFileName=integration.trx' --results-directory .local/test-results
