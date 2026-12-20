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
    # `dotnet run` starts the API as a child process; stopping only the parent would leave the API holding port 5080.
    if (-not $api.HasExited) { & taskkill.exe /PID $api.Id /T /F 2>$null | Out-Null }
}
