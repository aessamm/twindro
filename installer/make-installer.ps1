#requires -Version 7.0
<#
.SYNOPSIS
    Builds Twindro in Release mode and compiles the Inno Setup installer into <root>\dist.
.DESCRIPTION
    1. Reads <Version> from src\Twindro.csproj.
    2. Runs 'dotnet build -c Release' in src.
    3. Finds ISCC.exe (does NOT install it) and compiles installer\Twindro.iss.
    4. Prints the installer path, size in MB and SHA-256.
#>
$ErrorActionPreference = 'Stop'

$InstallerDir = $PSScriptRoot
$Root         = Split-Path -Parent $InstallerDir
$SrcDir       = Join-Path $Root 'src'
$Csproj       = Join-Path $SrcDir 'Twindro.csproj'
$IssFile      = Join-Path $InstallerDir 'Twindro.iss'
$DistDir      = Join-Path $Root 'dist'
$BuildOut     = Join-Path $SrcDir 'bin\x64\Release\net8.0-windows10.0.19041.0\win-x64'

# 1. Version
$csprojText = Get-Content -Raw -LiteralPath $Csproj
if ($csprojText -notmatch '<Version>\s*([^<\s]+)\s*</Version>') {
    throw "No <Version> element found in $Csproj"
}
$Version = $Matches[1]
Write-Host "Twindro version: $Version"

# 2. Build
Write-Host 'Building (dotnet build -c Release)...'
Push-Location $SrcDir
try {
    & dotnet build -c Release
    if ($LASTEXITCODE -ne 0) {
        Write-Error "dotnet build failed with exit code $LASTEXITCODE"
        exit 1
    }
}
finally {
    Pop-Location
}
if (-not (Test-Path -LiteralPath (Join-Path $BuildOut 'Twindro.exe'))) {
    throw "Build output not found: $(Join-Path $BuildOut 'Twindro.exe')"
}

# 3. Locate ISCC.exe
$iscc = $null
$cmd = Get-Command 'ISCC.exe' -ErrorAction SilentlyContinue
if ($cmd) { $iscc = $cmd.Source }
if (-not $iscc) {
    $candidates = @(
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
    )
    foreach ($c in $candidates) {
        if ($c -and (Test-Path -LiteralPath $c)) { $iscc = $c; break }
    }
}
if (-not $iscc) {
    Write-Host ''
    Write-Host 'Inno Setup 6 was not found (ISCC.exe).' -ForegroundColor Red
    Write-Host 'Install it, then run this script again:'
    Write-Host '    winget install JRSoftware.InnoSetup'
    Write-Host 'or download it from https://jrsoftware.org/isdl.php'
    exit 1
}
Write-Host "Using ISCC: $iscc"

# 4. Compile the installer
New-Item -ItemType Directory -Force -Path $DistDir | Out-Null
& $iscc "/DAppVersion=$Version" "/DSourceDir=$BuildOut" "/DOutputDir=$DistDir" $IssFile
if ($LASTEXITCODE -ne 0) {
    Write-Error "ISCC failed with exit code $LASTEXITCODE"
    exit 1
}

# 5. Report
$setup = Join-Path $DistDir "Twindro-Setup-$Version.exe"
if (-not (Test-Path -LiteralPath $setup)) {
    throw "Expected installer was not produced: $setup"
}
$item = Get-Item -LiteralPath $setup
$hash = (Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash
Write-Host ''
Write-Host "Installer: $($item.FullName)"
Write-Host ("Size:      {0:N1} MB" -f ($item.Length / 1MB))
Write-Host "SHA-256:   $hash"
