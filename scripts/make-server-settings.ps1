<#
  Builds the server's appsettings.Local.json with the Spark token merged in (L10-S, decision S9). PowerShell 7.

  Run it yourself:   .\scripts\make-server-settings.ps1
    -ServerFile  the copy of the server's appsettings.Local.json you downloaded (default: Downloads)
    -Prompt      type the Spark token at a hidden prompt instead of keeping the one already in the server file (or reading user-secrets)
    -Remove      take the token key out of the file instead of adding it (token withdrawn)

  Why: the server file is loaded with reloadOnChange, and a hand edit that leaves malformed JSON can blank the connection string.
  This script keeps every other key, writes valid JSON to .local\server\appsettings.Local.json (git-ignored), reads it back to check it,
  and never prints the token.
#>
[CmdletBinding()]
param(
    [string]$ServerFile = (Join-Path $HOME 'Downloads\appsettings.Local.json'),
    [switch]$Prompt,
    [switch]$Remove
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\ListingSearch.Web\ListingSearch.Web.csproj'

if (-not (Test-Path $ServerFile)) { Write-Host "Not found: $ServerFile. Download appsettings.Local.json from the site's main folder first."; return }
try { $settings = Get-Content $ServerFile -Raw | ConvertFrom-Json -AsHashtable }
catch { Write-Host "That file is not valid JSON: $ServerFile. Nothing written."; return }
if (-not $settings -or -not $settings.ContainsKey('ConnectionStrings') -or -not $settings['ConnectionStrings'].ContainsKey('Default') -or [string]::IsNullOrWhiteSpace($settings['ConnectionStrings']['Default'])) {
    Write-Host 'That file has no ConnectionStrings.Default. It does not look like the server file. Nothing written.'; return
}

if ($Remove) {
    if ($settings.ContainsKey('Sources') -and $settings['Sources'].ContainsKey('roam')) {
        $settings['Sources']['roam'].Remove('AccessToken')
        if ($settings['Sources']['roam'].Count -eq 0) { $settings['Sources'].Remove('roam') }
        if ($settings['Sources'].Count -eq 0) { $settings.Remove('Sources') }
    }
}
else {
    $token = $null
    # Keep the token already in the server file (20 characters or more) unless -Prompt was given.
    if (-not $Prompt -and $settings.ContainsKey('Sources') -and $settings['Sources'] -is [System.Collections.IDictionary] -and $settings['Sources'].ContainsKey('roam') -and $settings['Sources']['roam'] -is [System.Collections.IDictionary] -and "$($settings['Sources']['roam']['AccessToken'])".Length -ge 20) {
        $token = "$($settings['Sources']['roam']['AccessToken'])"
    }
    if (-not $token -and -not $Prompt) {
        $line = dotnet user-secrets list --project $project | Where-Object { $_ -like 'Sources:roam:AccessToken*' } | Select-Object -First 1
        if ($line) { $token = ($line -replace '^[^=]*=', '').Trim() }
        $line = $null
    }
    if (-not $token) {
        $secure = Read-Host 'Spark Access Token' -AsSecureString
        $token = [System.Net.NetworkCredential]::new('', $secure).Password.Trim()
    }
    if (-not $token -or $token.Length -lt 20) { Write-Host 'That token looks too short (under 20 characters). Nothing written.'; return }
    if (-not $settings.ContainsKey('Sources')) { $settings['Sources'] = @{} }
    if (-not $settings['Sources'].ContainsKey('roam')) { $settings['Sources']['roam'] = @{} }
    $settings['Sources']['roam']['AccessToken'] = $token
    $token = $null
}


# L10-A: the listing-area settings key. Keep the one already in the server file; otherwise make a new random one. Never printed.
$settingsToken = $null
$leadToken = $null
if ($settings.ContainsKey('Internal') -and $settings['Internal'] -is [System.Collections.IDictionary] -and $settings['Internal'].ContainsKey('SettingsToken') -and "$($settings['Internal']['SettingsToken'])".Length -ge 32) {
    $settingsToken = "$($settings['Internal']['SettingsToken'])"
}
else {
    $bytes = New-Object byte[] 48
    [System.Security.Cryptography.RandomNumberGenerator]::Fill($bytes)
    $settingsToken = ([Convert]::ToBase64String($bytes) -replace '[+/=]', '').Substring(0, 48)
    $bytes = $null
    if (-not $settings.ContainsKey('Internal') -or $settings['Internal'] -isnot [System.Collections.IDictionary]) { $settings['Internal'] = @{} }
    $settings['Internal']['SettingsToken'] = $settingsToken
}

# L8: the key for listing inquiries sent to the Beautiful Day Realty site (Leads:beautifulday:Token here, Leads:IntakeToken there). Keep the one already in the file; otherwise make a new random one. Never printed.
$leadToken = $null
if ($settings.ContainsKey('Leads') -and $settings['Leads'] -is [System.Collections.IDictionary] -and $settings['Leads'].ContainsKey('beautifulday') -and $settings['Leads']['beautifulday'] -is [System.Collections.IDictionary] -and "$($settings['Leads']['beautifulday']['Token'])".Length -ge 32) {
    $leadToken = "$($settings['Leads']['beautifulday']['Token'])"
}
else {
    $bytes = New-Object byte[] 48
    [System.Security.Cryptography.RandomNumberGenerator]::Fill($bytes)
    $leadToken = ([Convert]::ToBase64String($bytes) -replace '[+/=]', '').Substring(0, 48)
    $bytes = $null
    if (-not $settings.ContainsKey('Leads') -or $settings['Leads'] -isnot [System.Collections.IDictionary]) { $settings['Leads'] = @{} }
    if (-not $settings['Leads'].ContainsKey('beautifulday') -or $settings['Leads']['beautifulday'] -isnot [System.Collections.IDictionary]) { $settings['Leads']['beautifulday'] = @{} }
    $settings['Leads']['beautifulday']['Token'] = $leadToken
}

$outDir = Join-Path $root '.local\server'
$out = Join-Path $outDir 'appsettings.Local.json'
New-Item -ItemType Directory -Force $outDir | Out-Null
$json = $settings | ConvertTo-Json -Depth 10
[System.IO.File]::WriteAllText($out, $json, (New-Object System.Text.UTF8Encoding($false)))
$json = $null

try { $check = Get-Content $out -Raw | ConvertFrom-Json -AsHashtable }
catch { Remove-Item $out -Force; throw 'The file written could not be read back. It was deleted.' }
if (-not $check.ContainsKey('ConnectionStrings')) { Remove-Item $out -Force; throw 'The file written lost its connection string. It was deleted.' }

if (-not $Remove) {
    # The matching key for the BeautifulDayRealty admin (Search:SettingsToken), written beside the server file; upload it as that site's appsettings.Local.json content.
    $bdr = [ordered]@{ Search = [ordered]@{ ApiBaseUrl = 'https://search.beautifuldayrealty.com'; SettingsToken = $settingsToken }; Leads = [ordered]@{ IntakeToken = $leadToken } }
    $bdrOut = Join-Path $outDir 'bdr-search-settings.json'
    [System.IO.File]::WriteAllText($bdrOut, ($bdr | ConvertTo-Json -Depth 5), (New-Object System.Text.UTF8Encoding($false)))
    $bdr = $null
    Write-Host "Wrote $bdrOut (merge its Search and Leads sections into the Beautiful Day Realty site's appsettings.Local.json)"
}
$settingsToken = $null
$leadToken = $null

Write-Host "Wrote $out"
Write-Host ('Top-level keys: ' + (($check.Keys | Sort-Object) -join ', '))
Write-Host 'Upload this file to the site root, replacing the old one. Then delete the copy in Downloads.'
