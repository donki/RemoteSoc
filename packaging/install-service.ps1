# Instala RemoteSocServer y RemoteSocRelay como servicios de Windows (arranque automático) y abre el
# cortafuegos. Se ejecuta desde la carpeta del servidor (build\server), con Windows PowerShell o pwsh.
#
# La primera vez genera las claves que falten (cuenta de mantenimiento, clave de acceso) y las deja en
# remotesoc-server-config.json, que solo pueden leer los administradores y el propio servicio.
# Al final escribe lo que hay que poner en los clientes. Volver a ejecutarlo actualiza los servicios
# y conserva claves, certificado y puertos salvo que se indiquen otros.
[CmdletBinding()]
param(
    [int]$ApiPort   = 0,     # 0 = el de remotesoc-server-config.json (21114)
    [int]$RelayPort = 0,     # 0 = el de remotesoc-server-config.json (21117)
    [string]$Suffix  = "",   # se añade al nombre de los servicios, si en el equipo ya hay otros que se llaman igual
    [switch]$HideKeys        # no enseñar las claves por pantalla (instalación remota)
)
$ErrorActionPreference = "Stop"

$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
).IsInRole([Security.Principal.WindowsBuiltinRole]::Administrator)
if (-not $admin) {
    Write-Host "Elevando a administrador..." -ForegroundColor Yellow
    Start-Process (Get-Process -Id $PID).Path -Verb RunAs -ArgumentList @(
        "-NoExit", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$PSCommandPath`"", "-ApiPort", $ApiPort, "-RelayPort", $RelayPort) + $(if ($Suffix) { "-Suffix", $Suffix })
    return
}

$here      = $PSScriptRoot
$relayExe  = Join-Path $here "RemoteSocRelay.exe"
$serverDir = Join-Path $here "RemoteSocServer"
$serverExe = Join-Path $serverDir "RemoteSocServer.exe"
$cfgPath   = Join-Path $serverDir "remotesoc-server-config.json"
foreach ($e in @($relayExe, $serverExe, $cfgPath)) { if (-not (Test-Path $e)) { throw "No existe $e." } }

function New-Key([int]$Bytes) {
    $b = New-Object byte[] $Bytes
    $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
    $rng.GetBytes($b); $rng.Dispose()
    return [Convert]::ToBase64String($b).TrimEnd('=').Replace('+', '-').Replace('/', '_')
}

# Los servicios anteriores se paran antes de tocar nada.
$names = "RemoteSocServer$Suffix", "RemoteSocRelay$Suffix"
foreach ($s in Get-CimInstance Win32_Service | Where-Object Name -in $names) {
    # Con el mismo nombre puede haber otra instalación en marcha: esa no se toca.
    if ($s.PathName -notlike "*$here\*") { throw "El servicio $($s.Name) es de otra instalación ($($s.PathName)). Usa -Suffix para darle otro nombre a este." }
}
foreach ($name in $names) {
    $old = Get-Service $name -ErrorAction SilentlyContinue
    if ($old) {
        if ($old.Status -ne 'Stopped') { Stop-Service $name -Force; $old.WaitForStatus('Stopped', '00:00:20') }
        sc.exe delete $name | Out-Null
    }
}

# --- Configuración ---
$cfg = [IO.File]::ReadAllText($cfgPath) | ConvertFrom-Json
if ($ApiPort)   { $cfg.Server.ApiPort = $ApiPort }     else { $ApiPort   = $cfg.Server.ApiPort }
if ($RelayPort) { $cfg.Relay.Port     = $RelayPort }   else { $RelayPort = $cfg.Relay.Port }
if (-not $cfg.Api.User)         { $cfg.Api.User = "gestor" }
if (-not $cfg.Api.Password)     { $cfg.Api.Password = New-Key 18 }
if (-not $cfg.Server.AccessKey) { $cfg.Server.AccessKey = New-Key 24 }
$adminFile = Join-Path $serverDir "remotesoc-web-admin.json"
$webPassword = if (Test-Path $adminFile) { "" } else { (& $serverExe --new-web-password | Select-Object -Last 1).Trim() }
[IO.File]::WriteAllText($cfgPath, ($cfg | ConvertTo-Json -Depth 10), (New-Object Text.UTF8Encoding $false))

# Puertos libres: mejor decirlo ahora que un servicio que no arranca.
foreach ($port in @($ApiPort, $RelayPort)) {
    if (Get-NetTCPConnection -State Listen -LocalPort $port -ErrorAction SilentlyContinue) { throw "El puerto $port ya está en uso. Elige otro con -ApiPort y -RelayPort." }
}

# Carpeta cerrada: administradores y sistema; los servicios corren como LocalService, sin privilegios.
# (Por SID, que los nombres cambian con el idioma de Windows.)
New-Item -ItemType Directory -Force (Join-Path $here "logs"), (Join-Path $serverDir "logs") | Out-Null
icacls.exe $here /inheritance:r /grant "*S-1-5-32-544:(OI)(CI)F" "*S-1-5-18:(OI)(CI)F" "*S-1-5-19:(OI)(CI)RX" /Q | Out-Null
Get-ChildItem $here | ForEach-Object { icacls.exe $_.FullName /reset /T /C /Q | Out-Null }   # lo de dentro, lo que herede
icacls.exe $serverDir /grant "*S-1-5-19:(OI)(CI)M" /Q | Out-Null
icacls.exe (Join-Path $here "logs") /grant "*S-1-5-19:(OI)(CI)M" /Q | Out-Null

# --- Servicios ---
function Install-RemoteSocService([string]$Name, [string]$Command, [string]$Description) {
    New-Service -Name $Name -BinaryPathName $Command -DisplayName $Name -Description $Description -StartupType Automatic | Out-Null
    sc.exe config $Name obj= "NT AUTHORITY\LocalService" password= '""' | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "No se pudo asignar la cuenta de $Name ($LASTEXITCODE)." }
    sc.exe failure $Name reset= 86400 actions= restart/5000/restart/5000/restart/5000 | Out-Null   # si se cae, Windows lo levanta
    Start-Service $Name
    (Get-Service $Name).WaitForStatus('Running', '00:00:30')
    Write-Host "Servicio $Name instalado y en marcha." -ForegroundColor Green
}
Install-RemoteSocService "RemoteSocRelay$Suffix"  "`"$relayExe`" $RelayPort" "RemoteSoc: reenvía el tráfico (cifrado) de las sesiones"
Install-RemoteSocService "RemoteSocServer$Suffix" "`"$serverExe`""          "RemoteSoc: registro de equipos y señalización (HTTPS)"

# --- Cortafuegos ---
Get-NetFirewallRule -DisplayName "RemoteSoc Relay*", "RemoteSoc API*" -ErrorAction SilentlyContinue | Remove-NetFirewallRule
New-NetFirewallRule -DisplayName "RemoteSoc API (TCP $ApiPort)"     -Direction Inbound -Action Allow -Protocol TCP -LocalPort $ApiPort   -Program $serverExe | Out-Null
New-NetFirewallRule -DisplayName "RemoteSoc Relay (TCP $RelayPort)" -Direction Inbound -Action Allow -Protocol TCP -LocalPort $RelayPort -Program $relayExe  | Out-Null

# Huella del certificado que está sirviendo de verdad.
$print = ""
foreach ($i in 1..20) {
    try {
        $tcp = New-Object Net.Sockets.TcpClient("127.0.0.1", $ApiPort)
        $ssl = New-Object Net.Security.SslStream($tcp.GetStream(), $false, ([Net.Security.RemoteCertificateValidationCallback]{ $true }))
        $ssl.AuthenticateAsClient("RemoteSoc", $null, [Security.Authentication.SslProtocols]::Tls12, $false)
        $sha = [Security.Cryptography.SHA256]::Create()
        $print = -join ($sha.ComputeHash($ssl.RemoteCertificate.GetRawCertData()) | ForEach-Object { $_.ToString("x2") })
        $ssl.Dispose(); $tcp.Dispose(); break
    } catch { Start-Sleep -Milliseconds 500 }
}
if (-not $print) { throw "RemoteSocServer no contesta en el puerto $ApiPort; mira $serverDir\logs." }

Write-Host "`nListo. En Ajustes de cada cliente:" -ForegroundColor Cyan
Write-Host "  Servidor:            https://<dirección de este equipo>:$ApiPort"
Write-Host "  Huella:              $print"
Write-Host "  Web de gestión:      https://<dirección de este equipo>:$ApiPort  (usuario admin)"
if ($HideKeys) { Write-Host "  Claves:              en $cfgPath; la de la web se crea con RemoteSocServer.exe --new-web-password" }
else {
    Write-Host "  Clave de acceso:     $($cfg.Server.AccessKey)"
    Write-Host "  Mantenimiento:       $($cfg.Api.User)  (solo para publicar versiones y renovar la contraseña de admin)"
    Write-Host "  Contraseña:          $($cfg.Api.Password)"
    if ($webPassword) { Write-Host "  Contraseña de admin: $webPassword  (en la web y en los gestores; no se vuelve a enseñar)" }
}
Write-Host "Si hay un router delante, reenvía los puertos TCP $ApiPort y $RelayPort a este equipo."
