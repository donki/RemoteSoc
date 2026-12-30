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
/// desde el navegador. De fábrica solo contesta a la red propia y se entra con la cuenta de la configuración; al crear la
/// contraseña de «admin» se abre también a Internet y solo entran los usuarios (<see cref="UserStore"/>), que gestiona quien es administrador.
/// <para>En una sesión abierta desde aquí el servidor hace de controlador, así que la imagen pasa por él
/// descifrada; entre dos programas sigue yendo cifrada de extremo a extremo.</para>
/// </summary>
internal static class WebConsole
{
    private const string Cookie = "remotesoc-web";
    public const int MinPassphrase = 10;
    private const int MaxBrowserMessage = 1024 * 1024;

    private sealed record Device(string Id, string Alias, string Group, string Kind, string Address, bool HasPassword);
    private sealed record DeviceList(string Version, string User, bool Admin, bool Personal, string Fingerprint, IEnumerable<Device> Devices);
    private sealed record Texts(string Version, string Source, string Contact, IReadOnlyList<TextSection> News, IReadOnlyList<TextSection> Legal);
    private sealed record UserList(string Me, bool SharedAccount, IEnumerable<UserStore.User> Users);
    private sealed record NewUser(string? Name, bool Admin);
    private sealed record Access(bool Admin, bool Enabled);
    private sealed record Shared(bool Allowed);
    private sealed record OwnPassword(string? Current, string? Password);
    private sealed record GroupRequest(string? Group);
    private sealed record ExportRequest(string? Passphrase, string? PublicKey, bool IncludeServer);

    public static void Map(WebApplication app)
    {
        var log = app.Logger;
        var config = app.Configuration;
        var users = app.Services.GetRequiredService<UserStore>();
        // La cuenta de la configuración solo vale aquí mientras no haya usuarios.
        string? Stamp(string user) => user == RegistryStore.Shared ? users.Exists ? null : "" : users.Stamp(user);
        string? UserOf(HttpContext ctx) => ctx.RequestServices.GetRequiredService<RegistryStore>().WebSessions.UserOf(ctx.Request.Cookies[Cookie], Stamp);
        string Me(HttpContext ctx) => ctx.Items[Cookie] as string ?? "";
        string NameOf(HttpContext ctx) => Me(ctx) is { Length: > 0 } user ? user : config["Api:User"] ?? "";
        void OpenSession(HttpContext ctx, RegistryStore store, string user) => ctx.Response.Cookies.Append(Cookie, store.WebSessions.Open(user, Stamp(user) ?? ""),
            new CookieOptions { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = "/web" });
        app.UseWebSockets();

        app.MapGet("/", (HttpContext ctx) => Allowed(ctx, config, users) ? Page(ctx, "index.html", "text/html; charset=utf-8") : Results.Text("RemoteSocServer up"));

        var web = app.MapGroup("/web").AddEndpointFilter(async (c, next) =>
        {
            var ctx = c.HttpContext;
            if (!Allowed(ctx, config, users)) return Results.NotFound();
            Harden(ctx);
            // Otra página no puede usar la sesión abierta en este navegador.
            if ((ctx.Request.Method != HttpMethods.Get || ctx.WebSockets.IsWebSocketRequest) && !SameOrigin(ctx.Request)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            return await next(c);
        });
        web.MapGet("/app.js", (HttpContext ctx) => Page(ctx, "app.js", "text/javascript; charset=utf-8"));
        web.MapGet("/app.css", (HttpContext ctx) => Page(ctx, "app.css", "text/css; charset=utf-8"));
        web.MapGet("/icon.png", (HttpContext ctx) => Page(ctx, "icon.png", "image/png"));

        web.MapPost("/login", (LoginRequest req, HttpContext ctx, RegistryStore store, AttemptLimiter limiter) =>
        {
            // En la web la cuenta de la configuración deja de valer en cuanto hay usuarios: se marca como entrada de persona.
            var (user, step, refused) = SignIn(ctx, req with { Code = req.Code ?? "" }, store, users, limiter, log);
            if (step is not null) return Results.Ok(step);
            if (refused is not null) return refused;
            OpenSession(ctx, store, user!);
            return Results.NoContent();
        });

        var signedIn = web.MapGroup("").AddEndpointFilter(async (c, next) =>
        {
            if (UserOf(c.HttpContext) is not { } user) return Results.Unauthorized();
            c.HttpContext.Items[Cookie] = user;
            return await next(c);
        });

        signedIn.MapPost("/logout", (HttpContext ctx, RegistryStore store) =>
        {
            store.WebSessions.Close(ctx.Request.Cookies[Cookie]);
            ctx.Response.Cookies.Delete(Cookie, new CookieOptions { Path = "/web", Secure = true });
            return Results.NoContent();
        });

        // Novedades y textos legales, los mismos que enseñan los programas.
        signedIn.MapGet("/texts/{language}", (string language) => Results.Ok(new Texts(AppVersion.Current, AppTexts.SourceUrl, AppTexts.ContactEmail,
            AppTexts.News(language), AppTexts.Legal(language))));

        signedIn.MapGet("/devices", (HttpContext ctx, RegistryStore store, X509Certificate2 certificate) =>
        {
            var known = store.Passwords();
            return Results.Ok(new DeviceList(AppVersion.Current, NameOf(ctx), users.Find(Me(ctx)) is { IsAdmin: true }, users.Exists, SelfSignedCert.Fingerprint(certificate), store.ListOnline()
                .Select(d => new Device(d.DeviceId, d.Alias, d.Group, d.Kind, d.Address, known.ContainsKey(d.DeviceId)))));
        });

        signedIn.MapPost("/devices/{id}/group", (string id, GroupRequest req, RegistryStore store) =>
            store.AssignGroup(id, (req.Group ?? "").Trim()) ? Results.NoContent() : Results.NotFound());

        // POST y no GET: así no queda en el historial ni en la caché del navegador.
        signedIn.MapPost("/devices/{id}/password", (string id, HttpContext ctx, RegistryStore store) =>
        {
            if (!store.Passwords().TryGetValue(id, out var password)) return Results.NotFound();
            log.LogInformation("Web: contraseña de {DeviceId} consultada por '{User}' desde {Ip}", id, NameOf(ctx), Address(ctx));
            return Results.Text(password);
        });

        signedIn.MapPost("/export", (ExportRequest req, HttpContext ctx, RegistryStore store, X509Certificate2 certificate) =>
        {
            // Con el código de un cliente solo lo abre ese cliente; si no, con una frase.
            bool forClient = !string.IsNullOrWhiteSpace(req.PublicKey);
            if (!forClient && (req.Passphrase ?? "").Length < MinPassphrase) return Results.BadRequest();
            // La cuenta de la configuración no se exporta: cada persona entra en los programas con la suya.
            var export = new ConfigExport { DevicePasswords = store.Passwords() };
            if (req.IncludeServer)
                (export.Server, export.AccessKey, export.ServerCertSha256) = ($"https://{ctx.Request.Host}", config["Server:AccessKey"] ?? "", SelfSignedCert.Fingerprint(certificate));
            string file;
            try { file = forClient ? export.EncryptFor(req.PublicKey!, certificate) : export.Encrypt(req.Passphrase!); }
            catch (CryptographicException) { return Results.BadRequest(); }   // no es el código de un cliente
            log.LogWarning("Web: '{User}' exporta las contraseñas de {Count} equipos (con los datos del servidor: {Server}) desde {Ip}", NameOf(ctx), export.DevicePasswords.Count, req.IncludeServer, Address(ctx));
            return Results.File(System.Text.Encoding.UTF8.GetBytes(file), "application/octet-stream", "remotesoc.socconf");
        });

        // --- Usuarios ---

        // La contraseña propia, sin perder el código. Las demás sesiones de esa cuenta se cierran.
        signedIn.MapPost("/me/password", (OwnPassword req, HttpContext ctx, RegistryStore store, AttemptLimiter limiter) =>
        {
            var ip = Address(ctx)?.ToString();
            if (limiter.IsBlocked(ip)) return Results.StatusCode(StatusCodes.Status429TooManyRequests);
            if ((req.Password ?? "").Length < UserStore.MinPassword) return Results.BadRequest();
            if (!users.ChangePassword(Me(ctx), req.Current, req.Password)) { limiter.Failed(ip); return Results.StatusCode(StatusCodes.Status403Forbidden); }
            log.LogWarning("Web: '{User}' cambia su contraseña desde {Ip}", Me(ctx), ip);
            OpenSession(ctx, store, Me(ctx));
            return Results.NoContent();
        });

        var manage = signedIn.MapGroup("/users").AddEndpointFilter(async (c, next) =>
            users.Find(Me(c.HttpContext)) is { IsAdmin: true, Enabled: true } ? await next(c) : Results.StatusCode(StatusCodes.Status403Forbidden));

        IResult Done(HttpContext ctx, string what, string name, UserStore.Change result, string? password = null)
        {
            log.LogWarning("Web: '{User}' {What} '{Name}' desde {Ip}: {Result}", Me(ctx), what, name, Address(ctx), result);
            return result switch
            {
                UserStore.Change.Ok => password is null ? Results.NoContent() : Results.Text(password),   // se enseña esta única vez
                UserStore.Change.NotFound => Results.NotFound(),
                UserStore.Change.BadName => Results.BadRequest(),
                _ => Results.Conflict(),
            };
        }

        manage.MapGet("", (HttpContext ctx) => Results.Ok(new UserList(Me(ctx), users.SharedAccount, users.List())));
        manage.MapPost("", (NewUser req, HttpContext ctx) =>
        {
            var (result, password) = users.Add(req.Name, req.Admin);
            return Done(ctx, req.Admin ? "da de alta como administrador a" : "da de alta a", req.Name ?? "", result, password);
        });
        manage.MapPost("/{name}/password", (string name, HttpContext ctx) =>
        {
            var (result, password) = users.Renew(name);
            return Done(ctx, "renueva la contraseña de", name, result, password);
        });
        manage.MapPost("/{name}/access", (string name, Access req, HttpContext ctx) =>
            Done(ctx, $"deja (administra: {req.Admin}, puede entrar: {req.Enabled}) a", name, users.SetAccess(name, req.Admin, req.Enabled)));
        manage.MapPost("/{name}/delete", (string name, HttpContext ctx) => Done(ctx, "borra a", name, users.Remove(name)));

        // Los programas donde ya se ha entrado: cada cual ve los suyos y quien administra, todos.
        bool IsAdmin(HttpContext ctx) => users.Find(Me(ctx)) is { IsAdmin: true };
        signedIn.MapGet("/trusted", (HttpContext ctx, RegistryStore store) => Results.Ok(store.ApiSessions.Devices(users.Stamp)
            .Where(d => IsAdmin(ctx) || d.User.Equals(Me(ctx), StringComparison.OrdinalIgnoreCase))));
        signedIn.MapPost("/trusted/{id}/delete", (string id, HttpContext ctx, RegistryStore store) =>
        {
            if (!store.ApiSessions.Forget(id, IsAdmin(ctx) ? null : Me(ctx))) return Results.NotFound();
            log.LogWarning("Web: '{User}' quita la confianza a un dispositivo desde {Ip}", Me(ctx), Address(ctx));
            return Results.NoContent();
        });

        // La cuenta que comparten los programas anteriores a los usuarios, que no pide código.
        signedIn.MapPost("/shared", (Shared req, HttpContext ctx) =>
        {
            if (users.Find(Me(ctx)) is not { IsAdmin: true }) return Results.StatusCode(StatusCodes.Status403Forbidden);
            users.AllowSharedAccount(req.Allowed);
            log.LogWarning("Web: '{User}' deja la cuenta compartida en {Allowed} desde {Ip}", Me(ctx), req.Allowed, Address(ctx));
            return Results.NoContent();
        });

        // Con HTTP/2 el navegador abre el WebSocket con CONNECT; con HTTP/1.1, con GET.
        signedIn.MapMethods("/remote/{id}", [HttpMethods.Get, HttpMethods.Connect], async (string id, HttpContext ctx, RegistryStore store, IHostApplicationLifetime life) =>
        {
            if (!ctx.WebSockets.IsWebSocketRequest) return Results.BadRequest();
            var ip = Address(ctx);
            if (store.CreateWebSession($"WEB {NameOf(ctx)} ({ip})", id) is not { } ticket) return Results.NotFound();
            log.LogInformation("Web: '{User}' controla {DeviceId} desde {Ip} (sesión {Session})", NameOf(ctx), id, ip, ticket.SessionId);
            using var browser = await ctx.WebSockets.AcceptWebSocketAsync();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted, life.ApplicationStopping);
            // Si se le quita el acceso mientras controla un equipo, se corta.
            _ = Task.Run(async () =>
            {
                try { while (UserOf(ctx) is not null) await Task.Delay(AccessCheck, stop.Token); await stop.CancelAsync(); }
                catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { }
            }, CancellationToken.None);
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

    private static readonly TimeSpan AccessCheck = TimeSpan.FromSeconds(5);

    /// <summary>
    /// La entrada, igual para la web y los programas: el usuario (<see cref="RegistryStore.Shared"/> si es la cuenta de la configuración), el
    /// paso que falta o la negativa. Los programas nuevos mandan siempre <c>Code</c>, aunque sea vacío: con usuarios dados de alta, a
    /// ellos no les vale la cuenta de la configuración, que no pide código y queda para el mantenimiento.
    /// </summary>
    public static (string? User, LoginStep? Step, IResult? Refused) SignIn(HttpContext ctx, LoginRequest req, RegistryStore store, UserStore users, AttemptLimiter limiter, ILogger log)
    {
        var ip = Address(ctx)?.ToString();
        var name = (req.User ?? "").Trim();
        // Los códigos fallados de cada cuenta cuentan también juntos: con la contraseña, cambiar de IP no da más intentos.
        var codes = "códigos de " + name.ToLowerInvariant();
        if (limiter.IsBlocked(ip) || !string.IsNullOrWhiteSpace(req.Code) && limiter.IsBlocked(codes)) return (null, null, Results.StatusCode(StatusCodes.Status429TooManyRequests));
        if ((req.Code is null || !users.Exists) && store.IsApiUser(req))
        {
            limiter.Succeeded(ip);
            log.LogInformation("Entra la cuenta de la configuración desde {Ip}", ip);
            return (RegistryStore.Shared, null, null);
        }
        var (result, secret) = users.TryEnter(name, req.Password, req.Code);
        if (result is UserStore.SignIn.NeedsCode or UserStore.SignIn.NeedsSetup) return (null, UserStore.StepFor(secret, name, ctx.Request.Host.Host), null);
        if (result != UserStore.SignIn.Ok || users.Find(name) is not { } user)
        {
            limiter.Failed(ip);
            if (result == UserStore.SignIn.WrongCode) limiter.Failed(codes);
            log.LogWarning("Entrada RECHAZADA para '{User}' desde {Ip}", name, ip);
            return (null, null, Results.Unauthorized());
        }
        limiter.Succeeded(ip);
        limiter.Succeeded(codes);
        log.LogInformation("Entra '{User}' desde {Ip}", user.Name, ip);
        return (user.Name, null, null);
    }

    // --- Quién puede ---

    /// <summary>IP de origen, en IPv4 cuando llega como IPv4 dentro de IPv6.</summary>
    public static IPAddress? Address(HttpContext ctx) =>
        ctx.Connection.RemoteIpAddress is { IsIPv4MappedToIPv6: true } mapped ? mapped.MapToIPv4() : ctx.Connection.RemoteIpAddress;

    private static bool Allowed(HttpContext ctx, IConfiguration config, UserStore users) => config.GetValue("Web:Enabled", true)
        && (config.GetValue("Web:Internet", false) || users.Exists && !config.GetValue("Web:LocalOnly", false) || Address(ctx) is { } ip && IsPrivate(ip));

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
