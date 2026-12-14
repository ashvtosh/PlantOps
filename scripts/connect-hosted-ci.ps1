# Import the reviewed, secret-free source ZIP into the new private demo repo and run CI.
# Requires the owner to have completed interactive DevOps sign-in in Default Directory.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$organization = 'https://dev.azure.com/ashutosh-plantops-1128'
$project = 'PlantOps'
$folder = Join-Path $root '.local/devops'
[IO.Directory]::CreateDirectory($folder) | Out-Null
$token = (& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'azure.ps1') account get-access-token --resource 499b84ac-1321-427f-aa17-267ca6975798 --query accessToken --output tsv | Out-String).Trim()
if ($LASTEXITCODE -ne 0 -or -not $token) { throw 'DevOps token acquisition failed.' }
$headers = @{Authorization="Bearer $token";Accept='application/json';'X-TFS-FedAuthRedirect'='Suppress'}
function DevOps($method, $path, $body = $null) {
    $options = @{Uri="$organization/$project/_apis/$path";Method=$method;Headers=$headers;TimeoutSec=60}
    if ($body) { $options.ContentType='application/json; charset=utf-8'; $options.Body=[Text.Encoding]::UTF8.GetBytes(($body | ConvertTo-Json -Depth 20 -Compress)) }
    $response = Invoke-RestMethod @options
    if ($response -is [string]) { throw 'DevOps returned a sign-in page instead of JSON. Finish browser sign-in first.' }
    return $response
}
try {
    $repo = DevOps GET 'git/repositories/PlantOps?api-version=7.1'
    if ($repo.project.visibility -ne 'private') { throw 'Source upload requires the expected private project.' }
    $refs = DevOps GET "git/repositories/$($repo.id)/refs?filter=heads/&api-version=7.1"
    if (@($refs.value).Count -eq 0) {
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $archive = [IO.Compression.ZipFile]::OpenRead((Join-Path (Split-Path $root -Parent) 'plantops-submission.zip'))
        $changes = @()
        try {
            foreach ($entry in $archive.Entries) {
                $name = $entry.FullName
                if (-not $name.StartsWith('plant-ops/')) { throw 'Unexpected source archive layout.' }
                $relative = $name.Substring(10)
                if ($relative -match '(^|/)(\.local|\.git|node_modules|bin|obj|dist)(/|$)|(^|/)appsettings\.Local\.json$|(^|/)\.env$|demo-accounts|bootstrap-secrets') { throw 'Private/generated path found in source archive.' }
                $stream=$entry.Open(); $memory=New-Object IO.MemoryStream
                try { $stream.CopyTo($memory); $content=[Convert]::ToBase64String($memory.ToArray()) }
                finally { $memory.Dispose(); $stream.Dispose() }
                $changes += @{changeType='add';item=@{path='/'+$relative};newContent=@{content=$content;contentType='base64encoded'}}
            }
        } finally { $archive.Dispose() }
        $push = DevOps POST "git/repositories/$($repo.id)/pushes?api-version=7.1" @{refUpdates=@(@{name='refs/heads/main';oldObjectId=('0'*40)});commits=@(@{comment='Add AI-assisted PlantOps assessment with tests, infrastructure and documentation';changes=$changes})}
        Write-Output "Initial reviewed source commit created with $($changes.Count) files."
    } else { Write-Output 'Repository already contains commits; no existing source was overwritten.' }
    $pipelines = DevOps GET 'pipelines?api-version=7.1'
    $pipeline = $pipelines.value | Where-Object name -eq 'PlantOps' | Select-Object -First 1
    if (-not $pipeline) {
        $pipeline = DevOps POST 'pipelines?api-version=7.1' @{name='PlantOps';folder='';configuration=@{type='yaml';path='/azure-pipelines.yml';repository=@{id=$repo.id;name=$repo.name;type='azureReposGit'}}}
    }
    $run = DevOps POST "pipelines/$($pipeline.id)/runs?api-version=7.1" @{resources=@{repositories=@{self=@{refName='refs/heads/main'}}};templateParameters=@{deployDemo=$false;azureServiceConnection='not-configured'}}
    $proof = @{repositoryId=$repo.id;pipelineId=$pipeline.id;runId=$run.id;repositoryUrl=$repo.webUrl;runUrl=$run._links.web.href;queuedAtUtc=[DateTime]::UtcNow.ToString('O')}
    [IO.File]::WriteAllText((Join-Path $folder 'pipeline.json'),($proof|ConvertTo-Json))
    Write-Output "Hosted CI queued: $($proof.runUrl)"
    Write-Output 'No paid agent purchase, Azure service connection, deployment or resource creation was requested.'
} finally { $token=$null; $headers.Clear() }
