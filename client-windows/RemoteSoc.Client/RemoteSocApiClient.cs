using System.Net.Http.Json;
using System.Text.Json;
using RemoteSoc.Protocol;

namespace RemoteSoc.Client;

/// <summary>
/// Cliente del plano de control de RemoteSoc (HTTP/JSON contra RemoteSocServer). Lo usan tanto el
/// agente (registro + heartbeat + sondeo de sesiones) como el controlador (login + lista +
/// abrir sesión). Es agnóstico de plataforma: lo comparten el cliente Windows y, en Fase 2,
/// el de Android.
/// </summary>
public sealed class RemoteSocApiClient(HttpClient http)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private string? _apiToken;

    /// <summary>Alta/refresco del dispositivo (lado agente). Declara su grupo y tipo de cliente.</summary>
    public async Task RegisterAsync(string deviceId, string alias, string connectionPassword,
        string publicKey, string group = "", string kind = ClientKind.Remote, CancellationToken ct = default)
    {
        var req = new RegisterRequest(deviceId, alias,
            HashPassword(connectionPassword), publicKey, group, kind);
        var resp = await http.PostAsJsonAsync("/api/devices/register", req, Json, ct);
        resp.EnsureSuccessStatusCode();
    }

    /// <summary>Keep-alive del dispositivo. Devuelve false si el servidor ya no lo conoce.</summary>
    public async Task<bool> HeartbeatAsync(string deviceId, CancellationToken ct = default)
    {
        var resp = await http.PostAsync($"/api/devices/{deviceId}/heartbeat", null, ct);
        return resp.IsSuccessStatusCode;
    }

    /// <summary>Login del API de gestión; guarda el bearer para las llamadas autenticadas.</summary>
    public async Task LoginAsync(string user, string password, CancellationToken ct = default)
    {
        var resp = await http.PostAsJsonAsync("/api/login", new LoginRequest(user, password), Json, ct);
        resp.EnsureSuccessStatusCode();
        _apiToken = (await resp.Content.ReadFromJsonAsync<LoginResponse>(Json, ct))!.ApiToken;
        http.DefaultRequestHeaders.Authorization = new("Bearer", _apiToken);
    }

    /// <summary>Lista de dispositivos online (requiere login previo).</summary>
    public async Task<IReadOnlyList<DeviceInfo>> ListDevicesAsync(CancellationToken ct = default)
    {
        var list = await http.GetFromJsonAsync<List<DeviceInfo>>("/api/devices", Json, ct);
        return list ?? [];
    }

    /// <summary>Reasigna el grupo de un dispositivo (lado gestor). Requiere login. Grupo vacío = sin grupo.</summary>
    public async Task AssignGroupAsync(string deviceId, string group, CancellationToken ct = default)
    {
        var resp = await http.PostAsJsonAsync($"/api/devices/{deviceId}/group",
            new AssignGroupRequest(deviceId, group), Json, ct);
        resp.EnsureSuccessStatusCode();
    }

    /// <summary>Abre sesión contra un dispositivo destino (lado controlador). Requiere login.</summary>
    public async Task<SessionTicket> CreateSessionAsync(string fromDeviceId, string toDeviceId,
        string connectionPassword, CancellationToken ct = default, string mode = SessionMode.Control)
    {
        var resp = await http.PostAsJsonAsync("/api/sessions",
            new CreateSessionRequest(fromDeviceId, toDeviceId, connectionPassword, mode), Json, ct);
        resp.EnsureSuccessStatusCode();
        return WithRelayHost((await resp.Content.ReadFromJsonAsync<SessionTicket>(Json, ct))!, resp);
    }

    /// <summary>El agente sondea su billete de sesión pendiente. Null si no hay ninguno.</summary>
    public async Task<SessionTicket?> GetPendingSessionAsync(string deviceId, CancellationToken ct = default)
    {
        var resp = await http.GetAsync($"/api/sessions/pending/{deviceId}", ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.NoContent) return null;
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<SessionTicket>(Json, ct) is { } t ? WithRelayHost(t, resp) : null;
    }

    // Sin dirección en el billete, el relay está donde el API: por la VPN, la IP de LAN; por
    // Internet, la pública.
    private SessionTicket WithRelayHost(SessionTicket t, HttpResponseMessage resp) =>
        string.IsNullOrWhiteSpace(t.RelayHost)
            ? t with { RelayHost = (resp.RequestMessage?.RequestUri ?? http.BaseAddress!).Host } : t;

    // --- Autoactualización ---

    /// <summary>Consulta si hay actualización para la plataforma/versión dadas. Null si está deshabilitada.</summary>
    public async Task<UpdateManifest?> CheckUpdateAsync(string platform, string version, CancellationToken ct = default)
    {
        var resp = await http.GetAsync($"/api/update/check?platform={platform}&version={Uri.EscapeDataString(version)}", ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<UpdateManifest>(Json, ct);
    }

    /// <summary>
    /// Descarga el artefacto de actualización a <paramref name="destPath"/>. Devuelve true si se
    /// descargó; false si el servidor pide reintentar más tarde (503, sin ranura de rollout).
    /// </summary>
    public async Task<bool> DownloadUpdateAsync(string platform, string destPath, CancellationToken ct = default)
    {
        using var resp = await http.GetAsync($"/api/update/download?platform={platform}",
            HttpCompletionOption.ResponseHeadersRead, ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.ServiceUnavailable) return false;
        resp.EnsureSuccessStatusCode();
        await using var src = await resp.Content.ReadAsStreamAsync(ct);
        await using var dst = File.Create(destPath);
        await src.CopyToAsync(dst, ct);
        return true;
    }

    private static string HashPassword(string password) =>
        Convert.ToHexStringLower(
            System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(password)));
}
