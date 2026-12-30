using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using RemoteSoc.Client;
using RemoteSoc.Protocol;

namespace RemoteSocServer;

/// <summary>
/// La web de gestión: equipos conectados, grupos, contraseñas, exportarlas cifradas y controlar un equipo
/// desde el navegador. De fábrica solo contesta a la red propia y se entra con la cuenta de gestión; al crear la
/// contraseña de «admin» (<see cref="WebAdmin"/>) se abre también a Internet y solo entra esa cuenta.
/// <para>En una sesión abierta desde aquí el servidor hace de controlador, así que la imagen pasa por él
/// descifrada; entre dos programas sigue yendo cifrada de extremo a extremo.</para>
/// </summary>
internal static class WebConsole
{
    private const string Cookie = "remotesoc-web";
    public const int MinPassphrase = 10;
    private const int MaxBrowserMessage = 1024 * 1024;

    private sealed record Device(string Id, string Alias, string Group, string Kind, string Address, bool HasPassword);
    private sealed record DeviceList(string Version, string User, string Fingerprint, IEnumerable<Device> Devices);
    private sealed record Texts(string Version, string Source, string Contact, IReadOnlyList<TextSection> News, IReadOnlyList<TextSection> Legal);
    private sealed record WebLogin(string? User, string? Password, string? Code);
    /// <summary>Falta el código; en la primera entrada, con lo que hay que poner en la aplicación de códigos.</summary>
    private sealed record SecondStep(string? Secret = null, string? Uri = null, IEnumerable<string>? Qr = null);
    private sealed record GroupRequest(string? Group);
    private sealed record ExportRequest(string? Passphrase, string? PublicKey, bool IncludeServer);

    public static void Map(WebApplication app)
    {
        var log = app.Logger;
        var config = app.Configuration;
        var admin = app.Services.GetRequiredService<WebAdmin>();
        string UserName() => admin.Exists ? WebAdmin.User : config["Api:User"] ?? "";
        app.UseWebSockets();

        app.MapGet("/", (HttpContext ctx) => Allowed(ctx, config, admin) ? Page(ctx, "index.html", "text/html; charset=utf-8") : Results.Text("RemoteSocServer up"));

        var web = app.MapGroup("/web").AddEndpointFilter(async (c, next) =>
        {
            var ctx = c.HttpContext;
            if (!Allowed(ctx, config, admin)) return Results.NotFound();
            Harden(ctx);
            // Otra página no puede usar la sesión abierta en este navegador.
            if ((ctx.Request.Method != HttpMethods.Get || ctx.WebSockets.IsWebSocketRequest) && !SameOrigin(ctx.Request)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            return await next(c);
        });
        web.MapGet("/app.js", (HttpContext ctx) => Page(ctx, "app.js", "text/javascript; charset=utf-8"));
        web.MapGet("/app.css", (HttpContext ctx) => Page(ctx, "app.css", "text/css; charset=utf-8"));
        web.MapGet("/icon.png", (HttpContext ctx) => Page(ctx, "icon.png", "image/png"));

        web.MapPost("/login", (WebLogin req, HttpContext ctx, RegistryStore store, AttemptLimiter limiter) =>
        {
            var ip = Address(ctx)?.ToString();
            // Los códigos fallados cuentan también juntos: con la contraseña, cambiar de IP no da más intentos.
            if (limiter.IsBlocked(ip) || !string.IsNullOrWhiteSpace(req.Code) && limiter.IsBlocked(CodeAttempts)) return Results.StatusCode(StatusCodes.Status429TooManyRequests);
            var (result, secret) = admin.Exists ? admin.TryEnter(req.User?.Trim(), req.Password, req.Code)
                : (store.IsApiUser(new LoginRequest(req.User ?? "", req.Password ?? "")) ? WebAdmin.SignIn.Ok : WebAdmin.SignIn.Wrong, null);
            if (result == WebAdmin.SignIn.NeedsCode) return Results.Ok(new SecondStep());
            if (result == WebAdmin.SignIn.NeedsSetup) return Results.Ok(Setup(secret!, ctx.Request.Host.Host));
            if (result != WebAdmin.SignIn.Ok)
            {
                limiter.Failed(ip);
                if (result == WebAdmin.SignIn.WrongCode) limiter.Failed(CodeAttempts);
                log.LogWarning("Web: entrada RECHAZADA para '{User}' desde {Ip}", req.User, ip);
                return Results.Unauthorized();
            }
            limiter.Succeeded(ip);
            limiter.Succeeded(CodeAttempts);
            log.LogInformation("Web: entra '{User}' desde {Ip}", req.User, ip);
            ctx.Response.Cookies.Append(Cookie, store.OpenWeb(admin.Stamp), new CookieOptions { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = "/web" });
            return Results.NoContent();
        });

        var signedIn = web.MapGroup("").AddEndpointFilter(async (c, next) =>
            c.HttpContext.RequestServices.GetRequiredService<RegistryStore>().IsWebTokenValid(c.HttpContext.Request.Cookies[Cookie], admin.Stamp)
                ? await next(c) : Results.Unauthorized());

        signedIn.MapPost("/logout", (HttpContext ctx, RegistryStore store) =>
        {
            store.CloseWeb(ctx.Request.Cookies[Cookie]);
            ctx.Response.Cookies.Delete(Cookie, new CookieOptions { Path = "/web", Secure = true });
            return Results.NoContent();
        });

        // Novedades y textos legales, los mismos que enseñan los programas.
        signedIn.MapGet("/texts/{language}", (string language) => Results.Ok(new Texts(AppVersion.Current, AppTexts.SourceUrl, AppTexts.ContactEmail,
            AppTexts.News(language), AppTexts.Legal(language))));

        signedIn.MapGet("/devices", (RegistryStore store, X509Certificate2 certificate) =>
        {
            var known = store.Passwords();
            return Results.Ok(new DeviceList(AppVersion.Current, UserName(), SelfSignedCert.Fingerprint(certificate), store.ListOnline()
                .Select(d => new Device(d.DeviceId, d.Alias, d.Group, d.Kind, d.Address, known.ContainsKey(d.DeviceId)))));
        });

        signedIn.MapPost("/devices/{id}/group", (string id, GroupRequest req, RegistryStore store) =>
            store.AssignGroup(id, (req.Group ?? "").Trim()) ? Results.NoContent() : Results.NotFound());

        // POST y no GET: así no queda en el historial ni en la caché del navegador.
        signedIn.MapPost("/devices/{id}/password", (string id, HttpContext ctx, RegistryStore store) =>
        {
            if (!store.Passwords().TryGetValue(id, out var password)) return Results.NotFound();
            log.LogInformation("Web: contraseña de {DeviceId} consultada desde {Ip}", id, Address(ctx));
            return Results.Text(password);
        });

        signedIn.MapPost("/export", (ExportRequest req, HttpContext ctx, RegistryStore store, X509Certificate2 certificate) =>
        {
            // Con el código de un cliente solo lo abre ese cliente; si no, con una frase.
            bool forClient = !string.IsNullOrWhiteSpace(req.PublicKey);
            if (!forClient && (req.Passphrase ?? "").Length < MinPassphrase) return Results.BadRequest();
            var export = new ConfigExport { DevicePasswords = store.Passwords() };
            if (req.IncludeServer)
                (export.Server, export.AccessKey, export.ServerCertSha256, export.ApiUser, export.ApiPassword) =
                    ($"https://{ctx.Request.Host}", config["Server:AccessKey"] ?? "", SelfSignedCert.Fingerprint(certificate), config["Api:User"] ?? "", config["Api:Password"] ?? "");
            string file;
            try { file = forClient ? export.EncryptFor(req.PublicKey!, certificate) : export.Encrypt(req.Passphrase!); }
            catch (CryptographicException) { return Results.BadRequest(); }   // no es el código de un cliente
            log.LogWarning("Web: exportadas las contraseñas de {Count} equipos (con los datos del servidor: {Server}) desde {Ip}", export.DevicePasswords.Count, req.IncludeServer, Address(ctx));
            return Results.File(System.Text.Encoding.UTF8.GetBytes(file), "application/octet-stream", "remotesoc.socconf");
        });

        // Con HTTP/2 el navegador abre el WebSocket con CONNECT; con HTTP/1.1, con GET.
        signedIn.MapMethods("/remote/{id}", [HttpMethods.Get, HttpMethods.Connect], async (string id, HttpContext ctx, RegistryStore store, IHostApplicationLifetime life) =>
        {
            if (!ctx.WebSockets.IsWebSocketRequest) return Results.BadRequest();
            var ip = Address(ctx);
            if (store.CreateWebSession($"WEB {UserName()} ({ip})", id) is not { } ticket) return Results.NotFound();
            log.LogInformation("Web: control de {DeviceId} desde {Ip} (sesión {Session})", id, ip, ticket.SessionId);
            using var browser = await ctx.WebSockets.AcceptWebSocketAsync();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted, life.ApplicationStopping);
            try
            {
                using var relay = await RelayConnection.OpenAsync(ticket with { RelayHost = "127.0.0.1" }, stop.Token);
                await BridgeAsync(relay.Stream, ticket, browser, stop);
            }
            catch (Exception ex) when (ex is IOException or SocketException or WebSocketException or OperationCanceledException or AuthenticationException or InvalidDataException)
            {
                log.LogInformation("Web: la sesión {Session} se ha cortado ({Reason})", ticket.SessionId, ex.Message);
            }
            if (browser.State is WebSocketState.Open or WebSocketState.CloseReceived)
                try
                {
                    using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    await browser.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, limit.Token);
                }
                catch (Exception ex) when (ex is WebSocketException or OperationCanceledException) { }
            log.LogInformation("Web: fin del control de {DeviceId} (sesión {Session})", id, ticket.SessionId);
            return Results.Empty;
        });
    }

    private const string CodeAttempts = "códigos de la web";

    private static SecondStep Setup(byte[] secret, string host)
    {
        var text = Totp.ToBase32(secret);
        var uri = $"otpauth://totp/RemoteSoc:{WebAdmin.User}%40{Uri.EscapeDataString(host)}?secret={text}&issuer=RemoteSoc";
        using var qr = new QRCoder.QRCodeGenerator().CreateQrCode(uri, QRCoder.QRCodeGenerator.ECCLevel.M);
        return new SecondStep(text, uri, qr.ModuleMatrix.Select(row => string.Concat(row.Cast<bool>().Select(on => on ? '1' : '0'))));
    }

    // --- Quién puede ---

    /// <summary>IP de origen, en IPv4 cuando llega como IPv4 dentro de IPv6.</summary>
    public static IPAddress? Address(HttpContext ctx) =>
        ctx.Connection.RemoteIpAddress is { IsIPv4MappedToIPv6: true } mapped ? mapped.MapToIPv4() : ctx.Connection.RemoteIpAddress;

    private static bool Allowed(HttpContext ctx, IConfiguration config, WebAdmin admin) => config.GetValue("Web:Enabled", true)
        && (config.GetValue("Web:Internet", false) || admin.Exists && !config.GetValue("Web:LocalOnly", false) || Address(ctx) is { } ip && IsPrivate(ip));

    /// <summary>Este equipo, la red local o la VPN.</summary>
    internal static bool IsPrivate(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip)) return true;
        if (ip.AddressFamily == AddressFamily.InterNetworkV6) return ip.IsIPv6LinkLocal || ip.IsIPv6UniqueLocal;
        return ip.GetAddressBytes() is [10, ..] or [192, 168, ..] or [172, >= 16 and <= 31, ..] or [169, 254, ..];
    }

    private static bool SameOrigin(HttpRequest r) =>
        r.Headers.Origin.ToString().Equals($"https://{r.Host.Value}", StringComparison.OrdinalIgnoreCase);

    private static void Harden(HttpContext ctx)
    {
        var h = ctx.Response.Headers;
        h.ContentSecurityPolicy = "default-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
        h.XContentTypeOptions = "nosniff";
        h["Referrer-Policy"] = "no-referrer";
        h.CacheControl = "no-store";
    }

    private static IResult Page(HttpContext ctx, string name, string type)
    {
        Harden(ctx);
        return Results.Stream(typeof(WebConsole).Assembly.GetManifestResourceStream("web/" + name)!, type);
    }

    // --- Control desde el navegador ---

    // Un mensaje de WebSocket = [1 byte tipo][contenido], los mismos de SessionChannel. Solo pasan estos.
    private static bool ToBrowser(SessionMessageType t) => t is SessionMessageType.VideoConfig or SessionMessageType.VideoFrame or SessionMessageType.VideoPatch
        or SessionMessageType.FrameEnd or SessionMessageType.MonitorInfo or SessionMessageType.ClipboardText or SessionMessageType.TextFocus or SessionMessageType.Pong;

    private static bool ToDevice(SessionMessageType t) => t is SessionMessageType.Input or SessionMessageType.FrameAck or SessionMessageType.SelectMonitor
        or SessionMessageType.SetQuality or SessionMessageType.ClipboardText or SessionMessageType.Ping;

    internal static async Task BridgeAsync(Stream relay, SessionTicket ticket, WebSocket browser, CancellationTokenSource stop)
    {
        // Mientras el equipo no contesta ya se escucha al navegador: si cierra la página, se suelta todo.
        var ready = new TaskCompletionSource<SessionChannel>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fromBrowser = PumpBrowserAsync(browser, ready.Task, stop.Token);
        var fromDevice = PumpDeviceAsync(relay, ticket, browser, ready, stop.Token);
        var first = await Task.WhenAny(fromBrowser, fromDevice);
        await stop.CancelAsync();
        try { await Task.WhenAll(fromBrowser, fromDevice); } catch when (first.IsCompletedSuccessfully) { }
    }

    private static async Task PumpDeviceAsync(Stream relay, SessionTicket ticket, WebSocket browser, TaskCompletionSource<SessionChannel> ready, CancellationToken ct)
    {
        await using var ssl = new SslStream(relay, leaveInnerStreamOpen: true, (_, cert, _, _) =>
            SelfSignedCert.IsTrusted(cert, ticket.PeerCertSha256, acceptSelfSigned: false, systemValid: false));
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "RemoteSoc", EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13 }, ct);
        var channel = new SessionChannel(ssl);
        await channel.SendAuthAsync(ticket.SessionKey, ct);
        ready.SetResult(channel);
        while (await channel.ReadAsync(ct) is var (type, payload))
        {
            if (type == SessionMessageType.Ping) await channel.SendPongAsync(payload, ct);
            else if (ToBrowser(type))
            {
                await browser.SendAsync(new[] { (byte)type }, WebSocketMessageType.Binary, endOfMessage: false, ct);
                await browser.SendAsync(payload, WebSocketMessageType.Binary, endOfMessage: true, ct);
            }
        }
    }

    private static async Task PumpBrowserAsync(WebSocket browser, Task<SessionChannel> ready, CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        while (true)
        {
            var r = await browser.ReceiveAsync(buffer, ct);
            if (r.MessageType == WebSocketMessageType.Close) return;
            if (message.Length + r.Count > MaxBrowserMessage) throw new InvalidDataException("Mensaje demasiado grande.");
            message.Write(buffer, 0, r.Count);
            if (!r.EndOfMessage) continue;
            var all = message.ToArray();
            message.SetLength(0);
            // Antes de estar conectado no hay nada que mandar al equipo.
            if (all.Length > 0 && ready.IsCompletedSuccessfully && ToDevice((SessionMessageType)all[0]))
                await ready.Result.SendAsync((SessionMessageType)all[0], all[1..], ct);
        }
    }
}
