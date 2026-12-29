# Compila RemoteSocRelay (C++) con MSVC. No requiere cmake.
# Carga el entorno de desarrollador de BuildTools 2022 (vcvars64) y llama a cl.exe.
[CmdletBinding()]
param(
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$srcDir   = Join-Path $repoRoot "src\RemoteSocRelay"
$outDir   = Join-Path $srcDir "bin"
$exePath  = Join-Path $outDir "RemoteSocRelay.exe"

New-Item -ItemType Directory -Force -Path $outDir | Out-Null

. (Join-Path $PSScriptRoot "msvc.ps1")
$vcvars = Get-VcVars
$rc = Join-Path $outDir "version.rc"
New-VersionResource $rc "RemoteSocRelay.exe" "RemoteSoc relay"

$opt = if ($Configuration -eq "Debug") { "/Od /Zi" } else { "/O2" }

# Compila dentro del entorno vcvars (cmd) y captura el código de salida.
$clCmd = "cl /nologo /EHsc $opt /std:c++17 `"$srcDir\relay.cpp`" ws2_32.lib `"$outDir\version.res`" /Fe:`"$exePath`" /Fo:`"$outDir\\`""
$full  = "call `"$vcvars`" >nul && rc /nologo `"$rc`" && $clCmd"

Write-Host "Compilando RemoteSocRelay ($Configuration)..." -ForegroundColor Cyan
& cmd.exe /c $full
if ($LASTEXITCODE -ne 0) { throw "Fallo la compilación de RemoteSocRelay (cl exit $LASTEXITCODE)." }

if (-not (Test-Path $exePath)) { throw "No se generó $exePath." }
Write-Host "OK -> $exePath" -ForegroundColor Green
