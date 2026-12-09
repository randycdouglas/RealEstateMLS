<#
  One-time setup: saves the Web Deploy password for site116128 so publishing no longer asks for it.
  Origin: BeautifulDayRealty scripts/save-deploy-password.ps1, copied once; the folder changed so this site's password never mixes with the brokerage site's. Owned here.

  Run it yourself, once:   .\scripts\save-deploy-password.ps1      (to delete it again: add -Remove)

  Where it goes: %LOCALAPPDATA%\RealEstateMLS\deploy.cred, OUTSIDE the repository (never committed).
  It is encrypted with Windows DPAPI, so only YOUR Windows account on THIS PC can read it. A copy of the
  file on another PC or user is useless. Anyone signed in as you on this PC (or malware running as you)
  could use it, and the password can only publish to this one site. If you suspect it leaked, change the
  Web Deploy password in the monsterasp panel and run this script again.
#>
[CmdletBinding()]
param([switch]$Remove)

$dir = Join-Path $env:LOCALAPPDATA 'RealEstateMLS'
$file = Join-Path $dir 'deploy.cred'
if ($Remove) { Remove-Item $file -ErrorAction SilentlyContinue; Write-Host 'Saved password removed.'; return }

$secure = Read-Host 'Web Deploy password for site116128 (monsterasp panel, Deploy page)' -AsSecureString
New-Item -ItemType Directory -Force $dir | Out-Null
$secure | ConvertFrom-SecureString | Set-Content -Path $file -Encoding ascii
Write-Host "Saved (encrypted for your Windows account) to $file"
