<#
.SYNOPSIS
  Seeds the ResolveIQ demo history (INC-1042 ADODB, INC-2041 SQL replication with a correction) through the API.

.DESCRIPTION
  Requires a running API with DEMO_MODE=true. The seed is idempotent by reference: existing incidents are skipped.
  History incidents are analyzed, their human-confirmed feedback is submitted, and the memory writes are delivered
  (to Hindsight in live mode, or to the labeled offline simulation store otherwise).
  The probe incidents (INC-1043, INC-3041) are NOT seeded; submit them during the demo (see demo/run-demo.md).

.EXAMPLE
  pwsh ./demo/seed-demo.ps1
  pwsh ./demo/seed-demo.ps1 -Reset      # wipe LOCAL data first (never touches a live Hindsight bank)
#>
[CmdletBinding()]
param(
    [string]$BaseUrl = 'http://localhost:5080',
    [switch]$Reset
)
$ErrorActionPreference = 'Stop'

try { $status = Invoke-RestMethod "$BaseUrl/api/system/status" }
catch { throw "ResolveIQ API is not reachable at $BaseUrl. Start it with: cd backend; dotnet run --project src/ResolveIQ.Api" }

Write-Host "Memory:   $($status.memory.label)"
Write-Host "Analysis: $($status.llm.label)"
if (-not $status.demoMode) { throw 'DEMO_MODE is off; the demo seed endpoint is disabled.' }

if ($Reset) {
    $r = Invoke-RestMethod -Method Post "$BaseUrl/api/demo/reset"
    Write-Host "Local data reset (offline memory cleared: $($r.offlineMemoryCleared))."
}

$seed = Invoke-RestMethod -Method Post "$BaseUrl/api/demo/seed"
Write-Host "Created: $(if ($seed.created) { $seed.created -join ', ' } else { '(none)' })"
Write-Host "Skipped: $(if ($seed.skipped) { $seed.skipped -join ', ' } else { '(none)' })"
foreach ($o in $seed.outbox) { Write-Host "Outbox $($o.status): $($o.count)" }
if ($seed.outbox | Where-Object { $_.status -in 'Pending', 'Failed' }) {
    Write-Warning 'Some memory writes are not delivered yet. Check System status, then use "Sync now" on the incident page.'
}
Write-Host "`nNext: open http://localhost:5173 and follow demo/run-demo.md."
