#requires -Version 7.0
<#
.SYNOPSIS
    Builds the unsigned Microsoft Store package (MSIX) into <root>\dist\store.
.DESCRIPTION
    1. Reads <Version> from src\Twindro.csproj and writes it (as major.minor.patch.0, the Store needs the 4th part = 0)
       into the Identity/@Version of src\Package.appxmanifest.
    2. Runs the opt-in Store build:  dotnet build -c Release -p:StoreBuild=true   (separate obj/bin under <root>\build\store,
       so the default unpackaged build used by the installer is never touched).
    3. Prints the .msixupload (what you upload in Partner Center) and the plain .msix, with sizes.
    The package is NOT signed on purpose: the Store signs it. Run store\make-assets.ps1 first if src\Assets\Store is missing.
#>
$ErrorActionPreference = 'Stop'

$Root      = Split-Path -Parent $PSScriptRoot
$SrcDir    = Join-Path $Root 'src'
$Csproj    = Join-Path $SrcDir 'Twindro.csproj'
$Manifest  = Join-Path $SrcDir 'Package.appxmanifest'
$StoreDist = Join-Path $Root 'dist\store'

# 1. Version
$csprojText = Get-Content -Raw -LiteralPath $Csproj
if ($csprojText -notmatch '<Version>\s*([^<\s]+)\s*</Version>') { throw "No <Version> element found in $Csproj" }
$parts = ($Matches[1] -replace '[-+].*$', '').Split('.')
if ($parts.Count -gt 3 -or ($parts | Where-Object { $_ -notmatch '^\d+$' })) { throw "Version '$($Matches[1])' must look like major.minor.patch" }
while ($parts.Count -lt 3) { $parts += '0' }
$Version     = $parts -join '.'
$StoreVersion = "$Version.0"
Write-Host "Twindro version: $Version  (package version $StoreVersion)"

$manifestText = Get-Content -Raw -LiteralPath $Manifest
$updated = [regex]::Replace($manifestText, '(<Identity\b[^>]*?\bVersion=")[^"]*(")', "`${1}$StoreVersion`${2}")
if ($updated -ne $manifestText) {
    [System.IO.File]::WriteAllText($Manifest, $updated, [System.Text.UTF8Encoding]::new($false))
    Write-Host "Updated Package.appxmanifest Identity Version -> $StoreVersion"
}

# Assets are generated, not hand-made.
if (-not (Test-Path -LiteralPath (Join-Path $SrcDir 'Assets\Store\Square150x150Logo.scale-100.png'))) {
    Write-Host 'Store assets missing, generating them...'
    & (Join-Path $PSScriptRoot 'make-assets.ps1')
}

# 2. Build (the old package folder is removed so only the new package is left)
if (Test-Path -LiteralPath $StoreDist) { Remove-Item -LiteralPath $StoreDist -Recurse -Force }
Write-Host 'Building the Store package (dotnet build -c Release -p:StoreBuild=true)...'
Push-Location $SrcDir
try {
    & dotnet build -c Release -p:StoreBuild=true
    if ($LASTEXITCODE -ne 0) { Write-Error "dotnet build failed with exit code $LASTEXITCODE"; exit 1 }
}
finally { Pop-Location }

# 3. Report
$upload = Get-ChildItem -LiteralPath $StoreDist -Filter '*.msixupload' -ErrorAction SilentlyContinue | Select-Object -First 1
$msix   = Get-ChildItem -LiteralPath $StoreDist -Filter '*.msix' -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $msix) { throw "No .msix was produced in $StoreDist" }
Write-Host ''
if ($upload) { Write-Host "Upload package: $($upload.FullName)"; Write-Host ("Size:           {0:N1} MB" -f ($upload.Length / 1MB)) }
Write-Host "MSIX:           $($msix.FullName)"
Write-Host ("Size:           {0:N1} MB" -f ($msix.Length / 1MB))
Write-Host 'Unsigned: the Store signs it. To test locally it must be signed with your own certificate first.'
