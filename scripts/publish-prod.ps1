<#
  Publishes the app to the production host (monsterasp site116128) with the Web Deploy profile, from the command line.
  Origin: BeautifulDayRealty scripts/publish-prod.ps1, copied once; profile, project and password file changed. Owned here.

  Why this exists: Visual Studio keeps the Web Deploy password encrypted in
  Properties\PublishProfiles\*.pubxml.user, which only Visual Studio can decrypt. `dotnet publish` cannot read
  it and gets 401 Unauthorized, so the password is asked for here instead. It is never written to disk
  and never put on the command line (it is passed to MSBuild through an environment variable for this
  one process, then cleared).

  Run it yourself in a terminal from the repository root:  .\scripts\publish-prod.ps1
  The password is the Web Deploy password from the monsterasp panel (Deploy page) for site116128.
  Run the database script (.local\schema.sql) BEFORE publishing; see docs\DEPLOYMENT_RUNBOOK.md.
#>
[CmdletBinding()]
param(
    [string]$Profile = 'ListingSearch-WebDeploy',
    [string]$Configuration = 'Release',
    [switch]$Prompt,   # ignore a saved password and ask
    [switch]$SkipSchemaCheck   # publish even if .local\schema.sql is older than the newest migration
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src/ListingSearch.Web/ListingSearch.Web.csproj'
if (-not (Test-Path $project)) { throw "Project not found: $project" }
if (-not (Test-Path (Join-Path $root 'src/ListingSearch.Web/appsettings.Production.json'))) { throw 'appsettings.Production.json is missing; it is published from your machine.' }

if (-not $SkipSchemaCheck) {
    $schema = Join-Path $root '.local\schema.sql'
    $newest = Get-ChildItem (Join-Path $root 'src/ListingSearch.Web/Migrations') -File | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
    if (-not (Test-Path $schema) -or ($newest -and (Get-Item $schema).LastWriteTimeUtc -lt $newest.LastWriteTimeUtc)) {
        throw 'Run scripts\make-schema.ps1 and import .local\schema.sql in the panel first.'
    }
}

$saved = Join-Path $env:LOCALAPPDATA 'RealEstateMLS\deploy.cred'
if (-not $Prompt -and (Test-Path $saved)) {
    try { $secure = (Get-Content $saved -Raw).Trim() | ConvertTo-SecureString; Write-Host 'Using the saved Web Deploy password (scripts\save-deploy-password.ps1).' }
    catch { Write-Host 'The saved password could not be read; asking instead.'; $secure = $null }
}
if (-not $secure) { $secure = Read-Host 'Web Deploy password for site116128 (monsterasp panel, Deploy page)' -AsSecureString }
$bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
try {
    $env:Password = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr)
    Write-Host "Publishing profile '$Profile' ($Configuration)..."
    dotnet publish $project -c $Configuration "-p:PublishProfile=$Profile"
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE (401 = wrong Web Deploy password or user)." }
    Write-Host 'Publish finished. Smoke-test the site (docs\DEPLOYMENT_RUNBOOK.md, section 3).'
}
finally {
    Remove-Item Env:\Password -ErrorAction SilentlyContinue
    [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
}
