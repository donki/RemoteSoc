using System.Collections.Concurrent;
using System.Security.Cryptography;
using RemoteSoc.Protocol;

namespace RemoteSocServer;

/// <summary>
/// Estado en memoria de RemoteSocServer: dispositivos registrados (con keep-alive), sesiones
/// señalizadas pendientes de recoger por el agente, y tokens del API de gestión.
///
/// Es deliberadamente simple (un solo proceso, sin BD) para la Fase 1. La persistencia real
/// (SQLite/SQL Server) se conecta detrás de esta misma interfaz más adelante.
/// </summary>
public sealed class RegistryStore(TimeProvider clock, IConfiguration config)
{
    private sealed record DeviceRecord(
        string DeviceId,
        string Alias,
        string ConnectionPasswordHash,
        string PublicKey,
        string Group,
        string Kind,
        string Address,
        DateTimeOffset LastSeen,
        string ConnectionPassword);

    private readonly ConcurrentDictionary<string, DeviceRecord> _devices = new();
    private readonly ConcurrentDictionary<string, ConcurrentQueue<(SessionTicket Ticket, DateTimeOffset At)>> _pendingByDevice = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _apiTokens = new(); // token -> caducidad
    // Sesiones de la web, aparte: solo valen mientras no se renueve la contraseña con la que se entró.
    private readonly ConcurrentDictionary<string, (DateTimeOffset Expires, string Stamp)> _webTokens = new();
    // Grupos reasignados por un gestor. Tienen prioridad sobre el grupo que el equipo declara al
    // registrarse, y sobreviven a los re-registros (el equipo no puede "recuperar" su grupo solo).
    private readonly ConcurrentDictionary<string, string> _groupOverride = new();

    public TimeSpan PeerTimeout { get; } =
        TimeSpan.FromSeconds(config.GetValue("Server:PeerTimeoutSecs", 300));

    /// <summary>Un token sin usar caduca a este tiempo; cada uso lo renueva.</summary>
    public static readonly TimeSpan TokenLifetime = TimeSpan.FromHours(12);

    // Vacío = que cada extremo use la misma dirección por la que llega al API. Así el mismo servidor
    // sirve a la vez por la VPN (IP de LAN) y por Internet (IP pública).
    private string RelayHost => config["Relay:Host"] ?? "";
    private int RelayPort => config.GetValue("Relay:Port", 21117);

    // --- API de gestión ---

    public string? Login(LoginRequest req)
    {
        if (!IsApiUser(req)) return null;

        var token = RandomToken(24);
        var now = clock.GetUtcNow();
        foreach (var old in _apiTokens.Where(t => t.Value < now)) _apiTokens.TryRemove(old.Key, out _);
        _apiTokens[token] = now + TokenLifetime;
        return token;
    }

    public bool IsApiTokenValid(string? token)
    {
        if (string.IsNullOrEmpty(token) || !_apiTokens.TryGetValue(token, out var expires)) return false;
        var now = clock.GetUtcNow();
        if (expires < now) { _apiTokens.TryRemove(token, out _); return false; }
        _apiTokens[token] = now + TokenLifetime;
        return true;
    }

    /// <summary>¿Es la cuenta de gestión? Sin credenciales configuradas no entra nadie (no hay usuario ni clave por defecto).</summary>
    public bool IsApiUser(LoginRequest req) =>
        config["Api:User"] is { Length: > 0 } user && config["Api:Password"] is { Length: > 0 } pass && SameText(req.User, user) & SameText(req.Password, pass);

    // --- Sesiones de la web ---

    public string OpenWeb(string stamp)
    {
        var token = RandomToken(24);
        var now = clock.GetUtcNow();
        foreach (var old in _webTokens.Where(t => t.Value.Expires < now || t.Value.Stamp != stamp)) _webTokens.TryRemove(old.Key, out _);
        _webTokens[token] = (now + TokenLifetime, stamp);
        return token;
    }

    public bool IsWebTokenValid(string? token, string stamp)
    {
        if (string.IsNullOrEmpty(token) || !_webTokens.TryGetValue(token, out var t)) return false;
        var now = clock.GetUtcNow();
        if (t.Expires < now || t.Stamp != stamp) { _webTokens.TryRemove(token, out _); return false; }
        _webTokens[token] = (now + TokenLifetime, stamp);
        return true;
    }

    public void CloseWeb(string? token) { if (token is not null) _webTokens.TryRemove(token, out _); }

    /// <summary>La clave de acceso es correcta, o el servidor no pide ninguna.</summary>
    public bool IsAccessKeyValid(string? key) =>
        config["Server:AccessKey"] is not { Length: > 0 } expected || SameText(key, expected);

    // --- Dispositivos ---

    public void Register(RegisterRequest req, string? address = null)
    {
        _devices[req.DeviceId] = new DeviceRecord(
            req.DeviceId, req.Alias, req.ConnectionPasswordHash, req.PublicKey,
            req.Group ?? "", string.IsNullOrWhiteSpace(req.Kind) ? ClientKind.Remote : req.Kind,
            address ?? "", clock.GetUtcNow(),
            // Solo en memoria y solo si es la del hash: exportar otra no serviría de nada.
            SameText(HashPassword(req.ConnectionPassword ?? ""), req.ConnectionPasswordHash) ? req.ConnectionPassword! : "");
    }

    /// <summary>Las contraseñas de los equipos conectados que las han dado a conocer, por identificador.</summary>
    public Dictionary<string, string> Passwords() => ListOnline()
        .Select(d => (d.DeviceId, Password: _devices.TryGetValue(d.DeviceId, out var r) ? r.ConnectionPassword : ""))
        .Where(d => d.Password.Length > 0).ToDictionary(d => d.DeviceId, d => d.Password);

    /// <summary>Reasigna (o limpia, con grupo vacío) el grupo de un dispositivo. Solo gestores.
    /// Devuelve false si el dispositivo no está registrado.</summary>
    public bool AssignGroup(string deviceId, string group)
    {
        if (!_devices.ContainsKey(deviceId)) return false;
        _groupOverride[deviceId] = group ?? "";
        return true;
    }

    private string EffectiveGroup(DeviceRecord d) =>
        _groupOverride.TryGetValue(d.DeviceId, out var g) ? g : d.Group;

    public bool Heartbeat(string deviceId, string? address = null)
    {
        if (!_devices.TryGetValue(deviceId, out var d)) return false;
        _devices[deviceId] = d with
        {
            LastSeen = clock.GetUtcNow(),
            Address = string.IsNullOrWhiteSpace(address) ? d.Address : address,
        };
        return true;
    }

    public IEnumerable<DeviceInfo> ListOnline()
    {
        var cutoff = clock.GetUtcNow() - PeerTimeout;
        foreach (var d in _devices.Values)
        {
            if (d.LastSeen < cutoff)
            {
                _devices.TryRemove(d.DeviceId, out _);
                _groupOverride.TryRemove(d.DeviceId, out _);
                continue;
            }
            yield return new DeviceInfo(d.DeviceId, d.Alias, true, d.LastSeen, EffectiveGroup(d), d.Kind, d.Address);
        }
    }

    // --- Señalización de sesión ---

    /// <summary>
    /// Crea una sesión: valida que el destino existe y que la contraseña de conexión coincide,
    /// emite un token de relay aleatorio y deja al agente un billete pendiente. Devuelve el
    /// billete del controlador, o null si la validación falla.
    /// </summary>
    public SessionTicket? CreateSession(CreateSessionRequest req)
    {
        if (!_devices.TryGetValue(req.ToDeviceId, out var target)) return null;
        return SameText(HashPassword(req.ConnectionPassword), target.ConnectionPasswordHash) ? NewSession(req, target) : null;
    }

    /// <summary>Sesión de control pedida desde la web del servidor, donde ya se ha entrado con la cuenta de
    /// gestión, que puede ver las contraseñas: no hace falta volver a dar la del equipo.</summary>
    public SessionTicket? CreateWebSession(string from, string deviceId) =>
        ListOnline().Any(d => d.DeviceId == deviceId && d.Kind != ClientKind.Gateway) && _devices.TryGetValue(deviceId, out var target)
            ? NewSession(new CreateSessionRequest(from, deviceId, ""), target) : null;

    private SessionTicket NewSession(CreateSessionRequest req, DeviceRecord target)
    {
        var sessionId = RandomToken(12);
        var relayTokenHex = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(RelayProtocol.TokenSize));

        var sessionKey = RandomToken(32);
        // En cola: dos personas (o un control y un túnel) pueden pedir el mismo equipo a la vez.
        var pending = _pendingByDevice.GetOrAdd(req.ToDeviceId, _ => new());
        while (pending.Count >= MaxPending) pending.TryDequeue(out _);
        pending.Enqueue((new SessionTicket(
            sessionId, RelayHost, RelayPort, relayTokenHex, RelayProtocol.Role.Agent.ToString(),
            Peer: req.FromDeviceId, // el agente sabrá quién le controla
            SessionKey: sessionKey, Mode: req.Mode), clock.GetUtcNow()));

        return new SessionTicket(
            sessionId, RelayHost, RelayPort, relayTokenHex, RelayProtocol.Role.Controller.ToString(),
            Peer: req.ToDeviceId, SessionKey: sessionKey, PeerCertSha256: target.PublicKey, Mode: req.Mode);
    }

    private const int MaxPending = 16;
    // El relay no espera más a la pareja: un billete más viejo ya no sirve.
    private static readonly TimeSpan TicketLifetime = TimeSpan.FromSeconds(60);

    /// <summary>El agente sondea su billete pendiente más antiguo (y lo consume).</summary>
    public SessionTicket? TakePendingSession(string deviceId)
    {
        if (!_pendingByDevice.TryGetValue(deviceId, out var pending)) return null;
        while (pending.TryDequeue(out var next))
            if (clock.GetUtcNow() - next.At < TicketLifetime) return next.Ticket;
        return null;
    }

    // --- Utilidades ---

    public static string HashPassword(string password) =>
        Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(password)));

    // Comparación en tiempo constante: no deja adivinar una clave midiendo lo que tarda.
    private static bool SameText(string? a, string? b) => CryptographicOperations.FixedTimeEquals(
        SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(a ?? "")),
        SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(b ?? "")));

    private static string RandomToken(int bytes) =>
        Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(bytes));
}
