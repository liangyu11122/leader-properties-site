<#
.SYNOPSIS
  Starts the property site locally.

.DESCRIPTION
  Default (dev):  API on http://localhost:5274 + Vite dev server on http://localhost:5173 (hot reload). Open 5173.
  -Single:        builds the React app into the API's wwwroot and runs ONE process on http://localhost:5274.
  -Single:        builds the React app into the API's wwwroot and runs ONE process on http://localhost:5274.
  -Lan:           (dev mode, opt-in) also exposes the Vite dev server on your local network so you can open the
                  site on a phone on the same Wi-Fi. The API stays on localhost (Vite proxies /api and /media).
                  WARNING: while -Lan is on, anyone on that network can reach the site and the staff login.

  The feed source comes from configuration (default: the local ./sample-feed folder).
  To use the real SFTP, set Feed__Source=Sftp and the password (user-secrets or env var) first - see README.md.
#>
param([switch]$Single, [switch]$Lan)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$web = Join-Path $root 'web'
$api = Join-Path $root 'src\PropertySite.Api'

if (-not (Test-Path (Join-Path $web 'node_modules'))) {
  Write-Host 'Installing web dependencies...'
  Push-Location $web; npm.cmd install; Pop-Location
}

$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:ASPNETCORE_URLS = 'http://localhost:5274'

if ($Single) {
  Push-Location $web; npm.cmd run build; Pop-Location
  $wwwroot = Join-Path $api 'wwwroot'
  if (Test-Path $wwwroot) { Remove-Item $wwwroot -Recurse -Force }
  Copy-Item (Join-Path $web 'dist') $wwwroot -Recurse
  Write-Host 'Site + API: http://localhost:5274'
  dotnet run --project $api --no-launch-profile
  return
}

$viteArgs = @('run', 'dev')
if ($Lan) { $viteArgs += @('--', '--host') }
$vite = Start-Process -PassThru -NoNewWindow -FilePath 'npm.cmd' -ArgumentList $viteArgs -WorkingDirectory $web
try {
  Write-Host 'Site: http://localhost:5173   API: http://localhost:5274   Admin: http://localhost:5173/admin'
  if ($Lan) {
    $ips = Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue |
      Where-Object { $_.IPAddress -notmatch '^(127\.|169\.254\.)' -and $_.PrefixOrigin -ne 'WellKnown' -and $_.InterfaceAlias -notmatch 'vEthernet|Loopback|VirtualBox|VMware|WSL' } |
      Select-Object -ExpandProperty IPAddress
    foreach ($ip in $ips) { Write-Host "Phone (same Wi-Fi): http://${ip}:5173" -ForegroundColor Green }
    Write-Warning 'LAN mode is ON: anyone on this network can open the site and reach the staff login. Stop it (Ctrl+C) when you are done. If the phone cannot connect, allow "node" through Windows Firewall (Private networks) when prompted.'
  }
  dotnet run --project $api --no-launch-profile
} finally {
  if ($vite -and -not $vite.HasExited) { Stop-Process -Id $vite.Id -Force }
}
