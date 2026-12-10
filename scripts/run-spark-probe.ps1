<#
  Runs the Spark feed probe (BUILD_SLICES L17 step 1) on this PC. It makes four read-only requests
  (the feed's field list, one page of listings, one page of listing keys, one page of open houses)
  and writes what came back under .local\spark-probe\ (git-ignored), with a plain-text summary
  (0-summary.txt) that answers the open questions in LISTING_SEARCH_DESIGN.md section 5.5.

  Run it yourself:   .\scripts\run-spark-probe.ps1

  It needs the token saved first (.\scripts\save-spark-token.ps1) and refuses to run without it.
  It reads the token from the same user-secrets store, never prints or saves it, and only talks to
  sparkapi.com. Optional: -SinceHours 24 asks for a recent window instead of the first page of everything.
#>
[CmdletBinding()]
param([int]$SinceHours = 0)

$project = Join-Path $PSScriptRoot '..\src\ListingSearch.Web\ListingSearch.Web.csproj'
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$extra = @()
if ($SinceHours -gt 0) { $extra = @('--since-hours', "$SinceHours") }
dotnet run --project $project --no-launch-profile -- probe-spark @extra
exit $LASTEXITCODE
