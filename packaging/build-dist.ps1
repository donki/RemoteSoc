# Genera el build completo en build\ (servidores + cliente Windows), listo para distribuir.
# Todo en ejecutables SINGLE-FILE (un solo .exe autónomo por componente + su JSON de config).
#   build\server\          -> RemoteSocServer\RemoteSocServer.exe (single-file) + RemoteSocRelay.exe + install-service.ps1
#   build\client-gestor\   -> RemoteSocGestor.exe (single-file) + remotesoc-client-conf.json (rol Manager)
#   build\client-remoto\   -> RemoteSocRemoto.exe (single-file) + remotesoc-client-conf.json (rol Remote)
#   build\android\         -> RemoteSoc.apk
[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64",
    [string]$PrivateConfig,        # JSON privado con servidor y claves: paquete listo para usar, NO publicable
    [switch]$NoAndroid,      # sin el APK (la compilación de GitHub, que solo firma lo de Windows)
    [switch]$NoVersionBump   # no incrementar la versión (reusa la actual)
)

$ErrorActionPreference = "Stop"
$repo  = Split-Path -Parent $PSScriptRoot
$build = Join-Path $repo "build"
$srv   = Join-Path $build "server"
$cliG  = Join-Path $build "client-gestor"
$cliR  = Join-Path $build "client-remoto"
$stage = Join-Path $build "_client-stage"
$andr  = Join-Path $build "android"

# Publicación single-file, autónoma y comprimida. IncludeAllContentForSelfExtract embebe también
# el núcleo nativo RemoteSocClientCore.dll (la config JSON queda fuera por ExcludeFromSingleFile).
$sfClient = @(
    "-p:PublishSingleFile=true",
    "-p:IncludeNativeLibrariesForSelfExtract=true",
    "-p:IncludeAllContentForSelfExtract=true",
    "-p:EnableCompressionInSingleFile=true",
    "-p:DebugType=none", "-p:DebugSymbols=false"   # sin .pdb en el paquete: un único .exe
)
$sfServer = @(
    "-p:PublishSingleFile=true",
    "-p:IncludeNativeLibrariesForSelfExtract=true",
    "-p:EnableCompressionInSingleFile=true",
    "-p:DebugType=none", "-p:DebugSymbols=false"
)

# Versión AAAA.MM.DD.N: incrementa N en cada build (antes de compilar, para hornearla).
if (-not $NoVersionBump) {
    Write-Host "== Versionado ==" -ForegroundColor Cyan
    & (Join-Path $PSScriptRoot "bump-version.ps1") | Out-Null
}

# Siempre se limpia por completo la carpeta de salida antes de construir.
Write-Host "== Limpiando build\ ==" -ForegroundColor Cyan
Remove-Item $build -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $srv, $cliG, $cliR, $stage, $andr | Out-Null

Write-Host "== Componentes nativos (C++) ==" -ForegroundColor Cyan
& (Join-Path $PSScriptRoot "build-relay.ps1") -Configuration $Configuration
& (Join-Path $PSScriptRoot "build-core.ps1")  -Configuration $Configuration

Write-Host "== Publicando RemoteSocServer (single-file) ==" -ForegroundColor Cyan
dotnet publish (Join-Path $repo "src\RemoteSocServer\RemoteSocServer.csproj") `
    -c $Configuration -r $Runtime --self-contained true $sfServer `
    -o (Join-Path $srv "RemoteSocServer") --nologo
if ($LASTEXITCODE -ne 0) { throw "Fallo publish RemoteSocServer." }

Copy-Item (Join-Path $repo "src\RemoteSocRelay\bin\RemoteSocRelay.exe") $srv -Force
Copy-Item (Join-Path $PSScriptRoot "install-service.ps1") $srv -Force

Write-Host "== Publicando cliente Windows (single-file) ==" -ForegroundColor Cyan
dotnet publish (Join-Path $repo "client-windows\RemoteSoc.WindowsApp\RemoteSoc.WindowsApp.csproj") `
    -c $Configuration -r $Runtime --self-contained true $sfClient `
    -o $stage --nologo
if ($LASTEXITCODE -ne 0) { throw "Fallo publish cliente." }

# Un ejecutable por rol, cada uno en su carpeta con su propia config. El rol se deduce del nombre
# del .exe (RemoteSocGestor / RemoteSocRemoto) y, además, se fija en la config.
$appExe = Join-Path $stage "RemoteSoc.WindowsApp.exe"
$appCfg = Join-Path $stage "remotesoc-client-conf.json"
Copy-Item $appExe (Join-Path $cliG "RemoteSocGestor.exe") -Force
Copy-Item $appCfg $cliG -Force
Copy-Item $appExe (Join-Path $cliR "RemoteSocRemoto.exe") -Force
Copy-Item $appCfg $cliR -Force
Write-Host "  Cliente gestor:  client-gestor\RemoteSocGestor.exe" -ForegroundColor DarkGray
Write-Host "  Cliente remoto:  client-remoto\RemoteSocRemoto.exe" -ForegroundColor DarkGray

if (-not $NoAndroid) {
    Write-Host "== Compilando APK Android ==" -ForegroundColor Cyan
    # EmbedAssembliesIntoApk: APK autónomo instalable suelto (sin Fast Deployment).
    dotnet build (Join-Path $repo "client-android\RemoteSoc.Android\RemoteSoc.Android.csproj") -c Release -p:AndroidPackageFormat=apk --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "Fallo build Android." }
    $apk = Get-ChildItem (Join-Path $repo "client-android\RemoteSoc.Android\bin\Release\net10.0-android") -Filter "*-Signed.apk" |
           Select-Object -First 1
    $signer = & (Get-ChildItem "$(if ($env:ANDROID_HOME) { $env:ANDROID_HOME } else { 'D:\dev\android-sdk' })\build-tools\*\apksigner.bat" | Select-Object -Last 1).FullName verify --print-certs $apk.FullName
    if ("$signer" -match 'Android Debug') { throw "El APK ha salido firmado con la clave de depuración: falta SOC_KEYSTORE_PASS." }
    if ($apk) { Copy-Item $apk.FullName (Join-Path $andr "RemoteSoc.apk") -Force }
}

Write-Host "== Configuración de los paquetes ==" -ForegroundColor Cyan
& (Join-Path $PSScriptRoot "set-build-defaults.ps1") -ClientDir $cliG -Role Manager -PrivateConfig $PrivateConfig
& (Join-Path $PSScriptRoot "set-build-defaults.ps1") -ClientDir $cliR -Role Remote -PrivateConfig $PrivateConfig

Write-Host "== Empaquetando artefactos de autoactualización (updates\) ==" -ForegroundColor Cyan
# Se colocan dentro del RemoteSocServer publicado para que el servidor los hospede y viajen con él.
& (Join-Path $PSScriptRoot "pack-updates.ps1") `
    -ServerBase (Join-Path $srv "RemoteSocServer") `
    -ClientExe  $appExe `
    -ApkPath    (Join-Path $andr "RemoteSoc.apk")

# Limpia el staging del cliente.
Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue

Write-Host "`nBuild completo en: $build" -ForegroundColor Green
Write-Host "  Servidores: $srv   (ejecuta install-service.ps1 como admin)" -ForegroundColor Green
Write-Host "  Gestor:     $cliG   (RemoteSocGestor.exe + remotesoc-client-conf.json)" -ForegroundColor Green
Write-Host "  Remoto:     $cliR   (RemoteSocRemoto.exe + remotesoc-client-conf.json)" -ForegroundColor Green
Write-Host "  Android:    $andr  (RemoteSoc.apk)" -ForegroundColor Green
