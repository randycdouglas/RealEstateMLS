<#
  One-time setup: saves the Spark (ROAM IDX) access token for development on this PC.

  Run it yourself:   .\scripts\save-spark-token.ps1      (to delete it again: add -Remove)

  Where it goes: .NET user-secrets for ListingSearch.Web (in %APPDATA%\Microsoft\UserSecrets), OUTSIDE
  the repository, never committed, under the key Sources:roam:AccessToken. The token is typed at a
  hidden prompt, so it never lands in shell history, chat or a tracked file.
  The live server gets its own copy in appsettings.Local.json on site116128 (never here).
#>
[CmdletBinding()]
param([switch]$Remove)

$project = Join-Path $PSScriptRoot '..\src\ListingSearch.Web\ListingSearch.Web.csproj'
if ($Remove) { dotnet user-secrets remove 'Sources:roam:AccessToken' --project $project | Out-Null; Write-Host 'Spark token removed.'; return }

$secure = Read-Host 'Spark Access Token (from the "Data Plan Subscription Approval" email)' -AsSecureString
$token = [System.Net.NetworkCredential]::new('', $secure).Password.Trim()
if ($token.Length -lt 20) { Write-Host 'That looks too short. Nothing saved.'; return }
@{ 'Sources:roam:AccessToken' = $token } | ConvertTo-Json -Compress | dotnet user-secrets set --project $project | Out-Null
$token = $null
Write-Host 'Saved. Tell Claude "token saved".'
