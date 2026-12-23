<#
.SYNOPSIS  Starts the app exactly like run.ps1 and drives the main workflow over HTTP: health, UI, CSRF guard,
           fault injection, diagnosis and a recovery approval. Exits non-zero on the first failed check.
.PARAMETER TimeoutSec  How long to wait for the build and start-up (default 300 s).
.EXAMPLE   .\scripts\smoke.ps1
#>
param([int]$TimeoutSec = 300)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$base = 'http://localhost:5080'
$shell = (Get-Process -Id $PID).Path
$out = Join-Path ([System.IO.Path]::GetTempPath()) 'handlerguard-smoke.out.log'
$err = Join-Path ([System.IO.Path]::GetTempPath()) 'handlerguard-smoke.err.log'

function Check($name, [bool]$ok, $detail = '') {
    if (-not $ok) { throw "SMOKE CHECK FAILED: $name $detail" }
    Write-Host "  ok  $name" -ForegroundColor Green
}
function Api($method, $path, $body = $null) {
    $args2 = @{ Uri = "$base$path"; Method = $method; UseBasicParsing = $true; ContentType = 'application/json' }
    if ($null -ne $body) { $args2.Body = ($body | ConvertTo-Json -Compress) } elseif ($method -eq 'Post') { $args2.Body = '{}' }
    $r = Invoke-WebRequest @args2
    if ($r.Content) { return ($r.Content | ConvertFrom-Json) }
}
function StatusOf($scriptBlock) {
    try { & $scriptBlock | Out-Null; return 200 } catch {
        if ($_.Exception.Response) { return [int]$_.Exception.Response.StatusCode }
        throw
    }
}
function WaitFor($what, [scriptblock]$cond, $seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        try { if (& $cond) { return } } catch { }
        Start-Sleep -Milliseconds 500
    }
    throw "Timed out waiting for $what"
}

# This check injects a fault, and the monitor would email about it. Your own mail and model settings must not be used here.
Get-ChildItem Env:HANDLERGUARD_Email__*, Env:HANDLERGUARD_Llm__* | ForEach-Object { Remove-Item "Env:$($_.Name)" }

Write-Host "Starting scripts\run.ps1 with $shell" -ForegroundColor Cyan
$proc = Start-Process -FilePath $shell -PassThru -WindowStyle Hidden -RedirectStandardOutput $out -RedirectStandardError $err `
    -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$root\scripts\run.ps1`"", '-NoBrowser'
try {
    WaitFor 'the API to answer /api/health' { (Api 'Get' '/api/health').status -eq 'ok' } $TimeoutSec
    $health = Api 'Get' '/api/health'
    Check 'health ok and database reachable' ($health.status -eq 'ok' -and $health.database) ($health | ConvertTo-Json -Compress)
    Check 'no LLM configured -> deterministic mode' (-not $health.llmConfigured)

    $index = Invoke-WebRequest -Uri "$base/" -UseBasicParsing
    Check 'web UI is served' ($index.StatusCode -eq 200 -and $index.Content -match 'id="root"')
    Check 'security headers present' ($index.Headers['X-Frame-Options'] -eq 'DENY' -and $index.Headers['Content-Security-Policy'] -match "frame-ancestors 'none'")

    $csrf = StatusOf { Invoke-WebRequest -Uri "$base/api/simulation/reset" -Method Post -Headers @{ Origin = 'http://evil.example' } -UseBasicParsing }
    Check 'cross-origin state change refused (403)' ($csrf -eq 403) "got $csrf"

    Api 'Post' '/api/simulation/reset' | Out-Null
    Api 'Post' '/api/simulation/speed' @{ multiplier = 8 } | Out-Null
    Api 'Post' '/api/simulation/start' | Out-Null
    WaitFor 'simulated time to pass 12 s' { (Api 'Get' '/api/machine/snapshot').simTime -gt 12 } 60
    Check 'simulation running' ((Api 'Get' '/api/machine/snapshot').mode -eq 'Running')

    Api 'Post' '/api/faults/inject' @{ type = 'VacuumLeak' } | Out-Null
    WaitFor 'the machine to fault' { (Api 'Get' '/api/machine/snapshot').state -eq 'Faulted' } 90
    $snap = Api 'Get' '/api/machine/snapshot'
    Check 'pick arm reported as faulty' (($snap.components | Where-Object { $_.id -eq 'PickArm' }).status -eq 'Fault')

    $run = Api 'Post' '/api/diagnostics/run' @{ operator = 'smoke' }
    WaitFor 'the investigation to finish' { (Api 'Get' "/api/diagnostics/investigations/$($run.id)").status -ne 'Running' } 60
    $done = Api 'Get' "/api/diagnostics/investigations/$($run.id)"
    Check 'diagnosis completed' ($done.status -eq 'Completed') $done.error
    Check 'vacuum leak identified' ($done.report.report.rootCauseKey -eq 'vacuum_leak_pick_arm')
    Check 'recovery proposed but NOT executed' ($done.proposal.status -eq 'Pending' -and (Api 'Get' '/api/machine/snapshot').state -eq 'Faulted')

    $id = [int]$done.proposal.proposalId
    $wrong = StatusOf { Api 'Post' "/api/recovery/proposals/$id/approve" @{ action = 'RecalibrateAxis'; operator = 'smoke' } }
    Check 'approval naming a different action refused' ($wrong -eq 400) "got $wrong"
    $anon = StatusOf { Api 'Post' "/api/recovery/proposals/$id/approve" @{ action = 'ReplaceVacuumCup' } }
    Check 'approval without an operator refused' ($anon -eq 400) "got $anon"
    WaitFor 'the monitor to open an incident with a rule diagnosis' { @(Api 'Get' '/api/incidents')[0].rules.cause -eq 'vacuum_leak_pick_arm' } 30
    Check 'one incident, rules only, no email set up' (@(Api 'Get' '/api/incidents')[0].comparison -in @('RulesOnly', 'Pending') -and -not (Api 'Get' '/api/incidents/status').emailConfigured)
    Api 'Post' "/api/recovery/proposals/$id/approve" @{ action = 'ReplaceVacuumCup'; operator = 'smoke' } | Out-Null
    WaitFor 'the recovery to succeed' { (Api 'Get' "/api/recovery/proposals/$id").status -eq 'Succeeded' } 60
    WaitFor 'the machine to leave Faulted' { (Api 'Get' '/api/machine/snapshot').state -notin @('Faulted', 'Recovering') } 30
    Check 'machine recovered' ((Api 'Get' '/api/machine/snapshot').activeAlarms.Count -eq 0)

    $audit = Api 'Get' '/api/history/audit?limit=200'
    $actions = @($audit | ForEach-Object { $_.action })
    Check 'audit trail recorded the decision' (($actions -contains 'RecoveryApproved') -and ($actions -contains 'RecoverySucceeded'))
    Write-Host 'SMOKE TEST PASSED' -ForegroundColor Green
}
catch {
    Write-Host "SMOKE TEST FAILED: $($_.Exception.Message)" -ForegroundColor Red
    foreach ($f in @($out, $err)) { if (Test-Path $f) { Write-Host "---- $f"; Get-Content $f -Tail 40 } }
    exit 1
}
finally {
    if ($proc -and -not $proc.HasExited) { & taskkill.exe /PID $proc.Id /T /F 2>$null | Out-Null }
}
