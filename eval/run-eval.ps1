<#
.SYNOPSIS
  Runs the ResolveIQ memory OFF/ON evaluation against a running API and writes the observed results.

.DESCRIPTION
  1. Resets local data (requires DEMO_MODE; never touches a live Hindsight bank).
  2. Seeds every scenario's history incident through the public API (analyze -> feedback -> memory sync).
  3. Runs each probe through POST /api/lab/compare (same incident, memory OFF then ON).
  4. Scores each run against the scenario's ground truth and writes eval/results/latest.{json,md}.
  Nothing is estimated: every figure comes from the API responses of this run.

.EXAMPLE
  pwsh ./eval/run-eval.ps1 -BaseUrl http://localhost:5080
#>
[CmdletBinding()]
param(
    [string]$BaseUrl = 'http://localhost:5080',
    [string]$ScenarioFile = (Join-Path $PSScriptRoot 'scenarios.json'),
    [string]$FixtureDir = (Join-Path $PSScriptRoot '..\demo\fixtures'),
    [string]$OutDir = (Join-Path $PSScriptRoot 'results'),
    [switch]$NoReset
)

$ErrorActionPreference = 'Stop'

function Invoke-Api([string]$Method, [string]$Path, $Body = $null) {
    for ($attempt = 1; $attempt -le 4; $attempt++) {
        try {
            $req = @{ Method = $Method; Uri = "$BaseUrl$Path"; ContentType = 'application/json' }
            if ($null -ne $Body) { $req.Body = ($Body | ConvertTo-Json -Depth 10) }
            return Invoke-RestMethod @req
        } catch {
            $code = $_.Exception.Response.StatusCode.value__
            if ($code -eq 429 -and $attempt -lt 4) { Write-Host "  rate limited; waiting 61s"; Start-Sleep 61; continue }
            throw "$Method $Path failed ($code): $($_.ErrorDetails.Message ?? $_.Exception.Message)"
        }
    }
}

function Resolve-Incident($spec) {
    if ($spec.fixture) { return Get-Content (Join-Path $FixtureDir $spec.fixture) -Raw | ConvertFrom-Json }
    return $spec
}

function New-AnalyzeBody($i, [bool]$memory) {
    @{ title = $i.title; application = $i.application; environment = $i.environment; platform = $i.platform
       component = $i.component; logText = $i.logText; memoryEnabled = $memory; reference = $i.reference; isSynthetic = $true }
}

function Test-AllMatch([string]$text, $patterns) {
    foreach ($p in @($patterns)) { if ($p -and $text -notmatch "(?i)$p") { return $false } }
    return $true
}

function Test-AnyMatch([string]$text, $patterns) {
    foreach ($p in @($patterns)) { if ($p -and $text -match "(?i)$p") { return $true } }
    return $false
}

function Measure-Run($investigation, $metrics, $expected) {
    $top3 = @($investigation.result.hypotheses | Select-Object -First 3)
    $text = ($top3 | ForEach-Object { "$($_.title) $($_.rationale)" }) -join ' '
    $rootCause = (Test-AllMatch $text $expected.rootCauseKeywords) -and -not (Test-AnyMatch $text $expected.forbiddenKeywords)
    $cited = @($metrics.citedIncidents)
    $correctRef = if ($expected.reference) { $cited -contains $expected.reference } else { $cited.Count -eq 0 }
    $wrongCitations = @($cited | Where-Object { $_ -ne $expected.reference }).Count
    $first = @($investigation.result.diagnosticSteps | Sort-Object order | Select-Object -First 1)
    $failedFirst = [bool]($expected.failedActionPattern -and $first.Count -gt 0 -and $first[0].description -match "(?i)$($expected.failedActionPattern)")
    [ordered]@{
        rootCauseTop3 = $rootCause
        correctReference = $correctRef
        citedIncidents = $cited
        wrongCitations = $wrongCitations
        failedActionFirst = $failedFirst
        failedFixRepeatedAsPrimaryApi = [bool]$metrics.failedFixRepeatedAsPrimary
        firstStep = if ($first.Count) { $first[0].description } else { $null }
        topHypothesis = $metrics.topHypothesis
        memoryState = $metrics.memoryState
        recalled = $metrics.recalledCount
        used = $metrics.usedEvidenceCount
        latencyMs = [int64]$metrics.latencyMs
        unsupportedCitationsRemoved = [int]$metrics.unsupportedCitationsRemoved
        degraded = [bool]$investigation.degraded
        degradedReason = $investigation.degradedReason
        providerUsed = "$($investigation.provider) / $($investigation.modelId)"
    }
}

function Get-Median([int64[]]$values) {
    $s = $values | Sort-Object
    if ($s.Count -eq 0) { return 0 }
    $mid = [math]::Floor($s.Count / 2)
    if ($s.Count % 2) { return $s[$mid] }
    return [math]::Round(($s[$mid - 1] + $s[$mid]) / 2, 1)
}

$scenarios = (Get-Content $ScenarioFile -Raw | ConvertFrom-Json).scenarios
$status = Invoke-Api GET '/api/system/status'
Write-Host "Memory: $($status.memory.label) | Analysis: $($status.llm.label)"

if (-not $NoReset) {
    if (-not $status.demoMode) { throw 'DEMO_MODE is off, so the reset endpoint is unavailable. Enable it or pass -NoReset on a clean database.' }
    Invoke-Api POST '/api/demo/reset' | Out-Null
    Write-Host 'Local data reset.'
}

Write-Host 'Seeding history...'
foreach ($s in $scenarios) {
    foreach ($h in @($s.history)) {
        $i = Resolve-Incident $h
        $created = Invoke-Api POST '/api/incidents/analyze' (New-AnalyzeBody $i $false)
        foreach ($f in @($i.feedback)) {
            if (-not $f.outcome) { continue }
            Invoke-Api POST "/api/incidents/$($created.incident.id)/feedback" $f | Out-Null
        }
        $detail = Invoke-Api POST "/api/incidents/$($created.incident.id)/memory/sync"
        Write-Host ("  {0,-10} memory sync: {1}" -f $created.incident.reference, $detail.memorySyncStatus)
        if ($detail.memorySyncStatus -ne 'Synced') { Write-Warning "$($created.incident.reference) is not synced; ON results may not include it." }
    }
}

Write-Host 'Running probes...'
$rows = foreach ($s in $scenarios) {
    $p = Resolve-Incident $s.probe
    $c = Invoke-Api POST '/api/lab/compare' (New-AnalyzeBody $p $true)
    $off = Measure-Run $c.memoryOff $c.offMetrics $s.expected
    $on = Measure-Run $c.memoryOn $c.onMetrics $s.expected
    Write-Host ("  {0,-38} OFF rc={1,-5} ref={2,-5} | ON rc={3,-5} ref={4,-5} cited=[{5}]" -f $s.id, $off.rootCauseTop3, $off.correctReference, $on.rootCauseTop3, $on.correctReference, ($on.citedIncidents -join ','))
    [ordered]@{ id = $s.id; kind = $s.kind; reference = $c.incident.reference; expectedReference = $s.expected.reference; off = $off; on = $on }
}

function Get-Summary([string]$mode) {
    $runs = $rows | ForEach-Object { $_[$mode] }
    $positives = $rows | Where-Object { $_.kind -eq 'positive' } | ForEach-Object { $_[$mode] }
    $withFailed = $rows | Where-Object { $_.kind -eq 'positive' } | ForEach-Object { $_[$mode] }
    [ordered]@{
        rootCauseTop3 = @($runs | Where-Object { $_.rootCauseTop3 }).Count
        correctReference = @($runs | Where-Object { $_.correctReference }).Count
        correctReferencePositives = @($positives | Where-Object { $_.correctReference }).Count
        noCitationNegatives = @($rows | Where-Object { $_.kind -eq 'negative' } | Where-Object { $_[$mode].correctReference }).Count
        wrongCitations = [int](($runs | ForEach-Object { $_.wrongCitations }) | Measure-Object -Sum).Sum
        failedActionFirst = @($withFailed | Where-Object { $_.failedActionFirst }).Count
        medianLatencyMs = Get-Median ([int64[]]@($runs | ForEach-Object { $_.latencyMs }))
        unsupportedCitations = [int](($runs | ForEach-Object { $_.unsupportedCitationsRemoved }) | Measure-Object -Sum).Sum
        degradedRuns = @($runs | Where-Object { $_.degraded }).Count
    }
}

$result = [ordered]@{
    generatedAtUtc = (Get-Date).ToUniversalTime().ToString('o')
    memory = $status.memory.label
    memoryMode = $status.memory.mode
    analysis = $status.llm.label
    model = $status.llm.model
    providersUsed = @($rows | ForEach-Object { $_.off.providerUsed; $_.on.providerUsed } | Sort-Object -Unique)
    degradedReasons = @($rows | ForEach-Object { $_.off.degradedReason; $_.on.degradedReason } | Where-Object { $_ } | Sort-Object -Unique)
    scenarios = @($rows).Count
    positives = @($rows | Where-Object { $_.kind -eq 'positive' }).Count
    negatives = @($rows | Where-Object { $_.kind -eq 'negative' }).Count
    summary = [ordered]@{ off = Get-Summary 'off'; on = Get-Summary 'on' }
    rows = @($rows)
}

New-Item -ItemType Directory -Force $OutDir | Out-Null
$result | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $OutDir 'latest.json') -Encoding utf8

$yn = { param($b) if ($b) { 'yes' } else { 'no' } }
$o = $result.summary.off; $n = $result.summary.on
$md = @(
    "# ResolveIQ evaluation results"
    ""
    "Generated $($result.generatedAtUtc) by ``eval/run-eval.ps1``. Memory: **$($result.memory)**. Configured analysis: **$($result.analysis)**. Analysis actually used: **$($result.providersUsed -join ', ')**."
    $(if ($result.degradedReasons.Count) { "Degraded: $($result.degradedReasons -join ' ')" } else { "" })
    "$($result.scenarios) synthetic scenarios ($($result.positives) with a relevant history incident, $($result.negatives) negative controls)."
    ""
    "| Metric | Memory OFF | Memory ON |"
    "|---|---|---|"
    "| Correct root cause in top 3 hypotheses | $($o.rootCauseTop3)/$($result.scenarios) | $($n.rootCauseTop3)/$($result.scenarios) |"
    "| Correct historical incident cited (positives) | $($o.correctReferencePositives)/$($result.positives) | $($n.correctReferencePositives)/$($result.positives) |"
    "| No incident cited (negative controls) | $($o.noCitationNegatives)/$($result.negatives) | $($n.noCitationNegatives)/$($result.negatives) |"
    "| Incorrect incident citations | $($o.wrongCitations) | $($n.wrongCitations) |"
    "| Previously failed action as step #1 (positives) | $($o.failedActionFirst)/$($result.positives) | $($n.failedActionFirst)/$($result.positives) |"
    "| Median end-to-end latency (ms) | $($o.medianLatencyMs) | $($n.medianLatencyMs) |"
    "| Unsupported memory citations removed | $($o.unsupportedCitations) | $($n.unsupportedCitations) |"
    "| Degraded runs | $($o.degradedRuns) | $($n.degradedRuns) |"
    ""
    "## Per scenario"
    ""
    "| Scenario | Kind | Expected ref | OFF root cause | ON root cause | ON cited | OFF failed action #1 | ON failed action #1 | OFF ms | ON ms |"
    "|---|---|---|---|---|---|---|---|---|---|"
)
foreach ($r in $rows) {
    $md += "| $($r.id) | $($r.kind) | $($r.expectedReference ?? '—') | $(& $yn $r.off.rootCauseTop3) | $(& $yn $r.on.rootCauseTop3) | $(if ($r.on.citedIncidents.Count) { $r.on.citedIncidents -join ', ' } else { 'none' }) | $(& $yn $r.off.failedActionFirst) | $(& $yn $r.on.failedActionFirst) | $($r.off.latencyMs) | $($r.on.latencyMs) |"
}
$md += ''
$md += '## First recommended step (memory ON)'
$md += ''
foreach ($r in $rows) { $md += "- **$($r.id)**: $($r.on.firstStep)" }
$md | Set-Content (Join-Path $OutDir 'latest.md') -Encoding utf8

Write-Host ''
Write-Host "Results written to $(Join-Path $OutDir 'latest.md')"
