<#
 Stores the real email (SMTP) settings in .NET user-secrets for src/PropertySite.Api.
 Nothing is written to git or printed. Run:
   powershell -NoProfile -ExecutionPolicy Bypass -File scripts\set-mail-secrets.ps1
 Then restart the API and use "Send test email" on /admin.
#>
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot '..\src\PropertySite.Api'

$user = Read-Host 'SMTP username (the full Gmail address, or your mail account)'
$secure = Read-Host 'SMTP password (for Gmail: the 16-character App Password)' -AsSecureString
$test = Read-Host 'Test recipient - all mail is redirected here until you clear it (leave empty for no redirect)'
$host_ = Read-Host 'SMTP host [smtp.gmail.com]'
if (-not $host_) { $host_ = 'smtp.gmail.com' }
$port = Read-Host 'SMTP port [587]'
if (-not $port) { $port = '587' }

$bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
try { $plain = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr) } finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
$plain = $plain -replace '\s', ''   # Google shows app passwords in groups of four

function Set-Secret($k, $v) { & dotnet user-secrets set $k $v --project $project | Out-Null; if ($LASTEXITCODE -ne 0) { throw "Could not set $k" } }

Set-Secret 'Mail:Mode' 'Smtp'
Set-Secret 'Mail:Smtp:Host' $host_
Set-Secret 'Mail:Smtp:Port' $port
Set-Secret 'Mail:Smtp:Security' $(if ($port -eq '465') { 'SslOnConnect' } else { 'StartTls' })
Set-Secret 'Mail:Smtp:Username' $user
Set-Secret 'Mail:Smtp:Password' $plain
Set-Secret 'Mail:FromAddress' $user
if ($test) { Set-Secret 'Mail:RedirectAllTo' $test } else { & dotnet user-secrets remove 'Mail:RedirectAllTo' --project $project | Out-Null }
$plain = $null

Write-Host 'Saved to user-secrets (not in git). Restart the API, open /admin and click "Send test email".'
