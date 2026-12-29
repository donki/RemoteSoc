# Prepara en build\release los ficheros de una release de GitHub a partir de build\ (compilado SIN -PrivateConfig):
#   RemoteSoc-<versión>-windows.zip   servidor, gestor y remoto
#   RemoteSoc-<versión>-android.apk
#   RemoteSocClient.zip               lo que se baja la actualización automática de Windows
#   update.json                       versión, SHA-256 y firma de cada paquete; los clientes lo leen de la última release
#   -SigningKey  clave privada ECDSA P-256 en PEM (PKCS#8). NO va en el repositorio
[CmdletBinding()]
param([Parameter(Mandatory)] [string]$SigningKey)
$ErrorActionPreference = "Stop"
$build = Join-Path (Split-Path -Parent $PSScriptRoot) "build"
$srv = Join-Path $build "server\RemoteSocServer"
$out = Join-Path $build "release"
$version = (& (Join-Path $srv "RemoteSocServer.exe") --version).Trim()

# Un paquete preparado para un servidor concreto lleva sus claves: ese no se publica.
foreach ($f in Get-ChildItem $build -Recurse -Include "remotesoc-client-conf.json", "remotesoc-server-config.json") {
    $c = Get-Content $f.FullName -Raw | ConvertFrom-Json
    foreach ($v in $c.Server.AccessKey, $c.Api.Password, $c.AccessKey, $c.ApiPassword, $c.ConnectionPassword) { if ($v) { throw "$($f.FullName) lleva claves: compila sin -PrivateConfig." } }
}

if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory $out | Out-Null
$ecdsa = [Security.Cryptography.ECDsa]::Create()
$ecdsa.ImportFromPem([IO.File]::ReadAllText($SigningKey))

$manifest = [ordered]@{ version = $version }
foreach ($p in @(@{ id = "windows"; from = "updates\windows\RemoteSocClient.zip"; to = "RemoteSocClient.zip" },
                 @{ id = "android"; from = "updates\android\RemoteSoc.apk"; to = "RemoteSoc-$version-android.apk" })) {
    $file = Join-Path $srv $p.from
    Copy-Item $file (Join-Path $out $p.to)
    $sha = (Get-FileHash $file -Algorithm SHA256).Hash.ToLower()
    $signature = [Convert]::ToBase64String($ecdsa.SignData([Text.Encoding]::UTF8.GetBytes("RemoteSoc`n$($p.id)`n$version`n$sha"), [Security.Cryptography.HashAlgorithmName]::SHA256))
    [IO.File]::WriteAllText((Join-Path (Split-Path $file) "signature.txt"), $signature)   # y el servidor del zip ya los reparte firmados
    $manifest[$p.id] = [ordered]@{ file = $p.to; size = (Get-Item $file).Length; sha256 = $sha; signature = $signature }
}
[IO.File]::WriteAllText((Join-Path $out "update.json"), ($manifest | ConvertTo-Json))
Compress-Archive -Path (Join-Path $build "server"), (Join-Path $build "client-gestor"), (Join-Path $build "client-remoto") -DestinationPath (Join-Path $out "RemoteSoc-$version-windows.zip") -CompressionLevel Fastest
Get-ChildItem $out | ForEach-Object { "{0,-46} {1,8:N1} MB" -f $_.Name, ($_.Length / 1MB) }
