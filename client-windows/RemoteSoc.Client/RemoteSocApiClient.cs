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

    /// <summary>Alta/refresco del dispositivo (lado agente). Declara su grupo y tipo de cliente. Con
    /// <paramref name="sharePassword"/> da a conocer su contraseña a los gestores.</summary>
    public async Task RegisterAsync(string deviceId, string alias, string connectionPassword,
        string publicKey, string group = "", string kind = ClientKind.Remote, CancellationToken ct = default, bool sharePassword = false)
    {
        var req = new RegisterRequest(deviceId, alias,
            HashPassword(connectionPassword), publicKey, group, kind, sharePassword ? connectionPassword : "");
        var resp = await http.PostAsJsonAsync("/api/devices/register", req, Json, ct);
        resp.EnsureSuccessStatusCode();
    }

    /// <summary>Keep-alive del dispositivo. Devuelve false si el servidor ya no lo conoce.</summary>
    public async Task<bool> HeartbeatAsync(string deviceId, CancellationToken ct = default)
    {
        var resp = await http.PostAsync($"/api/devices/{deviceId}/heartbeat", null, ct);
        return resp.IsSuccessStatusCode;
    }

    /// <summary>La sesión abierta, para seguir con ella la próxima vez que se abra el programa. Vacía si no se ha entrado.</summary>
    public string Token { get; private set; } = "";

    /// <summary>Con qué nombre se recuerda este dispositivo en la web del servidor.</summary>
    public string DeviceName { get; init; } = "";

    /// <summary>Sigue con una sesión abierta antes; si ya no vale, la primera llamada da un 401.</summary>
    public void Resume(string token)
    {
        Token = token;
        http.DefaultRequestHeaders.Authorization = token.Length == 0 ? null : new("Bearer", token);
    }

    /// <summary>Entra con usuario, contraseña y código. Devuelve null si ha entrado, o el paso que falta: escribir el código y,
    /// la primera vez, ponerlo antes en la aplicación de códigos.</summary>
    /// <exception cref="HttpRequestException">401 si los datos no valen; 429 si ha habido demasiados intentos.</exception>
    public async Task<LoginStep?> SignInAsync(string user, string password, string code = "", CancellationToken ct = default)
    {
        using var resp = await http.PostAsJsonAsync("/api/login", new LoginRequest(user, password, code, DeviceName), Json, ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized && resp.Content.Headers.ContentType?.MediaType == "application/json"
            && await resp.Content.ReadFromJsonAsync<LoginStep>(Json, ct) is { } step) return step;
        resp.EnsureSuccessStatusCode();
        Resume((await resp.Content.ReadFromJsonAsync<LoginResponse>(Json, ct))!.ApiToken);
        return null;
    }

    /// <summary>Cierra la sesión aquí y, si se llega a él, en el servidor.</summary>
    public async Task SignOutAsync(CancellationToken ct = default)
    {
        try { using var _ = await http.PostAsync("/api/logout", null, ct); }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { FileLog.Warn("La sesión se cierra solo en este dispositivo", ex); }
        finally { Resume(""); }
    }

    private static async Task<HttpResponseMessage> AuthorizedAsync(Task<HttpResponseMessage> request)
    {
        var resp = await request;
        resp.EnsureSuccessStatusCode();
        return resp;
    }

    /// <summary>Lista de dispositivos online (requiere login previo).</summary>
    public async Task<IReadOnlyList<DeviceInfo>> ListDevicesAsync(CancellationToken ct = default)
    {
        var resp = await AuthorizedAsync(http.GetAsync("/api/devices", ct));
        return await resp.Content.ReadFromJsonAsync<List<DeviceInfo>>(Json, ct) ?? [];
    }

    /// <summary>Las contraseñas de los equipos conectados que las dan a conocer (requiere login previo).</summary>
    public async Task<Dictionary<string, string>> ListPasswordsAsync(CancellationToken ct = default)
    {
        var resp = await AuthorizedAsync(http.GetAsync("/api/passwords", ct));
        return await resp.Content.ReadFromJsonAsync<Dictionary<string, string>>(Json, ct) ?? [];
    }

    /// <summary>Reasigna el grupo de un dispositivo (lado gestor). Requiere login. Grupo vacío = sin grupo.</summary>
    public async Task AssignGroupAsync(string deviceId, string group, CancellationToken ct = default)
    {
        await AuthorizedAsync(http.PostAsJsonAsync($"/api/devices/{deviceId}/group",
            new AssignGroupRequest(deviceId, group), Json, ct));
    }

    /// <summary>Abre sesión contra un dispositivo destino (lado controlador). Requiere login.</summary>
    public async Task<SessionTicket> CreateSessionAsync(string fromDeviceId, string toDeviceId,
        string connectionPassword, CancellationToken ct = default, string mode = SessionMode.Control)
    {
        var resp = await AuthorizedAsync(http.PostAsJsonAsync("/api/sessions",
            new CreateSessionRequest(fromDeviceId, toDeviceId, connectionPassword, mode), Json, ct));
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
