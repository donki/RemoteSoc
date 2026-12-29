# Compila RemoteSocClientCore (núcleo nativo del cliente Windows) a DLL con MSVC.
# Captura DXGI + inyección de input. No requiere cmake.
[CmdletBinding()]
param(
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$srcDir   = Join-Path $repoRoot "client-windows\RemoteSocClientCore"
$outDir   = Join-Path $srcDir "bin"
$dll      = Join-Path $outDir "RemoteSocClientCore.dll"

New-Item -ItemType Directory -Force -Path $outDir | Out-Null

. (Join-Path $PSScriptRoot "msvc.ps1")
$vcvars = Get-VcVars
$rc = Join-Path $outDir "version.rc"
New-VersionResource $rc "RemoteSocClientCore.dll" "RemoteSoc client core"

$opt = if ($Configuration -eq "Debug") { "/Od /Zi" } else { "/O2" }
$clCmd = "cl /nologo /LD /EHsc $opt /std:c++17 /DREMOTESOC_CORE_EXPORTS " +
         "/I`"$srcDir\include`" `"$srcDir\src\remotesoc_core.cpp`" `"$srcDir\src\remotesoc_codec.cpp`" `"$srcDir\src\remotesoc_diff.cpp`" `"$srcDir\src\remotesoc_focus.cpp`" " +
         "d3d11.lib dxgi.lib user32.lib windowscodecs.lib ole32.lib `"$outDir\version.res`" /Fe:`"$dll`" /Fo:`"$outDir\\`""
$full = "call `"$vcvars`" >nul && rc /nologo `"$rc`" && $clCmd"

Write-Host "Compilando RemoteSocClientCore ($Configuration)..." -ForegroundColor Cyan
& cmd.exe /c $full
if ($LASTEXITCODE -ne 0) { throw "Fallo la compilación de RemoteSocClientCore (cl exit $LASTEXITCODE)." }
if (-not (Test-Path $dll)) { throw "No se generó $dll." }
Write-Host "OK -> $dll" -ForegroundColor Green
