namespace RemoteSoc.Protocol;

// DTOs del plano de control (cliente <-> RemoteSocServer), serializados como JSON.

/// <summary>Cabeceras propias del API.</summary>
public static class ApiHeaders
{
    /// <summary>Clave de acceso del servidor: sin ella no contesta ninguna ruta /api (Server:AccessKey).</summary>
    public const string AccessKey = "X-RemoteSoc-Key";
}

/// <summary>Login del API de gestión (ver lista de dispositivos, crear sesiones). <paramref name="Device"/> es el nombre con el que se
/// recuerda el dispositivo.</summary>
public record LoginRequest(string User, string Password, string? Code = null, string? Device = null);

public record LoginResponse(string ApiToken);

/// <summary>La contraseña es buena y falta el código de un solo uso. La primera vez trae lo que hay que poner en la
/// aplicación de códigos: el secreto, su enlace otpauth y el QR (una fila por texto, «1» = negro). En <c>/api/login</c> llega con un 401.</summary>
public record LoginStep(string? Secret = null, string? Uri = null, string[]? Qr = null)
{
    public bool NeedsCode { get; init; } = true;
}

/// <summary>Tipo de cliente. Un <c>Manager</c> gestiona (ve todos los equipos, agrupa, controla);
/// un <c>Remote</c> solo se ofrece para ser controlado y no recibe la lista de los demás.</summary>
public static class ClientKind
{
    public const string Manager = "Manager";
    public const string Remote = "Remote";
    /// <summary>El propio servidor: no tiene pantalla que controlar, solo presta su red para túneles.</summary>
    public const string Gateway = "Gateway";
}

/// <summary>Para qué es una sesión.</summary>
public static class SessionMode
{
    public const string Control = "";
    public const string Tunnel = "Tunnel";
}

/// <summary>
/// Alta/refresco de un dispositivo. El dispositivo se anuncia como disponible y fija su
/// contraseña de conexión permanente (para control desatendido). Para comprobarla basta su hash; la
/// contraseña misma (<paramref name="ConnectionPassword"/>) solo la manda un cliente que ha comprobado el
/// certificado del servidor, para que los gestores puedan pedirla o exportarla. <paramref name="Group"/> es el grupo que el propio equipo declara
/// (el gestor puede reasignarlo); <paramref name="Kind"/> distingue gestor de remoto.
/// </summary>
public record RegisterRequest(
    string DeviceId,
    string Alias,
    string ConnectionPasswordHash,
    string PublicKey,
    string Group = "",
    string Kind = ClientKind.Remote,
    string ConnectionPassword = "");

/// <summary>Entrada de la lista de dispositivos (solo online). Solo la reciben los gestores.
/// <paramref name="Address"/> es la IP de origen vista por el servidor (útil para Escritorio
/// remoto/RDP en LAN); puede ser vacía o no alcanzable si el equipo está tras NAT.</summary>
public record DeviceInfo(
    string DeviceId,
    string Alias,
    bool Online,
    DateTimeOffset LastSeen,
    string Group = "",
    string Kind = ClientKind.Remote,
    string Address = "");

/// <summary>Reasignación de grupo de un dispositivo por parte de un gestor (sobrescribe el
/// grupo autodeclarado por el equipo). Grupo vacío = "sin grupo".</summary>
public record AssignGroupRequest(string DeviceId, string Group);

/// <summary>
/// Petición de un controlador para abrir sesión contra un dispositivo destino. Debe aportar
/// la contraseña de conexión del destino (control desatendido).
/// </summary>
public record CreateSessionRequest(
    string FromDeviceId,
    string ToDeviceId,
    string ConnectionPassword,
    string Mode = SessionMode.Control);

/// <summary>
/// Billete de sesión que RemoteSocServer entrega a cada extremo: a dónde conectar (RemoteSocRelay) y
/// con qué token emparejarse. El mismo token se entrega al controlador (respuesta directa)
/// y al agente (sondeo de sesiones pendientes).
/// </summary>
public record SessionTicket(
    string SessionId,
    string RelayHost,
    int RelayPort,
    string RelayTokenHex,
    string Role,
    string Peer = "",            // id del otro extremo (para el agente, quién le controla)
    string SessionKey = "",      // secreto que el controlador presenta al agente ya dentro del TLS
    string PeerCertSha256 = "", // huella del certificado del agente (la comprueba el controlador)
    string Mode = SessionMode.Control);

/// <summary>
/// Respuesta del servidor a la consulta de actualización (GET /api/update/check). El cliente
/// envía su plataforma y versión actual; el servidor responde con la última versión que hospeda
/// y, para no saturarse, si puede descargar AHORA (rollout escalonado por ranura de descarga).
/// </summary>
public record UpdateManifest(
    string Platform,        // "windows" | "android"
    string LatestVersion,   // versión del artefacto hospedado
    bool UpdateAvailable,   // LatestVersion es más nueva que la del cliente
    bool DownloadAllowed,   // hay ranura libre: el cliente puede descargar ya
    long Size,              // tamaño del artefacto en bytes
    string Sha256,          // hash para verificar la descarga
    string FileName,        // nombre sugerido del fichero (p.ej. RemoteSocClient.zip / RemoteSoc.apk)
    int RetryAfterSeconds,  // si no se permite, reintentar pasados ~N s (con jitter en el cliente)
    string Signature = ""); // firma del paquete (PackageSignature): sin una buena, el cliente no lo instala
