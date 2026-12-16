# Downloads qpdf 12.4.3 (Apache-2.0) and extracts only the binaries Circularity needs into
# build\qpdf\out\. Nothing is done if those files are already present.
#
# Usage (from the repo root):  powershell -ExecutionPolicy Bypass -File build\qpdf\get-qpdf.ps1
param([switch]$Force)

$ErrorActionPreference = "Stop"

$version = "12.4.3"
$url = "https://github.com/qpdf/qpdf/releases/download/v$version/qpdf-$version-msvc64.zip"
$expectedSha256 = "ca71e0cf021ba87613d791ac4c5ce735c10b6e21aee3ed1dae40a87f48cb7e30"

# Only the files qpdf.exe and qpdf30.dll actually import (verified from their PE import tables).
$requiredFiles = @(
    "qpdf.exe",
    "qpdf30.dll",
    "msvcp140.dll",
    "vcruntime140.dll",
    "vcruntime140_1.dll"
)

$outDir = Join-Path $PSScriptRoot "out"

if (-not $Force) {
    $allPresent = $true
    foreach ($file in $requiredFiles) {
        if (-not (Test-Path -LiteralPath (Join-Path $outDir $file))) {
            $allPresent = $false
            break
        }
    }
    if ($allPresent) {
        Write-Host "qpdf $version is already in $outDir"
        return
    }
}

$workDir = Join-Path ([IO.Path]::GetTempPath()) ("Circularity-qpdf-" + [Guid]::NewGuid().ToString("N"))
$zipPath = Join-Path $workDir "qpdf-$version-msvc64.zip"
$extractDir = Join-Path $workDir "extracted"

try {
    New-Item -ItemType Directory -Path $workDir -Force | Out-Null

    Write-Host "Downloading qpdf $version..."
    Invoke-WebRequest -Uri $url -OutFile $zipPath

    $actualSha256 = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actualSha256 -ne $expectedSha256) {
        Remove-Item -LiteralPath $zipPath -Force
        throw "SHA256 mismatch for qpdf-$version-msvc64.zip: expected $expectedSha256, got $actualSha256 (deleted)."
    }

    Expand-Archive -LiteralPath $zipPath -DestinationPath $extractDir -Force

    $binDir = Join-Path $extractDir "qpdf-$version-msvc64\bin"
    if (-not (Test-Path -LiteralPath $binDir)) {
        throw "Expected bin folder not found in qpdf archive: $binDir"
    }

    if (Test-Path -LiteralPath $outDir) {
        Remove-Item -LiteralPath $outDir -Recurse -Force
    }
    New-Item -ItemType Directory -Path $outDir -Force | Out-Null

    foreach ($file in $requiredFiles) {
        $src = Join-Path $binDir $file
        if (-not (Test-Path -LiteralPath $src)) {
            throw "Expected file not found in qpdf archive: $file"
        }
        Copy-Item -LiteralPath $src -Destination (Join-Path $outDir $file) -Force
    }

    Write-Host "Extracted qpdf $version ($($requiredFiles.Count) files) to $outDir"
}
finally {
    if (Test-Path -LiteralPath $workDir) {
        Remove-Item -LiteralPath $workDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
