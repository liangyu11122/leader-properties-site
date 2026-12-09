<#
.SYNOPSIS
  Runs every automated check: dotnet tests, web lint + typecheck/build, Vitest, Playwright.
  Exits non-zero if any step fails. Never touches the running dev site (5173/5274):
  Playwright starts its own API (5290) and Vite (5291) with temp data.
.PARAMETER SkipE2E
  Skip the Playwright browser tests (the slowest step).
.PARAMETER Project
  Optional Playwright project(s), e.g. chromium (default: all three browsers).
#>
param(
    [switch]$SkipE2E,
    [string[]]$Project
)

$ErrorActionPreference = 'Continue'
$root = Split-Path -Parent $PSScriptRoot
$web = Join-Path $root 'web'
$results = New-Object System.Collections.Generic.List[object]

function Invoke-Step {
    param([string]$Name, [string]$Dir, [scriptblock]$Command, [string]$CountPattern)
    Write-Host "`n=== $Name ===" -ForegroundColor Cyan
    $sw = [Diagnostics.Stopwatch]::StartNew()
    Push-Location $Dir
    try {
        $lines = & $Command 2>&1 | ForEach-Object { $s = "$_"; Write-Host $s; $s }
        $code = $LASTEXITCODE
    } finally { Pop-Location }
    $sw.Stop()
    $detail = ''
    if ($CountPattern) {
        $hit = $lines | Where-Object { $_ -cmatch $CountPattern } | Select-Object -Last 1
        if ($hit) { $detail = ($hit -replace '\x1b\[[0-9;]*m', '').Trim() }
    }
    $results.Add([pscustomobject]@{ Step = $Name; Ok = ($code -eq 0); Seconds = [int]$sw.Elapsed.TotalSeconds; Detail = $detail })
}

Invoke-Step 'dotnet test' $root { dotnet test tests\PropertySite.Tests } '(Passed!|Failed!)'
Invoke-Step 'web lint' $web { npm.cmd run lint } 'Found \d+ warning|Finished'
Invoke-Step 'web typecheck + build' $web { npm.cmd run build } 'built in'
Invoke-Step 'vitest' $web { npm.cmd test } 'Tests\s+\d+'

if ($SkipE2E) {
    Write-Host "`n(Playwright skipped: -SkipE2E)" -ForegroundColor Yellow
} else {
    $pwArgs = (@($Project) | Where-Object { $_ } | ForEach-Object { "--project=$_" }) -join ' '
    $pwCommand = [scriptblock]::Create("npx.cmd playwright test --reporter=list $pwArgs")
    Invoke-Step 'playwright' $web $pwCommand '\d+ passed'
}

Write-Host "`n=== Summary ===" -ForegroundColor Cyan
foreach ($r in $results) {
    $mark = if ($r.Ok) { 'PASS' } else { 'FAIL' }
    $colour = if ($r.Ok) { 'Green' } else { 'Red' }
    Write-Host ("{0}  {1,-22} {2,4}s  {3}" -f $mark, $r.Step, $r.Seconds, $r.Detail) -ForegroundColor $colour
}
$failed = @($results | Where-Object { -not $_.Ok })
if ($failed.Count -gt 0) {
    Write-Host "`n$($failed.Count) step(s) failed." -ForegroundColor Red
    exit 1
}
Write-Host "`nAll steps passed." -ForegroundColor Green
exit 0
