<#
Generates .local/schema.sql: the idempotent EF Core migration script, UTF-8 without BOM
(the monsterasp SQL importer rejects a leading BOM). Run from anywhere; import the file in the panel.
Does not touch any database.
Origin: BeautifulDayRealty scripts/make-schema.ps1 (commit 342e38c), copied once; paths changed. Owned here.
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src/ListingSearch.Web/ListingSearch.Web.csproj'
$outDir = Join-Path $root '.local'
$out = Join-Path $outDir 'schema.sql'
New-Item -ItemType Directory -Force $outDir | Out-Null

dotnet ef migrations script --idempotent --project $project --startup-project $project --output $out
if ($LASTEXITCODE -ne 0) { throw "dotnet ef failed (exit $LASTEXITCODE). Run 'dotnet tool restore' or install dotnet-ef." }

# Rewrite as UTF-8 without BOM.
$text = [System.IO.File]::ReadAllText($out)
[System.IO.File]::WriteAllText($out, $text.TrimStart([char]0xFEFF), (New-Object System.Text.UTF8Encoding($false)))

$b = [System.IO.File]::ReadAllBytes($out)
if ($b.Length -ge 3 -and $b[0] -eq 0xEF -and $b[1] -eq 0xBB -and $b[2] -eq 0xBF) { throw 'BOM still present.' }
"Wrote $out ($($b.Length) bytes, no BOM)."
