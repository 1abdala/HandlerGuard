<#
.SYNOPSIS  Measures a real language model on the monitor's task: 3 faults x Runs seeds, with and without alarm names.
.DESCRIPTION  Writes real-model-results-*.md and real-model-runs-*.jsonl to artifacts/test-output/evaluation. A wrong model does
              not fail the run; it is recorded. This can take hours on a small GPU. Stopped with Ctrl+C, the same command
              continues where it left off. Delete the runs file to start over, for example after changing the prompt.
.EXAMPLE   .\scripts\evaluate-model.ps1
.EXAMPLE   .\scripts\evaluate-model.ps1 -Model handlerguard-qwen3 -Runs 3
#>
param(
    [string]$Endpoint = 'http://localhost:11434/v1',
    [string]$Model = 'qwen3:4b',
    [string]$ReasoningEffort = '',
    [int]$Runs = 10,
    [int]$TimeoutSeconds = 120
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$settings = @{
    HG_REAL_LLM_ENDPOINT  = $Endpoint
    HG_REAL_LLM_MODEL     = $Model
    HG_REAL_LLM_REASONING = $ReasoningEffort
    HG_REAL_LLM_RUNS      = $Runs
    HG_REAL_LLM_TIMEOUT   = $TimeoutSeconds
}
try {
    foreach ($k in $settings.Keys) { Set-Item "Env:$k" $settings[$k] }
    dotnet test "$root\backend\HandlerGuard.Tests" --nologo --filter 'FullyQualifiedName~RealModelEvaluation.Evaluate'
    if ($LASTEXITCODE) { throw "The evaluation did not finish (exit $LASTEXITCODE)" }
} finally {
    foreach ($k in $settings.Keys) { Remove-Item "Env:$k" -ErrorAction SilentlyContinue }
}
Write-Host "Results: $(Join-Path $root 'artifacts\test-output\evaluation')" -ForegroundColor Green
