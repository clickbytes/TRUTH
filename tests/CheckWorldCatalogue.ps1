param(
    [string] $AppProject = 'src/Truth.Catalogue/Truth.Catalogue.csproj',
    [string] $Seed = 'sources/world-catalogue/seed.json',
    [string] $RunRoot = 'runs',
    [string] $Cards = '',
    [string] $AppBinary = '',
    [switch] $ExpectArchiveReadiness,
    [switch] $ExpectSyntheticVisitPlanning
)

$ErrorActionPreference = 'Stop'
$project = (Resolve-Path -LiteralPath $AppProject).Path
$binary = if ($AppBinary) { (Resolve-Path -LiteralPath $AppBinary).Path }
$seedPath = (Resolve-Path -LiteralPath $Seed).Path
$cardPath = if ($Cards) { (Resolve-Path -LiteralPath $Cards).Path }
$run = [IO.Directory]::CreateDirectory((Join-Path $RunRoot ('catalogue-check-' + [Guid]::NewGuid().ToString('N')))).FullName
$database = Join-Path $run 'catalogue.db'
$listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$listener.Start()
$port = $listener.LocalEndpoint.Port
$listener.Stop()
$base = "http://127.0.0.1:$port"
$http = [Net.Http.HttpClient]::new()
$http.Timeout = [TimeSpan]::FromSeconds(5)
$server = $null

function Assert-Equal($Actual, $Expected, [string] $Label) {
    if ($Actual -ne $Expected) {
        throw "$Label expected $Expected, got $Actual"
    }
}

function Start-Catalogue {
    $start = [Diagnostics.ProcessStartInfo]::new('dotnet')
    $launch = @(if ($binary) { $binary }
        else { 'run', '--no-build', '-c', 'Release', '--project', $project, '--' })
    foreach ($argument in ($launch + @('--seed', $seedPath, '--db', $database))) {
        $start.ArgumentList.Add($argument)
    }
    $start.UseShellExecute = $false
    $start.Environment['TRUTH_CATALOGUE_URL'] = $base
    $start.Environment['Logging__LogLevel__Default'] = 'Warning'
    if ($cardPath) { $start.Environment['TRUTH_CATALOGUE_MEASUREMENT_CARDS'] = $cardPath }
    else { $start.Environment.Remove('TRUTH_CATALOGUE_MEASUREMENT_CARDS') | Out-Null }
    $script:server = [Diagnostics.Process]::Start($start)
    $deadline = [DateTime]::UtcNow.AddSeconds(25)
    while ([DateTime]::UtcNow -lt $deadline) {
        if ($server.HasExited) { throw "Catalogue server exited with $($server.ExitCode)." }
        try {
            $health = Invoke-RestMethod "$base/api/health" -TimeoutSec 2
            if ($health.status -eq 'ok') { return }
        }
        catch { Start-Sleep -Milliseconds 200 }
    }
    throw 'Catalogue startup timed out.'
}

function Stop-Catalogue {
    if ($null -ne $server) {
        if (!$server.HasExited) {
            $server.Kill($true)
            if (!$server.WaitForExit(5000)) { throw 'Catalogue process did not stop.' }
        }
        $server.Dispose()
        $script:server = $null
    }
}

function Send-Json([string] $Path, $Payload) {
    $json = ConvertTo-Json -InputObject $Payload -Depth 10 -Compress
    $body = [Net.Http.StringContent]::new($json, [Text.Encoding]::UTF8, 'application/json')
    return $http.PostAsync("$base$Path", $body)
}

try {
    Start-Catalogue
    $initial = Invoke-RestMethod "$base/api/catalogue"
    Assert-Equal $initial.revision 1 'Initial revision'
    Assert-Equal $initial.objects.Count 100 'Initial count'
    Assert-Equal (@($initial.objects.id | Sort-Object -Unique).Count) 100 'Unique initial IDs'
    Assert-Equal (Invoke-WebRequest "$base/").StatusCode 200 'Browser entry point'
    Assert-Equal (Invoke-WebRequest "$base/measurements.html").StatusCode 200 'Measurement page'
    $measurement = Invoke-RestMethod "$base/api/measurements" -TimeoutSec 5
    Assert-Equal $measurement.revision $initial.revision 'Measurement catalogue revision'
    Assert-Equal ($measurement.targets.id -join ',') ($initial.objects.id -join ',') 'Measurement target join'
    if ($cardPath) {
        Assert-Equal $measurement.contentSha256 (Get-FileHash $cardPath).Hash.ToLowerInvariant() 'Card provenance'
        $reference = $measurement.targets | Where-Object id -eq 'nasa-exoplanet-archive:TRAPPIST-1 e'
        if ($reference.card.options.Count -lt 2) { throw 'TRAPPIST-1 e requires at least two compared options.' }
        Assert-Equal (@($reference.card.options.cost | Sort-Object -Unique).Count) 1 'Matched option costs'
        Assert-Equal (@($reference.card.options.costUnit | Sort-Object -Unique).Count) 1 'Matched option cost units'
        if ($reference.card.scenarios) {
            Assert-Equal $reference.card.scenarios.rows.Count 9 'Published covariance and prior scenarios'
            foreach ($case in $reference.card.scenarios.rows) {
                Assert-Equal (@($case.byOption.PSObject.Properties.Name).Count) $reference.card.options.Count 'Options per scenario'
            }
        }
        Assert-Equal ($null -ne $reference.card.archiveReadiness) $ExpectArchiveReadiness.IsPresent 'Optional archive-readiness section'
        Assert-Equal ($null -ne $reference.card.syntheticVisitPlanning) $ExpectSyntheticVisitPlanning.IsPresent 'Optional synthetic planning section'
        if ($ExpectArchiveReadiness) {
            $archive = $reference.card.archiveReadiness
            Assert-Equal $reference.card.status 'unresolved' 'Decision state unchanged'
            Assert-Equal $reference.card.preferredOptionId $null 'No preferred option added'
            Assert-Equal ($reference.card.options.id -join ',') 'repeat_3.15_3.55,add_2.20_2.50,joint_windows' 'PRISM options unchanged'
            Assert-Equal ($reference.card.options[0].costUnit) 'modeled visit-equivalent' 'APT hours not mixed into model costs'
            Assert-Equal @($reference.card.references | Where-Object url -Match 'I-0039\.md|I-0040\.md').Count 0 'Separate evidence not mixed into PRISM references'
            Assert-Equal $archive.protocol 'P-0039' 'Readiness protocol'
            Assert-Equal $archive.evidence 'archival metadata' 'Readiness evidence class'
            Assert-Equal $archive.status 'unresolved_metadata_or_design' 'Readiness status'
            Assert-Equal $archive.sourceSha256 (Get-FileHash results/P-0039-readiness.json).Hash.ToLowerInvariant() 'Readiness provenance'
            Assert-Equal $archive.repeatPairAptHours 11.30 'APT charged time of two e-only visits'
            Assert-Equal $archive.costMatchedJointVisits 6 'APT-screened joint leads'
            Assert-Equal $archive.archivedJointVisits 14 'Archived joint leads'
            Assert-Equal $archive.archivedRepeatVisits 4 'Archived repeat visits'
            Assert-Equal $archive.optimisticDisjointBlockCeiling 2 'Optimistic metadata ceiling'
            Assert-Equal $archive.requiredBlockFloor 3 'Design eligibility floor'
            Assert-Equal @($archive.unresolvedGaps | Where-Object { $_ -match 'midtimes, contacts and common baseline not verified' }).Count 1 'Unverified event windows reported'
            Assert-Equal ($archive.sourceUrl -match '/iterations/I-0039\.md$') $true 'Readiness source link'
        }
        if ($ExpectSyntheticVisitPlanning) {
            $planning = $reference.card.syntheticVisitPlanning
            Assert-Equal $planning.protocol 'P-0040' 'Planning protocol'
            Assert-Equal $planning.evidence 'synthetic analysis' 'Planning evidence class'
            Assert-Equal $planning.sourceSha256 (Get-FileHash results/P-0040-paired-power.json).Hash.ToLowerInvariant() 'Planning provenance'
            Assert-Equal $planning.largestTestedBlockCount 768 'Largest synthetic visit count'
            Assert-Equal ([math]::Round($planning.exactModelPowerAtLargestCount, 4)) .3677 'Central synthetic power'
            Assert-Equal $planning.firstAdequateBlockCount $null 'No passing size in tested grid'
            Assert-Equal ($planning.sourceUrl -match '/iterations/I-0040\.md$') $true 'Planning source link'
        }
        $page = (Invoke-WebRequest "$base/measurements.html").Content
        Assert-Equal ($page -match 'id="archive-readiness".*hidden') $true 'Readiness panel hidden before data load'
        Assert-Equal ($page -match 'id="synthetic-visit-planning".*hidden') $true 'Planning panel hidden before data load'
        $holdout = $measurement.targets | Where-Object id -eq 'nasa-exoplanet-archive:LHS 1140 b'
        if ($null -ne $holdout.card) { throw 'Holdout has a published comparison.' }
    }
    elseif ($ExpectArchiveReadiness -or $ExpectSyntheticVisitPlanning -or $null -ne $measurement.contentSha256 -or
            @($measurement.targets | Where-Object card).Count -ne 0) {
        throw 'Unexpected recommendations with no sidecar.'
    }
    $target = ($initial.objects | Where-Object kind -eq 'exoplanet' | Select-Object -Last 1).id
    $proposalIds = @()
    foreach ($i in 1..2) {
        $payload = @{
            requestId = "submit-$i"
            actor = "test-agent-$i"
            expectedRevision = 1
            outgoingId = $target
            incoming = @{ id = "test-candidate-$i"; name = "Test candidate $i"; kind = 'exoplanet'
                          host = 'Test host'; distancePc = 12; sourceUrl = 'https://example.org/fixture'; role = 'fixture' }
            reason = 'Synthetic transaction fixture'
        }
        $reply = (Send-Json '/api/proposals' $payload).GetAwaiter().GetResult()
        Assert-Equal ([int]$reply.StatusCode) 201 'Submit'
        $created = $reply.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
        $proposalIds += $created.id
        $repeat = (Send-Json '/api/proposals' $payload).GetAwaiter().GetResult()
        Assert-Equal (($repeat.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json).id) $created.id 'Submission idempotency'
        $payload.reason = 'Conflicting payload with the same request ID'
        Assert-Equal ([int](Send-Json '/api/proposals' $payload).GetAwaiter().GetResult().StatusCode) 409 'Mismatched idempotent retry'
    }
    $pending = @()
    $decisions = @()
    foreach ($i in 0..1) {
        $path = "/api/proposals/$($proposalIds[$i])/decision"
        $decision = @{ requestId = "decision-$i"; expectedRevision = 1; approve = $true; actor = 'test-reviewer'; reason = 'Race fixture' }
        $decisions += @{ path = $path; body = $decision }
        $pending += Send-Json $path $decision
    }
    $responses = @($pending | ForEach-Object { $_.GetAwaiter().GetResult() })
    $codes = @($responses | ForEach-Object { [int]$_.StatusCode })
    if (($codes | Sort-Object) -join ',' -ne '200,409') {
        $details = ($responses | ForEach-Object {
            $body = $_.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
            $body.message
        }) -join ' | '
        throw "Unexpected concurrent decision responses $($codes -join ','): $details"
    }
    $winner = [Array]::IndexOf($codes, 200)
    Assert-Equal ([int](Send-Json $decisions[$winner].path $decisions[$winner].body).GetAwaiter().GetResult().StatusCode) 200 'Decision retry'
    $published = Invoke-RestMethod "$base/api/catalogue"
    Assert-Equal $published.revision 2 'Published revision'
    Assert-Equal $published.objects.Count 100 'Published count'
    Assert-Equal (@($published.objects | Where-Object id -eq $target).Count) 0 'Outgoing object'
    $history = Invoke-RestMethod "$base/api/revisions/1"
    Assert-Equal ($history.objects.id -join ',') ($initial.objects.id -join ',') 'Immutable initial revision'
    Stop-Catalogue
    Start-Catalogue
    $reopened = Invoke-RestMethod "$base/api/catalogue"
    Assert-Equal ($reopened.objects.id -join ',') ($published.objects.id -join ',') 'Database recovery'
    $afterSwap = Invoke-RestMethod "$base/api/measurements" -TimeoutSec 5
    Assert-Equal $afterSwap.revision 2 'Measurements reflect approved catalogue revision'
    Assert-Equal ($afterSwap.targets.id -join ',') ($published.objects.id -join ',') 'Measurement target join after exchange'
    $events = Invoke-RestMethod "$base/api/audit"
    Assert-Equal (@($events | Where-Object event -eq 'proposal.approved').Count) 1 'Audit of approval'
    $job = @{ requestId = 'single-job'; title = 'Check provenance'; createdBy = 'test-reviewer' }
    $createdTask = (Send-Json '/api/tasks' $job).GetAwaiter().GetResult()
    Assert-Equal ([int]$createdTask.StatusCode) 201 'Task created'
    $task = $createdTask.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
    $claims = @()
    foreach ($agent in 'worker-a', 'worker-b') {
        $claims += Send-Json '/api/tasks/claim' @{ agent = $agent; leaseSeconds = 4 }
    }
    $queueResponses = @($claims | ForEach-Object { $_.GetAwaiter().GetResult() })
    $queueCodes = @($queueResponses | ForEach-Object { [int]$_.StatusCode })
    Assert-Equal (($queueCodes | Sort-Object) -join ',') '200,204' 'Exclusive task claim'
    $claim = $queueResponses[[Array]::IndexOf($queueCodes, 200)].Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json -DateKind String
    Assert-Equal $claim.id $task.id 'Claimed task'
    $expiry = [DateTimeOffset]::Parse($claim.leaseExpiresUtc)
    while ([DateTimeOffset]::UtcNow -lt $expiry.AddMilliseconds(120)) { Start-Sleep -Milliseconds 100 }
    $reclaim = (Send-Json '/api/tasks/claim' @{ agent = $claim.leaseOwner; leaseSeconds = 30 }).GetAwaiter().GetResult()
    Assert-Equal ([int]$reclaim.StatusCode) 200 'Expired task reclaim'
    $newClaim = $reclaim.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json -DateKind String
    Assert-Equal $newClaim.id $task.id 'Reclaimed same task'
    $close = "/api/tasks/$($task.id)/close"
    Assert-Equal ([int](Send-Json $close @{ agent = $claim.leaseOwner; claimedUtc = $claim.claimedUtc }).GetAwaiter().GetResult().StatusCode) 409 'Stale holder rejection'
    Assert-Equal ([int](Send-Json $close @{ agent = $newClaim.leaseOwner; claimedUtc = $newClaim.claimedUtc; note = 'Verified' }).GetAwaiter().GetResult().StatusCode) 200 'Current holder closure'
    Write-Output 'PASS exclusive agent task claims, expiry, reclaim and stale-holder rejection'
    Write-Output "PASS 100 unique objects, immutable history, conflicting approvals, idempotency and process restart. Artifacts at $run"
}
finally {
    Stop-Catalogue
    $http.Dispose()
}
