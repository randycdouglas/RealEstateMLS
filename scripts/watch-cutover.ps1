<#
  Watches the live site until the real ROAM listings show (L10-S). PowerShell 7.

  Run it yourself:   .\scripts\watch-cutover.ps1          (-TimeoutMinutes 60 by default)
  Every 60 seconds it requests /healthz and the search page, and prints the time, the status codes, whether the sample banner is still there and whether listing cards are present.
  Exits 0 when the banner is gone and cards are present; exits 1 after the timeout. It sends no credentials.
#>
[CmdletBinding()]
param([int]$TimeoutMinutes = 60)

$base = 'https://site116128.siteasp.net'
$deadline = (Get-Date).AddMinutes($TimeoutMinutes)
while ($true) {
    $health = $null; $search = $null; $banner = $false; $cards = $false
    try { $health = (Invoke-WebRequest "$base/healthz" -TimeoutSec 60 -SkipHttpErrorCheck).StatusCode } catch { $health = 'error' }
    try {
        $page = Invoke-WebRequest "$base/search?account=beautifulday" -TimeoutSec 60 -SkipHttpErrorCheck
        $search = $page.StatusCode
        $banner = $page.Content.Contains('class="sample-banner"')
        $cards = $page.Content.Contains('class="listing-card"')
    }
    catch { $search = 'error' }
    Write-Host ("{0:HH:mm:ss}  healthz {1}  search {2}  sample banner: {3}  listing cards: {4}" -f (Get-Date), $health, $search, ($banner ? 'yes' : 'no'), ($cards ? 'yes' : 'no'))
    if (-not $banner -and $cards) { Write-Host 'The real listings are showing.'; exit 0 }
    if ((Get-Date) -ge $deadline) { Write-Host "Still not switched after $TimeoutMinutes minutes."; exit 1 }
    Start-Sleep -Seconds 60
}
