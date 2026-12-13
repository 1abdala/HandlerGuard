<#
.SYNOPSIS  Development mode: backend on :5080 plus the Vite dev server (hot reload) on http://localhost:5173.
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$api = Start-Process dotnet -ArgumentList 'run', '--no-launch-profile' -WorkingDirectory "$root\backend\HandlerGuard.Api" -PassThru
try {
    Push-Location "$root\frontend"
    try { npm run dev } finally { Pop-Location }
} finally {
    if (-not $api.HasExited) { Stop-Process -Id $api.Id -Force }
}
