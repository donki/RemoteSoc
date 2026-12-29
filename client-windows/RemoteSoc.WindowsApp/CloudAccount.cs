using RemoteSoc.Client;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RemoteSoc.WindowsApp;

/// <summary>Con quién se entra: identificadores públicos de la aplicación, direcciones y permisos.</summary>
internal sealed record CloudProvider(string Name, string ClientId, string ClientSecret, string AuthorizeUrl, string TokenUrl, string Scopes, string Extra = "")
{
    public const string Google = "Google Drive", Microsoft = "OneDrive";
    /// <summary>Permiso sin el que no hay carpeta (Google deja desmarcarlo al entrar).</summary>
    public string FolderScope => Scopes.Split(' ')[^1];

    /// <summary>Solo la carpeta propia de la aplicación: ni el resto de Drive ni el de OneDrive.</summary>
    public static CloudProvider ForGoogle(string clientId, string secret) => new(Google, clientId, secret,
        "https://accounts.google.com/o/oauth2/v2/auth", "https://oauth2.googleapis.com/token",
        "openid email https://www.googleapis.com/auth/drive.appdata", "&access_type=offline&prompt=consent");

    public static CloudProvider ForMicrosoft(string clientId) => new(Microsoft, clientId, "",
        "https://login.microsoftonline.com/common/oauth2/v2.0/authorize", "https://login.microsoftonline.com/common/oauth2/v2.0/token",
        "openid email offline_access Files.ReadWrite.AppFolder", "&prompt=select_account");
}

/// <summary>Lo que devuelve el proveedor; se guarda cifrado con la cuenta de Windows.</summary>
internal sealed record CloudTokens(string Access, string Refresh, DateTimeOffset ExpiresAt, string Email);

/// <summary>Un error de la nube contado en una frase; <see cref="Exception.Message"/> no lleva nunca tokens.</summary>
internal sealed class CloudException(string message, bool signInAgain = false, Exception? inner = null) : Exception(message, inner)
{
    public bool SignInAgain { get; } = signInAgain;
}

/// <summary>
/// Entrada con Google o Microsoft (OAuth 2.0 con PKCE) por el navegador del sistema, y los dos ficheros
/// HTTP que hacen falta: bajar y subir la configuración en la carpeta de la aplicación.
/// </summary>
internal sealed class CloudAccount(HttpClient http, CloudProvider provider, Action<Uri> openBrowser)
{
    public const string FileName = "remotesoc.socconf";
    private static readonly TimeSpan SignInLimit = TimeSpan.FromMinutes(5);

    /// <summary>Lo último que dio el proveedor (cambia al renovarse).</summary>
    public CloudTokens? Tokens { get; set; }
    public event Action<CloudTokens>? TokensChanged;

    // ------------------------------------------------------------------ entrar

    public async Task SignInAsync(CancellationToken ct = default)
    {
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var state = Base64Url(RandomNumberGenerator.GetBytes(16));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var redirect = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/auth/";
        openBrowser(new Uri($"{provider.AuthorizeUrl}?client_id={Uri.EscapeDataString(provider.ClientId)}&response_type=code" +
            $"&redirect_uri={Uri.EscapeDataString(redirect)}&scope={Uri.EscapeDataString(provider.Scopes)}" +
            $"&code_challenge={Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))}&code_challenge_method=S256&state={state}{provider.Extra}"));

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(SignInLimit);
        Dictionary<string, string> answer;
        try { answer = await WaitAnswerAsync(listener, state, limit.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new CloudException(L.T("No se ha terminado de entrar en el navegador.")); }
        if (!answer.TryGetValue("code", out var code)) throw new CloudException($"{provider.Name}: {answer.GetValueOrDefault("error_description") ?? answer.GetValueOrDefault("error") ?? "sin respuesta"}");
        await TokenAsync(new() { ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = redirect, ["code_verifier"] = verifier }, ct);
    }

    // Servidor de un solo uso en 127.0.0.1: atiende hasta que llega la respuesta con NUESTRO state.
    private static async Task<Dictionary<string, string>> WaitAnswerAsync(TcpListener listener, string state, CancellationToken ct)
    {
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync(ct);
            using var one = CancellationTokenSource.CreateLinkedTokenSource(ct);
            one.CancelAfter(TimeSpan.FromSeconds(10));   // una conexión muda no bloquea la entrada
            try
            {
                var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
                var line = await reader.ReadLineAsync(one.Token) ?? "";
                while (await reader.ReadLineAsync(one.Token) is { Length: > 0 }) { }
                var target = line.Split(' ') is { Length: >= 2 } parts && parts[0] == "GET" ? parts[1] : "";
                int q = target.IndexOf('?');
                var values = target.StartsWith("/auth/", StringComparison.Ordinal) && q > 0
                    ? target[(q + 1)..].Split('&').Select(p => p.Split('=', 2)).Where(p => p.Length == 2)
                        .GroupBy(p => p[0]).ToDictionary(g => g.Key, g => Uri.UnescapeDataString(g.First()[1].Replace('+', ' ')))
                    : [];
                bool ours = values.GetValueOrDefault("state") == state;
                var html = ours ? "<!doctype html><meta charset=utf-8><title>RemoteSoc</title><body style='font-family:Segoe UI,sans-serif;text-align:center;margin-top:20vh'><h1>RemoteSoc</h1><p>Ya puedes cerrar esta pestaña.<br>You can close this tab.</p>" : "";
                var body = Encoding.UTF8.GetBytes(html);
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {(ours ? "200 OK" : "404 Not Found")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n"), one.Token);
                await stream.WriteAsync(body, one.Token);
                if (ours) return values;
            }
            catch (Exception ex) when (ex is IOException || ex is OperationCanceledException && !ct.IsCancellationRequested) { }
        }
    }

    private async Task<string> AccessAsync(CancellationToken ct)
    {
        if (Tokens is null) throw new CloudException(L.T("No has entrado en la nube."), signInAgain: true);
        if (Tokens.ExpiresAt <= DateTimeOffset.UtcNow.AddMinutes(2))
            await TokenAsync(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = Tokens.Refresh, ["scope"] = provider.Scopes }, ct);
        return Tokens.Access;
    }

    private async Task TokenAsync(Dictionary<string, string> form, CancellationToken ct)
    {
        form["client_id"] = provider.ClientId;
        if (provider.ClientSecret.Length > 0) form["client_secret"] = provider.ClientSecret;
        using var response = await http.PostAsync(provider.TokenUrl, new FormUrlEncodedContent(form), ct);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        string Text(string name) => doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
        if (!response.IsSuccessStatusCode)
        {
            FileLog.Warn($"Nube: {provider.Name} rechaza el token ({(int)response.StatusCode} {Text("error")})");
            throw new CloudException($"{provider.Name}: {Text("error")} {Text("error_description").ReplaceLineEndings(" ").Split(". ")[0]}".Trim(), signInAgain: Text("error") == "invalid_grant");
        }
        if (!Text("scope").Contains(provider.FolderScope, StringComparison.OrdinalIgnoreCase))
            throw new CloudException(L.T("Falta el permiso para guardar en {0}. Entra otra vez y déjalo marcado.", provider.Name), signInAgain: true);
        var refresh = Text("refresh_token");
        Tokens = new(Text("access_token"), refresh.Length > 0 ? refresh : Tokens?.Refresh ?? "",
            DateTimeOffset.UtcNow.AddSeconds(doc.RootElement.TryGetProperty("expires_in", out var e) ? e.GetInt32() : 3600),
            EmailOf(Text("id_token")) is { Length: > 0 } email ? email : Tokens?.Email ?? "");
        TokensChanged?.Invoke(Tokens);
    }

    // Solo para enseñar con qué cuenta se ha entrado; no se usa para decidir nada.
    private static string EmailOf(string idToken)
    {
        try
        {
            var p = idToken.Split('.')[1].Replace('-', '+').Replace('_', '/');
            using var doc = JsonDocument.Parse(Convert.FromBase64String(p.PadRight((p.Length + 3) / 4 * 4, '=')));
            foreach (var claim in new[] { "email", "preferred_username" })
                if (doc.RootElement.TryGetProperty(claim, out var v) && v.GetString() is { Length: > 0 } s) return s;
        }
        catch (Exception ex) when (ex is FormatException or JsonException or IndexOutOfRangeException) { }
        return "";
    }

    // ------------------------------------------------------------------ el fichero

    private const string Drive = "https://www.googleapis.com/drive/v3/files", Graph = "https://graph.microsoft.com/v1.0/me/drive";
    private bool IsGoogle => provider.Name == CloudProvider.Google;

    /// <summary>El fichero guardado, o null si todavía no hay ninguno.</summary>
    public async Task<string?> DownloadAsync(CancellationToken ct = default)
    {
        if (await FindAsync(ct) is not { } id) return null;
        return await SendAsync(HttpMethod.Get, IsGoogle ? $"{Drive}/{id}?alt=media" : $"{Graph}/items/{id}/content", null, ct);
    }

    public async Task UploadAsync(string content, CancellationToken ct = default)
    {
        var body = new StringContent(content, Encoding.UTF8, "application/octet-stream");
        if (!IsGoogle) { await SendAsync(HttpMethod.Put, $"{Graph}/special/approot:/{FileName}:/content", body, ct); return; }
        if (await FindAsync(ct) is { } id) { await SendAsync(HttpMethod.Patch, $"https://www.googleapis.com/upload/drive/v3/files/{id}?uploadType=media", body, ct); return; }
        var parts = new MultipartContent("related")
        {
            new StringContent(JsonSerializer.Serialize(new { name = FileName, parents = new[] { "appDataFolder" } }), Encoding.UTF8, "application/json"),
            body,
        };
        await SendAsync(HttpMethod.Post, "https://www.googleapis.com/upload/drive/v3/files?uploadType=multipart", parts, ct);
    }

    private async Task<string?> FindAsync(CancellationToken ct)
    {
        var q = Uri.EscapeDataString($"name = '{FileName}' and trashed = false");
        var json = await SendAsync(HttpMethod.Get, IsGoogle ? $"{Drive}?spaces=appDataFolder&q={q}&orderBy=modifiedTime%20desc&fields=files(id)"
            : $"{Graph}/special/approot:/{FileName}?select=id", null, ct, missingIsNull: true);
        if (json is null) return null;
        using var doc = JsonDocument.Parse(json);
        if (!IsGoogle) return doc.RootElement.GetProperty("id").GetString();   // por ruta, OneDrive contesta 400 al bajar el contenido
        var files = doc.RootElement.GetProperty("files");
        return files.GetArrayLength() == 0 ? null : files[0].GetProperty("id").GetString();
    }

    private async Task<string?> SendAsync(HttpMethod method, string url, HttpContent? body, CancellationToken ct, bool missingIsNull = false)
    {
        using var request = new HttpRequestMessage(method, url) { Content = body };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await AccessAsync(ct));
        using var response = await http.SendAsync(request, ct);
        if (missingIsNull && response.StatusCode == HttpStatusCode.NotFound) return null;
        var text = await response.Content.ReadAsStringAsync(ct);
        if (response.IsSuccessStatusCode) return text;
        FileLog.Warn($"Nube: {provider.Name} contesta {(int)response.StatusCode} a {method}: {(text.Length > 500 ? text[..500] : text)}");
        throw new CloudException(response.StatusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => L.T("{0} no da permiso para guardar. Entra otra vez.", provider.Name),
            HttpStatusCode.InsufficientStorage => L.T("No queda sitio en {0}.", provider.Name),
            _ => L.T("{0} no ha podido atender la petición ({1}). Inténtalo más tarde.", provider.Name, (int)response.StatusCode),
        }, signInAgain: response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);
    }

    private static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
