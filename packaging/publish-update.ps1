# Firma los paquetes de build\ y los publica en un servidor en marcha: los clientes se los bajan solos y el
# servidor se cambia a sí mismo y se reinicia. Se ejecuta en el PC de desarrollo, con pwsh.
#   -Config      JSON privado con Server, ServerCertSha256, AccessKey, ApiUser y ApiPassword (NO va en el repo)
#   -SigningKey  clave privada ECDSA P-256 en PEM (PKCS#8), tampoco en el repo
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string]$Config,
    [Parameter(Mandatory)] [string]$SigningKey,
    [ValidateSet("windows", "android", "server")] [string[]]$Platforms = @("windows", "android", "server"),
    [string]$BuildDir
)
$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent $PSScriptRoot
if (-not $BuildDir) { $BuildDir = Join-Path $repo "build" }
$srv = Join-Path $BuildDir "server\RemoteSocServer"
$files = @{
    windows = Join-Path $srv "updates\windows\RemoteSocClient.zip"
    android = Join-Path $srv "updates\android\RemoteSoc.apk"
    server  = Join-Path $srv "RemoteSocServer.exe"
}
$version = (& $files.server --version).Trim()
$c = Get-Content $Config -Raw | ConvertFrom-Json

$ecdsa = [Security.Cryptography.ECDsa]::Create()
$ecdsa.ImportFromPem([IO.File]::ReadAllText($SigningKey))

# Solo se habla con el servidor cuyo certificado tiene la huella conocida.
$print = $c.ServerCertSha256.Replace(":", "").Trim()
$handler = [Net.Http.SocketsHttpHandler]::new()
Add-Type -ReferencedAssemblies System.Net.Security, System.Security.Cryptography, System.Collections, System.Runtime, System.Net.Primitives -TypeDefinition @"
public static class RemoteSocPin {
    public static System.Net.Security.RemoteCertificateValidationCallback For(string print) =>
        (s, c, ch, e) => c != null && System.Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(c.GetRawCertData())).Equals(print, System.StringComparison.OrdinalIgnoreCase);
}
"@
$handler.SslOptions.RemoteCertificateValidationCallback = [RemoteSocPin]::For($print)
$http = [Net.Http.HttpClient]::new($handler)
$http.Timeout = [TimeSpan]::FromMinutes(15)
$http.DefaultRequestHeaders.Add("X-RemoteSoc-Key", $c.AccessKey)

function Send([string]$Path, [Net.Http.HttpContent]$Body) {
    foreach ($base in $c.Server.Split(";")) {
        try { $r = $http.PostAsync($base.Trim().TrimEnd("/") + $Path, $Body).GetAwaiter().GetResult() } catch { $last = $_; continue }
        $text = $r.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        if (-not $r.IsSuccessStatusCode) { throw "El servidor contesta $([int]$r.StatusCode): $text" }
        return $text
    }
    throw "No se llega al servidor: $last"
}
$login = Send "/api/login" ([Net.Http.StringContent]::new((@{ user = $c.ApiUser; password = $c.ApiPassword } | ConvertTo-Json), [Text.Encoding]::UTF8, "application/json"))
$http.DefaultRequestHeaders.Authorization = [Net.Http.Headers.AuthenticationHeaderValue]::new("Bearer", ($login | ConvertFrom-Json).apiToken)

# El servidor, el último: al terminar se reinicia.
foreach ($p in @("windows", "android", "server") | Where-Object { $_ -in $Platforms }) {
    $sha = (Get-FileHash $files[$p] -Algorithm SHA256).Hash.ToLower()
    $data = [Text.Encoding]::UTF8.GetBytes("RemoteSoc`n$p`n$version`n$sha")
    $signature = [Convert]::ToBase64String($ecdsa.SignData($data, [Security.Cryptography.HashAlgorithmName]::SHA256))
    $body = [Net.Http.StreamContent]::new([IO.File]::OpenRead($files[$p]))
    try { Write-Host (Send "/api/update/publish?platform=$p&version=$version&signature=$([Uri]::EscapeDataString($signature))" $body) -ForegroundColor Green }
    finally { $body.Dispose() }
}
