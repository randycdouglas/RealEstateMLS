<#
Writes the 24 placeholder photos for the sample listings (LS 5.4) to src/ListingSearch.Web/wwwroot/sample/.
Six scenes (four houses, a lot, a camp on pilings), each in four tints, each a small SVG under 4 KB, 4:3,
stamped "Sample". Nothing is downloaded and no photograph is used. The output is committed; run this only to regenerate it.
#>
$ErrorActionPreference = 'Stop'
$out = Join-Path (Join-Path (Join-Path (Join-Path $PSScriptRoot '..') 'src') 'ListingSearch.Web') 'wwwroot/sample'
New-Item -ItemType Directory -Force $out | Out-Null

# Tints a to d: sky, ground, wall, roof, accent
$tints = @{
  a = @{ sky = '#BFDDF0'; ground = '#7DAA6B'; wall = '#F1E6D2'; roof = '#8A4B38'; accent = '#3E6E8E' }
  b = @{ sky = '#F6D9B8'; ground = '#9BAF6A'; wall = '#E8EEF2'; roof = '#4F5D75'; accent = '#B5651D' }
  c = @{ sky = '#D7E3EE'; ground = '#6F9C7A'; wall = '#F4D9C6'; roof = '#5E4B56'; accent = '#2F6F6A' }
  d = @{ sky = '#E8E2F3'; ground = '#A8B77A'; wall = '#DDE8D2'; roof = '#7A3E3E'; accent = '#6A4C93' }
}

function Scene($name, $t) {
  switch ($name) {
    'house-01' {
      return "<rect x=`"250`" y=`"300`" width=`"300`" height=`"170`" fill=`"$($t.wall)`"/><polygon points=`"230,300 400,190 570,300`" fill=`"$($t.roof)`"/><rect x=`"375`" y=`"380`" width=`"50`" height=`"90`" fill=`"$($t.accent)`"/><rect x=`"280`" y=`"340`" width=`"60`" height=`"50`" fill=`"$($t.sky)`"/><rect x=`"460`" y=`"340`" width=`"60`" height=`"50`" fill=`"$($t.sky)`"/>"
    }
    'house-02' {
      return "<rect x=`"180`" y=`"310`" width=`"280`" height=`"160`" fill=`"$($t.wall)`"/><polygon points=`"160,310 320,210 480,310`" fill=`"$($t.roof)`"/><rect x=`"460`" y=`"350`" width=`"170`" height=`"120`" fill=`"$($t.wall)`"/><polygon points=`"450,350 545,290 640,350`" fill=`"$($t.roof)`"/><rect x=`"490`" y=`"390`" width=`"110`" height=`"80`" fill=`"$($t.accent)`"/><rect x=`"290`" y=`"390`" width=`"50`" height=`"80`" fill=`"$($t.accent)`"/>"
    }
    'house-03' {
      return "<rect x=`"270`" y=`"230`" width=`"260`" height=`"240`" fill=`"$($t.wall)`"/><rect x=`"250`" y=`"215`" width=`"300`" height=`"25`" fill=`"$($t.roof)`"/><rect x=`"300`" y=`"260`" width=`"50`" height=`"60`" fill=`"$($t.sky)`"/><rect x=`"450`" y=`"260`" width=`"50`" height=`"60`" fill=`"$($t.sky)`"/><rect x=`"300`" y=`"370`" width=`"50`" height=`"60`" fill=`"$($t.sky)`"/><rect x=`"375`" y=`"380`" width=`"50`" height=`"90`" fill=`"$($t.accent)`"/>"
    }
    'house-04' {
      return "<rect x=`"150`" y=`"320`" width=`"500`" height=`"150`" fill=`"$($t.wall)`"/><polygon points=`"130,320 400,230 670,320`" fill=`"$($t.roof)`"/><rect x=`"150`" y=`"430`" width=`"500`" height=`"14`" fill=`"$($t.accent)`"/><rect x=`"190`" y=`"350`" width=`"70`" height=`"55`" fill=`"$($t.sky)`"/><rect x=`"540`" y=`"350`" width=`"70`" height=`"55`" fill=`"$($t.sky)`"/><rect x=`"370`" y=`"365`" width=`"60`" height=`"65`" fill=`"$($t.accent)`"/>"
    }
    'lot' {
      return "<rect x=`"120`" y=`"405`" width=`"560`" height=`"8`" fill=`"$($t.roof)`"/><rect x=`"120`" y=`"385`" width=`"8`" height=`"40`" fill=`"$($t.roof)`"/><rect x=`"672`" y=`"385`" width=`"8`" height=`"40`" fill=`"$($t.roof)`"/><rect x=`"390`" y=`"310`" width=`"20`" height=`"110`" fill=`"$($t.roof)`"/><circle cx=`"400`" cy=`"290`" r=`"70`" fill=`"$($t.accent)`"/>"
    }
    default {
      # camp on pilings over water
      return "<rect x=`"0`" y=`"430`" width=`"800`" height=`"170`" fill=`"$($t.accent)`"/><rect x=`"230`" y=`"330`" width=`"340`" height=`"20`" fill=`"$($t.roof)`"/><rect x=`"250`" y=`"350`" width=`"12`" height=`"110`" fill=`"$($t.roof)`"/><rect x=`"350`" y=`"350`" width=`"12`" height=`"110`" fill=`"$($t.roof)`"/><rect x=`"450`" y=`"350`" width=`"12`" height=`"110`" fill=`"$($t.roof)`"/><rect x=`"540`" y=`"350`" width=`"12`" height=`"110`" fill=`"$($t.roof)`"/><rect x=`"260`" y=`"250`" width=`"280`" height=`"80`" fill=`"$($t.wall)`"/><polygon points=`"240,250 400,180 560,250`" fill=`"$($t.roof)`"/><rect x=`"380`" y=`"270`" width=`"40`" height=`"60`" fill=`"$($t.sky)`"/>"
    }
  }
}

foreach ($scene in 'house-01', 'house-02', 'house-03', 'house-04', 'lot', 'camp') {
  foreach ($key in 'a', 'b', 'c', 'd') {
    $t = $tints[$key]
    $ground = if ($scene -eq 'camp') { '' } else { "<rect y=`"420`" width=`"800`" height=`"180`" fill=`"$($t.ground)`"/>" }
    $svg = "<svg xmlns=`"http://www.w3.org/2000/svg`" viewBox=`"0 0 800 600`" width=`"800`" height=`"600`" role=`"img`" aria-label=`"Sample photo placeholder`"><title>Sample photo placeholder</title><rect width=`"800`" height=`"600`" fill=`"$($t.sky)`"/>$ground$(Scene $scene $t)<g transform=`"rotate(-18 400 300)`"><text x=`"400`" y=`"330`" font-family=`"sans-serif`" font-size=`"110`" font-weight=`"700`" text-anchor=`"middle`" fill=`"#ffffff`" fill-opacity=`"0.6`" stroke=`"#000000`" stroke-opacity=`"0.4`" stroke-width=`"2`">Sample</text></g></svg>"
    $file = Join-Path $out "$scene-$key.svg"
    [System.IO.File]::WriteAllText($file, $svg + "`n", (New-Object System.Text.UTF8Encoding($false)))
  }
}
Write-Output "Wrote $((Get-ChildItem $out -Filter *.svg).Count) files to $out"
