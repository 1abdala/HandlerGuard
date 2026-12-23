<#
.SYNOPSIS  Builds the frontend and starts the backend, which serves the UI at http://localhost:5080.
.PARAMETER LlmEndpoint  Optional OpenAI-compatible base URL (e.g. http://localhost:11434/v1 for Ollama).
.PARAMETER LlmModel     Model name for the endpoint (default: qwen3:4b when only an endpoint is given).
.PARAMETER LlmApiKey    API key if the provider needs one (prefer setting HANDLERGUARD_Llm__ApiKey in your environment).
.PARAMETER NoBuild      Skip rebuilding the frontend/backend.
.PARAMETER NoBrowser    Do not open the browser.
.EXAMPLE   .\scripts\run.ps1
.EXAMPLE   .\scripts\run.ps1 -LlmEndpoint http://localhost:11434/v1 -LlmModel llama3.1
#>
param(
    [string]$LlmEndpoint,
    [string]$LlmModel,
    [string]$LlmApiKey,
    [switch]$NoBuild,
    [switch]$NoBrowser
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$url = 'http://localhost:5080'

if (-not $NoBuild) {
    Write-Host '==> Building frontend' -ForegroundColor Cyan
    Push-Location "$root\frontend"
    try {
        if (-not (Test-Path node_modules)) { npm ci; if ($LASTEXITCODE) { throw 'npm ci failed' } }
        npm run build
        if ($LASTEXITCODE) { throw 'frontend build failed' }
    } finally { Pop-Location }
    Write-Host '==> Building backend' -ForegroundColor Cyan
    dotnet build "$root\backend\HandlerGuard.Api" -c Release --nologo -v q
    if ($LASTEXITCODE) { throw 'backend build failed' }
}

if (-not (Test-Path "$root\frontend\dist\index.html")) {
    Write-Warning 'frontend\dist was not found: the API will start but the web UI will not be served. Run without -NoBuild.'
}

# Fail early with a clear message if the port is taken (Kestrel's own error is easy to miss).
$probe = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 5080)
try { $probe.Start(); $probe.Stop() } catch { throw 'Port 5080 is already in use. Stop the other HandlerGuard/API process first.' }

if ($LlmEndpoint) { $env:HANDLERGUARD_Llm__Endpoint = $LlmEndpoint }
if ($LlmModel)    { $env:HANDLERGUARD_Llm__Model = $LlmModel }
if ($LlmApiKey)   { $env:HANDLERGUARD_Llm__ApiKey = $LlmApiKey }
$env:HANDLERGUARD_Urls = $url
$mode = if ($env:HANDLERGUARD_Llm__Endpoint) { "LLM-assisted ($(if ($env:HANDLERGUARD_Llm__Model) { $env:HANDLERGUARD_Llm__Model } else { 'qwen3:4b' }))" } else { 'deterministic (no LLM configured)' }
Write-Host "==> Starting HandlerGuard at $url  |  diagnostics: $mode" -ForegroundColor Green
$mail = if ($env:HANDLERGUARD_Email__Host -and $env:HANDLERGUARD_Email__From -and $env:HANDLERGUARD_Email__To) { 'on' } else { 'not set up' }
Write-Host "    Monitoring agent: $(if ($env:HANDLERGUARD_Monitor__Enabled -eq 'false') { 'off' } else { 'on' })  |  incident email: $mail" -ForegroundColor DarkGray
Write-Host '    Press Ctrl+C to stop. Data is stored in backend\HandlerGuard.Api\data\handlerguard.db' -ForegroundColor DarkGray

if (-not $NoBrowser) {
    Start-Job { Start-Sleep 4; Start-Process $using:url } | Out-Null
}
Push-Location "$root\backend\HandlerGuard.Api"
try { dotnet run -c Release --no-build --no-launch-profile } finally { Pop-Location }
