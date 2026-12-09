param(
    [string]$Version = "",
    [switch]$SkipTests
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$csprojPath = Join-Path $repoRoot "src\NightLite.App\NightLite.App.csproj"
$testsProj = Join-Path $repoRoot "tests\NightLite.Core.Tests\NightLite.Core.Tests.csproj"
$stageDir = Join-Path $repoRoot "installer\stage\app"
$outputDir = Join-Path $repoRoot "installer\output"
$issPath = Join-Path $repoRoot "installer\NightLite.iss"

# Read version from NightLite.App.csproj if not passed explicitly
if ([string]::IsNullOrWhiteSpace($Version)) {
    [xml]$projXml = Get-Content $csprojPath
    $Version = ($projXml.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1).Trim()
    if ([string]::IsNullOrWhiteSpace($Version)) {
        throw "Could not determine <Version> from $csprojPath"
    }
}
$Version = $Version.TrimStart('v', 'V')

Write-Host "=== Night Lite Release Packager (v$Version) ===" -ForegroundColor Cyan

# Stop running NightLite so output files are never locked
Stop-Process -Name "NightLite" -Force -ErrorAction SilentlyContinue

if (-not $SkipTests) {
    Write-Host "`n[1/4] Building & running unit tests..." -ForegroundColor Yellow
    dotnet test $testsProj -c Release
    if ($LASTEXITCODE -ne 0) { throw "Unit tests failed." }
}

Write-Host "`n[2/4] Publishing self-contained win-x64 bundle..." -ForegroundColor Yellow
if (Test-Path $stageDir) { Remove-Item $stageDir -Recurse -Force }
New-Item -ItemType Directory -Path $stageDir -Force | Out-Null
New-Item -ItemType Directory -Path $outputDir -Force | Out-Null

dotnet publish $csprojPath `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=false `
    -p:Version=$Version `
    -p:FileVersion="$Version.0" `
    -p:AssemblyVersion="$Version.0" `
    -o $stageDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed." }

Write-Host "`n[3/4] Creating portable ZIP..." -ForegroundColor Yellow
$portableZip = Join-Path $outputDir "NightLite-Portable-win-x64.zip"
if (Test-Path $portableZip) { Remove-Item $portableZip -Force }
Compress-Archive -Path (Join-Path $stageDir "*") -DestinationPath $portableZip -CompressionLevel Optimal
Write-Host "  Created: $portableZip" -ForegroundColor Green

Write-Host "`n[4/4] Building Windows Installer (Inno Setup 6)..." -ForegroundColor Yellow
$isccCandidates = @(
    (Get-Command iscc -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source),
    "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
    "C:\Program Files\Inno Setup 6\ISCC.exe",
    (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe")
) | Where-Object { $_ -and (Test-Path $_) }

$iscc = $isccCandidates | Select-Object -First 1
$artifacts = @($portableZip)

if ($iscc) {
    & $iscc "/DAppVersion=$Version" "/DPublishDir=$stageDir" $issPath
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup compilation failed." }
    $installerExe = Join-Path $outputDir "NightLite-Setup.exe"
    $artifacts = @($installerExe, $portableZip)
    Write-Host "  Created: $installerExe" -ForegroundColor Green
} else {
    Write-Warning "Inno Setup 6 (ISCC.exe) not found locally. Portable ZIP was created."
    Write-Host "  To build the .exe installer locally, install Inno Setup 6:" -ForegroundColor DarkGray
    Write-Host "    winget install JRSoftware.InnoSetup" -ForegroundColor DarkGray
    Write-Host "  (GitHub Actions automatically builds the .exe installer when you push a v$Version tag!)" -ForegroundColor DarkGray
}

# Generate SHA256SUMS.txt
$sumsPath = Join-Path $outputDir "SHA256SUMS.txt"
$sumLines = foreach ($file in $artifacts) {
    if (Test-Path $file) {
        $hash = (Get-FileHash -Path $file -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash  $(Split-Path -Leaf $file)"
    }
}
Set-Content -Path $sumsPath -Value $sumLines -Encoding UTF8
Write-Host "`nChecksums written to: $sumsPath" -ForegroundColor Cyan
Get-Content $sumsPath
