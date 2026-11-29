#requires -Version 7.2

<#
.SYNOPSIS
    Set up the Python toolchain environment with uv.

.DESCRIPTION
    Creates .venv\ at the project root from pyproject.toml and uv.lock (uv
    downloads Python when it is missing), and runs `maturin develop --release`
    against vendor/crimson-rs so the `crimson_rs` module is importable there.

    Requires uv on PATH and the Rust toolchain (cargo, rustc).

.PARAMETER Force
    Recreate .venv\ from scratch. A broken one is recreated without it.
#>

[CmdletBinding()]
param(
    [switch]$Force
)

$ErrorActionPreference = "Stop"

$ProjectRoot = Split-Path -Parent $PSScriptRoot
$VendorRs    = Join-Path $ProjectRoot "vendor\crimson-rs"

if (-not (Test-Path $VendorRs)) {
    throw "vendor/crimson-rs is missing. Run .\vendor\update_vendors.ps1 first."
}
if (-not (Get-Command "uv" -ErrorAction SilentlyContinue)) {
    throw "uv is not on PATH. Install it with: winget install astral-sh.uv"
}

# A .venv whose base Python is gone stops every uv command, so it is replaced.
$VenvPy = Join-Path $ProjectRoot ".venv\Scripts\python.exe"
$Broken = $false
if (Test-Path $VenvPy) {
    & $VenvPy -c "" 2>$null
    $Broken = $LASTEXITCODE -ne 0
}
if ($Force -or $Broken) {
    Write-Host "Recreating .venv\..." -ForegroundColor Yellow
    uv venv --clear --project $ProjectRoot (Join-Path $ProjectRoot ".venv")
    if ($LASTEXITCODE -ne 0) { throw "uv venv failed" }
}

Write-Host "Syncing .venv\ with uv.lock..." -ForegroundColor Cyan
uv sync --locked --inexact --project $ProjectRoot
if ($LASTEXITCODE -ne 0) { throw "uv sync failed" }

Write-Host "Building crimson_rs Python module from vendor/crimson-rs..." -ForegroundColor Cyan
# .cargo/config.toml sends this build to a target directory of its own; a
# CARGO_TARGET_DIR left in the environment would override it.
$PrevTargetDir = $env:CARGO_TARGET_DIR
# --project: uv would otherwise take the vendor clone's own pyproject.toml.
# --uv: an environment made by uv has no pip for maturin to install with.
Push-Location $VendorRs
try {
    $env:CARGO_TARGET_DIR = $null
    uv run --locked --project $ProjectRoot maturin develop --release --uv
    if ($LASTEXITCODE -ne 0) { throw "maturin develop failed" }
}
finally {
    $env:CARGO_TARGET_DIR = $PrevTargetDir
    Pop-Location
}

Write-Host ""
Write-Host "Done. Run a tool with:" -ForegroundColor Green
Write-Host "  uv run python tools\extract\extract_save.py --help"
Write-Host "Sanity check:"
Write-Host "  uv run python -c `"import crimson_rs; print(crimson_rs)`""
