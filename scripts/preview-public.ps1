<#
.SYNOPSIS
  Public, READ-ONLY preview of the site through a Cloudflare quick tunnel (no purchase, no account).
.DESCRIPTION
  start   Publishes the Release build into %LOCALAPPDATA%\LeaderPreview, starts it as its OWN instance
          (Production, port 5380, empty data folder, SFTP feed read-only, admin login off, email off,
          Site:PreviewReadOnly=true so every non-GET API call is refused) and exposes only that port
          through cloudflared. Prints the https://....trycloudflare.com address.
  stop    Stops the app and the tunnel.
  status  Shows whether both are running and answers on the public address.
  Nothing here touches the dev site (5173/5274), the dev App_Data or the Vite dev server.
  The link works only while this PC and these two processes run, and it changes at every start.
.PARAMETER Tunnel
  cloudflared (default) or ssh (fallback: ssh -R to localhost.run).
#>
param(
    [Parameter(Mandatory)][ValidateSet('start', 'stop', 'status')][string]$Action,
    [ValidateSet('cloudflared', 'ssh')][string]$Tunnel = 'cloudflared',
    [int]$Port = 5380,
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$home_ = Join-Path $env:LOCALAPPDATA 'LeaderPreview'
$tools = Join-Path $home_ 'tools'
$appDir = Join-Path $home_ 'app'
$dataDir = Join-Path $home_ 'data'
$logDir = Join-Path $home_ 'logs'
$stateFile = Join-Path $home_ 'state.json'
$cfExe = Join-Path $tools 'cloudflared.exe'

function Read-State { if (Test-Path $stateFile) { Get-Content $stateFile -Raw | ConvertFrom-Json } else { $null } }
function Test-Pid($id, $name) { if (-not $id) { return $false }; $p = Get-Process -Id $id -ErrorAction SilentlyContinue; return ($null -ne $p -and $p.ProcessName -like $name) }
function Stop-Pid($id, $name) { if (Test-Pid $id $name) { Stop-Process -Id $id -Force } }

function Get-PublicStatus($url) {
    if (-not $url) { return 'n/a' }
    try { (curl.exe -s -o NUL -m 15 -w '%{http_code}' "$url/health") } catch { 'error' }
}

function Install-Cloudflared {
    if (Test-Path $cfExe) { return }
    New-Item -ItemType Directory -Force $tools | Out-Null
    Write-Host 'Downloading cloudflared (official GitHub release) ...'
    $rel = Invoke-RestMethod 'https://api.github.com/repos/cloudflare/cloudflared/releases/latest' -Headers @{ 'User-Agent' = 'leader-preview' }
    $asset = $rel.assets | Where-Object name -eq 'cloudflared-windows-amd64.exe'
    if (-not $asset) { throw 'cloudflared windows-amd64 asset not found' }
    $expected = ($asset.digest -replace '^sha256:', '').ToLowerInvariant()
    $tmp = Join-Path $tools 'cloudflared.download'
    Invoke-WebRequest $asset.browser_download_url -OutFile $tmp -UseBasicParsing
    $actual = (Get-FileHash $tmp -Algorithm SHA256).Hash.ToLowerInvariant()
    if (-not $expected -or $actual -ne $expected) { Remove-Item $tmp -Force; throw "cloudflared SHA256 mismatch (expected $expected, got $actual)" }
    Move-Item $tmp $cfExe -Force
    Write-Host "cloudflared $($rel.tag_name) verified (SHA256 $actual)"
}

function Read-UserSecrets {
    $map = @{}
    $lines = dotnet user-secrets list --project (Join-Path $root 'src\PropertySite.Api') 2>$null
    foreach ($l in $lines) { $i = $l.IndexOf(' = '); if ($i -gt 0) { $map[$l.Substring(0, $i)] = $l.Substring($i + 3) } }
    $map
}

function Wait-TunnelUrl($logFiles, $pattern, [int]$seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        foreach ($f in $logFiles) {
            if (Test-Path $f) {
                $text = Get-Content $f -Raw -ErrorAction SilentlyContinue
                if ($text) {
                    $m = [regex]::Matches($text, $pattern) | Where-Object { $_.Value -notmatch '//(api|admin)\.' } | Select-Object -First 1
                    if ($m) { return $m.Value }
                }
            }
        }
        Start-Sleep -Milliseconds 700
    }
    return $null
}

switch ($Action) {
    'stop' {
        $s = Read-State
        if ($s) { Stop-Pid $s.appPid 'dotnet'; Stop-Pid $s.tunnelPid 'cloudflared'; Stop-Pid $s.tunnelPid 'ssh'; Remove-Item $stateFile -Force }
        Write-Host 'Preview stopped.'
    }
    'status' {
        $s = Read-State
        if (-not $s) { Write-Host 'Preview is not running.'; break }
        Write-Host ("App    : {0} (pid {1})" -f $(if (Test-Pid $s.appPid 'dotnet') { 'running' } else { 'DOWN' }), $s.appPid)
        Write-Host ("Tunnel : {0} (pid {1})" -f $(if ((Test-Pid $s.tunnelPid 'cloudflared') -or (Test-Pid $s.tunnelPid 'ssh')) { 'running' } else { 'DOWN' }), $s.tunnelPid)
        Write-Host "URL    : $($s.url)"
        Write-Host "Public /health -> HTTP $(Get-PublicStatus $s.url)"
    }
    'start' {
        if (Read-State) { & $PSCommandPath -Action stop | Out-Null }
        $busy = Get-NetTCPConnection -State Listen -LocalPort $Port -ErrorAction SilentlyContinue
        if ($busy) { throw "Port $Port is already in use." }
        foreach ($d in $home_, $logDir, $dataDir) { New-Item -ItemType Directory -Force $d | Out-Null }

        if (-not $SkipBuild -or -not (Test-Path (Join-Path $appDir 'PropertySite.Api.dll'))) {
            Write-Host 'Building the Release version ...'
            Push-Location (Join-Path $root 'web'); try { npm.cmd run build | Out-Null; if ($LASTEXITCODE) { throw 'web build failed' } } finally { Pop-Location }
            if (Test-Path $appDir) { Remove-Item $appDir -Recurse -Force }
            dotnet publish (Join-Path $root 'src\PropertySite.Api') -c Release -o $appDir --nologo -v q | Out-Null
            if ($LASTEXITCODE) { throw 'dotnet publish failed' }
            Copy-Item (Join-Path $root 'web\dist') (Join-Path $appDir 'wwwroot') -Recurse -Force
        }

        # Start the tunnel first: the address is only known afterwards, and AllowedHosts must name it.
        $tunLog = Join-Path $logDir 'tunnel.log'
        $tunErr = Join-Path $logDir 'tunnel.err.log'
        Remove-Item $tunLog, $tunErr -ErrorAction SilentlyContinue
        $url = $null; $tunnelProc = $null
        if ($Tunnel -eq 'cloudflared') {
            Install-Cloudflared
            $tunnelProc = Start-Process $cfExe -ArgumentList 'tunnel', '--no-autoupdate', '--url', "http://127.0.0.1:$Port" -WindowStyle Hidden -PassThru `
                -RedirectStandardOutput $tunLog -RedirectStandardError $tunErr
            $url = Wait-TunnelUrl @($tunErr, $tunLog) 'https://[a-z0-9-]+\.trycloudflare\.com' 60
        }
        if (-not $url) {
            if ($tunnelProc) { Stop-Pid $tunnelProc.Id 'cloudflared'; Write-Host 'cloudflared gave no address, trying the ssh fallback (localhost.run) ...' }
            $tunnelProc = Start-Process ssh -ArgumentList '-o', 'StrictHostKeyChecking=accept-new', '-o', 'ServerAliveInterval=30', '-R', "80:127.0.0.1:$Port", 'nokey@localhost.run' `
                -WindowStyle Hidden -PassThru -RedirectStandardOutput $tunLog -RedirectStandardError $tunErr
            $url = Wait-TunnelUrl @($tunLog, $tunErr) 'https://[a-z0-9-]+\.lhr\.life' 45
        }
        if (-not $url) { if ($tunnelProc) { Stop-Process -Id $tunnelProc.Id -Force }; throw 'No tunnel address could be obtained.' }
        $hostName = ([uri]$url).Host

        $secrets = Read-UserSecrets
        # The child inherits this script's environment; nothing is printed and the script process ends right after.
        $env:ASPNETCORE_URLS = "http://127.0.0.1:$Port"
        $env:ASPNETCORE_ENVIRONMENT = 'Production'
        $env:AllowedHosts = $hostName
        $env:Storage__DataPath = $dataDir
        $env:Site__PreviewReadOnly = 'true'
        $env:Mail__Mode = 'Off'
        $env:Mail__RedirectAllTo = ''
        $env:Mail__PublicSiteUrl = $url
        $env:Admin__PasswordHash = ''
        $env:Admin__Password = ''
        $env:Admin__ApiKey = ''
        $env:Feed__Source = 'Sftp'
        $env:Feed__Sftp__DeleteRemoteAfterProcessing = 'false'
        if ($secrets['Feed:Sftp:Username']) { $env:Feed__Sftp__Username = $secrets['Feed:Sftp:Username'] }
        if ($secrets['Feed:Sftp:Password']) { $env:Feed__Sftp__Password = $secrets['Feed:Sftp:Password'] }
        $secrets = $null

        $appProc = Start-Process dotnet -ArgumentList 'PropertySite.Api.dll' -WorkingDirectory $appDir -WindowStyle Hidden -PassThru `
            -RedirectStandardOutput (Join-Path $logDir 'app.log') -RedirectStandardError (Join-Path $logDir 'app.err.log')
        foreach ($n in 'Feed__Sftp__Username', 'Feed__Sftp__Password', 'Admin__Password') { Remove-Item "Env:$n" -ErrorAction SilentlyContinue }

        @{ appPid = $appProc.Id; tunnelPid = $tunnelProc.Id; url = $url; port = $Port; started = (Get-Date).ToString('s') } | ConvertTo-Json | Set-Content $stateFile

        $ok = $false
        for ($i = 0; $i -lt 60; $i++) {
            if (curl.exe -s -o NUL -m 3 -w '%{http_code}' -H "Host: $hostName" "http://127.0.0.1:$Port/health" 2>$null | Select-String '^200$') { $ok = $true; break }
            Start-Sleep -Seconds 1
        }
        if (-not $ok) { throw "The app did not become healthy; see $logDir\app.err.log" }
        Write-Host ''
        Write-Host "Public preview (read-only): $url" -ForegroundColor Green
        Write-Host 'Works only while this PC and these processes run; the address changes at every start. Stop with: scripts\preview-public.ps1 stop'
    }
}
