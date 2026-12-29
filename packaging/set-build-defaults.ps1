# Prepara la configuración del cliente que va en cada paquete.
#
# Sin -PrivateConfig el paquete sale SIN claves ni servidor: es el que se puede publicar. Con -PrivateConfig (un
# JSON privado, FUERA del repositorio) sale listo para usar con un servidor concreto:
#   { "Server": "https://10.0.0.5:21114;https://203.0.113.7:21114", "AccessKey": "...",
#     "ServerCertSha256": "...", "ApiUser": "...", "ApiPassword": "...",
#     "DevicePasswords": { "EQUIPO": "..." } }   # las de cada equipo, solo para el gestor
# La contraseña de conexión no va: cada equipo se inventa la suya al arrancar por primera vez.
# Ese paquete es privado: no se sube a ningún sitio.
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string]$ClientDir,
    [Parameter(Mandatory)] [ValidateSet("Manager", "Remote")] [string]$Role,
    [string]$PrivateConfig
)
$ErrorActionPreference = "Stop"

$path = Join-Path $ClientDir "remotesoc-client-conf.json"
$cfg = [IO.File]::ReadAllText($path) | ConvertFrom-Json
$cfg.Role = $Role
if ($PrivateConfig) {
    $private = [IO.File]::ReadAllText((Resolve-Path $PrivateConfig)) | ConvertFrom-Json
    # Lo demás del JSON (la contraseña del túnel del servidor, por ejemplo) no viaja con los clientes.
    $known = "Server", "AccessKey", "ServerCertSha256", "ApiUser", "ApiPassword", "DevicePasswords"
    foreach ($p in $private.PSObject.Properties | Where-Object Name -in $known) { $cfg | Add-Member -NotePropertyName $p.Name -NotePropertyValue $p.Value -Force }
    # El remoto no lista equipos: no lleva las credenciales de gestión.
    if ($Role -eq "Remote") { $cfg.ApiUser = ""; $cfg.ApiPassword = ""; $cfg.PSObject.Properties.Remove("DevicePasswords") }
}
[IO.File]::WriteAllText($path, ($cfg | ConvertTo-Json -Depth 10), (New-Object Text.UTF8Encoding $false))
Write-Host ("  Config {0} (rol {1}{2})." -f (Split-Path $ClientDir -Leaf), $Role, $(if ($PrivateConfig) { ", PRIVADA" } else { ", sin claves" })) -ForegroundColor Green
