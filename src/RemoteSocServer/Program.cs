using RemoteSoc.Protocol;
using RemoteSocServer;

// La usa la actualización del propio servidor para comprobar que el programa nuevo arranca aquí.
if (args is ["--version"]) { Console.WriteLine(AppVersion.Current); return; }

// Crea (o renueva) la contraseña de «admin» de la web y la enseña: no queda escrita en ningún sitio.
if (args is ["--new-web-password"]) { Console.WriteLine(new UserStore(Path.Combine(AppContext.BaseDirectory, UserStore.FileName)).NewAdminPassword()); return; }

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddWindowsService(o => o.ServiceName = "RemoteSocServer"); // solo actúa si lo lanza Windows como servicio

// Configuración por JSON junto al ejecutable (IPs, puertos, usuario/clave del API).
// Se resuelve desde la carpeta del exe (no del directorio de trabajo) para que funcione
// igual lanzado como servicio o desde cualquier CWD.
builder.Configuration.AddJsonFile(
    Path.Combine(AppContext.BaseDirectory, "remotesoc-server-config.json"), optional: true, reloadOnChange: true);

// La API se sirve SIEMPRE por HTTPS con certificado autofirmado (los clientes lo aceptan).
var apiPort = builder.Configuration.GetValue("Server:ApiPort", 21114);
var serverCert = SelfSignedCert.LoadOrCreate(
    Path.Combine(AppContext.BaseDirectory, "remotesoc-server.pfx"), "RemoteSoc Server");
builder.WebHost.ConfigureKestrel(k =>
    k.ListenAnyIP(apiPort, lo => lo.UseHttps(serverCert)));
var urls = $"https://0.0.0.0:{apiPort}";

// Logging detallado a fichero en logs\ junto al exe: cada fichero máx. 10 MB y se conservan
// como mucho 7 días (rotación por tamaño + purga por edad).
var logDir = Path.Combine(AppContext.BaseDirectory, "logs");
builder.Logging.AddProvider(new RollingFileLoggerProvider(
    Path.Combine(logDir, "RemoteSocServer.log"), 10L * 1024 * 1024, TimeSpan.FromDays(7), LogLevel.Debug));
builder.Logging.SetMinimumLevel(LogLevel.Debug);

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<RegistryStore>();
builder.Services.AddSingleton(sp => UserStore.From(sp.GetRequiredService<IConfiguration>(), sp.GetRequiredService<TimeProvider>()));
builder.Services.AddSingleton<UpdateService>();
builder.Services.AddSingleton<AttemptLimiter>();
builder.Services.AddSingleton<PackagePublisher>();
builder.Services.AddSingleton(serverCert);
builder.Services.AddHostedService<GatewayAgent>();

var app = builder.Build();

var log = app.Logger;

// Gestor global de excepciones (constitución general, 6.12): lo que se escape de una petición ya lo
// recoge ASP.NET Core (500 y al log); esto es para hilos y tareas sueltas. Una tarea no observada no
// tumba el servidor; una excepción en un hilo propio sí, pero al menos queda su traza.
AppDomain.CurrentDomain.UnhandledException += (_, e) =>
    log.LogCritical(e.ExceptionObject as Exception, "Excepción no controlada (el proceso se cierra: {Terminating})", e.IsTerminating);
TaskScheduler.UnobservedTaskException += (_, e) =>
{
    log.LogError(e.Exception, "Excepción no observada en una tarea");
    e.SetObserved();
};
log.LogInformation("RemoteSocServer iniciando en {Urls}", urls);

// Traza de cada petición HTTP (método, ruta, estado, duración, IP de origen).
app.Use(async (ctx, next) =>
{
    var started = System.Diagnostics.Stopwatch.GetTimestamp();
    await next();
    var ms = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    log.LogInformation("HTTP {Method} {Path} -> {Status} ({Ms:F1} ms) desde {Ip}",
        ctx.Request.Method, ctx.Request.Path, ctx.Response.StatusCode, ms,
        ctx.Connection.RemoteIpAddress);
});

if (string.IsNullOrEmpty(app.Configuration["Server:AccessKey"]))
    log.LogWarning("Server:AccessKey está vacía: cualquiera que llegue al puerto puede registrar equipos. Ponla antes de publicar el servidor en Internet.");

// Clave de acceso: sin ella no contesta ninguna ruta del API (ni el registro de equipos ni las
// actualizaciones). Los fallos cuentan para el freno por IP.
app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path.StartsWithSegments("/api"))
    {
        var limiter = ctx.RequestServices.GetRequiredService<AttemptLimiter>();
        var ip = ClientIp(ctx);
        if (!ctx.RequestServices.GetRequiredService<RegistryStore>().IsAccessKeyValid(ctx.Request.Headers[ApiHeaders.AccessKey]))
        {
            var blocked = limiter.IsBlocked(ip);
            limiter.Failed(ip);
            if (!blocked) log.LogWarning("Clave de acceso RECHAZADA desde {Ip}", ip);
            ctx.Response.StatusCode = blocked ? StatusCodes.Status429TooManyRequests : StatusCodes.Status401Unauthorized;
            return;
        }
    }
    await next();
});

// --- API de gestión ---

app.MapPost("/api/login", (LoginRequest req, HttpContext http, RegistryStore store, UserStore users, AttemptLimiter limiter) =>
{
    var (user, step, refused) = WebConsole.SignIn(http, req, store, users, limiter, log);
    if (step is not null) return Results.Json(step, statusCode: StatusCodes.Status401Unauthorized);   // para un programa antiguo es un «no» normal
    return refused ?? Results.Ok(new LoginResponse(store.ApiSessions.Open(user!, ApiStamp(users)(user!)!, req.Device, ClientIp(http))));
});

app.MapPost("/api/logout", (HttpRequest http, RegistryStore store) =>
{
    store.ApiSessions.Close(BearerToken(http));
    return Results.NoContent();
});

// Contraseña nueva para «admin», a distancia: se devuelve esta única vez. Solo con la cuenta de la configuración, como publicar versiones.
app.MapPost("/api/web-password", (HttpRequest http, RegistryStore store, UserStore users) =>
{
    if (!IsMaintenance(http, store, users)) return Results.Unauthorized();
    log.LogWarning("Contraseña de admin renovada desde {Ip}", ClientIp(http.HttpContext));
    return Results.Text(users.NewAdminPassword());
});

// --- Dispositivos ---

app.MapPost("/api/devices/register", (RegisterRequest req, HttpContext http, RegistryStore store) =>
{
    var addr = ClientIp(http);
    store.Register(req, addr);
    log.LogInformation("Registro de dispositivo {DeviceId} (alias '{Alias}', ip {Ip})", req.DeviceId, req.Alias, addr);
    return Results.NoContent();
});

app.MapPost("/api/devices/{deviceId}/heartbeat", (string deviceId, HttpContext http, RegistryStore store) =>
{
    var ok = store.Heartbeat(deviceId, ClientIp(http));
    log.LogDebug("Heartbeat de {DeviceId}: {Resultado}", deviceId, ok ? "OK" : "DESCONOCIDO");
    return ok ? Results.NoContent() : Results.NotFound();
});

app.MapGet("/api/devices", (HttpRequest http, RegistryStore store, UserStore users) =>
    RequireUser(http, store, users, user =>
    {
        var list = store.ListOnline().ToList();
        log.LogInformation("Lista de dispositivos: {Count} online", list.Count);
        return Results.Ok(list);
    }));

// Las contraseñas de los equipos conectados, para que un gestor las recuerde sin teclearlas.
app.MapGet("/api/passwords", (HttpRequest http, RegistryStore store, UserStore users) =>
    RequireUser(http, store, users, user =>
    {
        var all = store.Passwords();
        log.LogInformation("Contraseñas de {Count} equipos entregadas a '{User}' desde {Ip}", all.Count, user, ClientIp(http.HttpContext));
        return Results.Ok(all);
    }));

// Reasignación de grupo (solo gestores autenticados).
app.MapPost("/api/devices/{deviceId}/group", (string deviceId, AssignGroupRequest req, HttpRequest http, RegistryStore store, UserStore users) =>
    RequireUser(http, store, users, user =>
    {
        var ok = store.AssignGroup(deviceId, req.Group);
        log.LogInformation("Reasignar grupo de {DeviceId} -> '{Group}': {Resultado}",
            deviceId, req.Group, ok ? "OK" : "DESCONOCIDO");
        return ok ? Results.NoContent() : Results.NotFound();
    }));

// --- Señalización de sesión ---

app.MapPost("/api/sessions", (CreateSessionRequest req, HttpRequest http, RegistryStore store, UserStore users, AttemptLimiter limiter) =>
    RequireUser(http, store, users, user =>
    {
        var ip = ClientIp(http.HttpContext);
        if (limiter.IsBlocked(ip)) return Results.StatusCode(StatusCodes.Status429TooManyRequests);
        var ticket = store.CreateSession(req);
        if (ticket is null)
        {
            limiter.Failed(ip);
            log.LogWarning("Sesión RECHAZADA {From} -> {To} (destino inexistente o contraseña incorrecta)",
                req.FromDeviceId, req.ToDeviceId);
            return Results.Problem("Dispositivo destino inexistente o contraseña de conexión incorrecta.",
                statusCode: StatusCodes.Status403Forbidden);
        }
        log.LogInformation("Sesión {SessionId} creada por '{User}' {From} -> {To} (relay {Host}:{Port})",
            ticket.SessionId, user, req.FromDeviceId, req.ToDeviceId, ticket.RelayHost, ticket.RelayPort);
        return Results.Ok(ticket);
    }));

app.MapGet("/api/sessions/pending/{deviceId}", (string deviceId, RegistryStore store) =>
{
    var ticket = store.TakePendingSession(deviceId);
    if (ticket is not null)
        log.LogInformation("Sesión pendiente entregada al agente {DeviceId} (sesión {SessionId}, controlado por {Peer})",
            deviceId, ticket.SessionId, ticket.Peer);
    return ticket is null ? Results.NoContent() : Results.Ok(ticket);
});

// --- Autoactualización del cliente ---

app.MapGet("/api/update/check", (string? platform, string? version, UpdateService upd) =>
{
    if (!upd.Enabled) return Results.NotFound();
    var m = upd.Check(platform ?? "windows", version ?? "0.0.0");
    if (m.UpdateAvailable)
        log.LogInformation("Update {Platform}: cliente v{Cur} -> v{Latest}, permitido={Allowed} (ranuras {Slots}/{Max})",
            m.Platform, version, m.LatestVersion, m.DownloadAllowed, upd.AvailableSlots, upd.MaxConcurrent);
    return Results.Ok(m);
});

app.MapGet("/api/update/download", async (HttpContext ctx, string? platform, UpdateService upd) =>
{
    if (!upd.Enabled) { ctx.Response.StatusCode = StatusCodes.Status404NotFound; return; }
    var file = upd.GetFile(platform ?? "windows");
    if (file is null) { ctx.Response.StatusCode = StatusCodes.Status404NotFound; return; }

    // Rollout: si no hay ranura libre, pide reintentar más tarde (el cliente añade jitter).
    if (!upd.TryBeginDownload())
    {
        ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        ctx.Response.Headers.RetryAfter = upd.RetryAfterSeconds.ToString();
        log.LogInformation("Update download {Platform}: sin ranuras, 503 (reintentar {Sec}s)", platform, upd.RetryAfterSeconds);
        return;
    }
    try
    {
        log.LogInformation("Update download {Platform} iniciada desde {Ip} (ranuras libres {Slots})",
            platform, ctx.Connection.RemoteIpAddress, upd.AvailableSlots);
        ctx.Response.ContentType = "application/octet-stream";
        ctx.Response.Headers.ContentDisposition = $"attachment; filename=\"{file.Value.FileName}\"";
        await ctx.Response.SendFileAsync(file.Value.Path);
    }
    finally { upd.EndDownload(); }
});

// Publicar una versión nueva: hacen falta la clave de acceso, la cuenta de la configuración y la firma del paquete.
app.MapPost("/api/update/publish", async (HttpContext ctx, string? platform, string? version, string? signature, RegistryStore store, UserStore users, UpdateService upd, PackagePublisher publisher) =>
{
    if (!IsMaintenance(ctx.Request, store, users)) return Results.Unauthorized();
    if (!upd.Enabled) return Results.NotFound();
    if (ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size) size.MaxRequestBodySize = PackagePublisher.MaxSize;
    var r = await publisher.PublishAsync(platform ?? "", version ?? "", signature, ctx.Request.Body, ctx.RequestAborted);
    if (r.Restarting) ctx.Response.OnCompleted(() => { publisher.RestartSoon(); return Task.CompletedTask; });
    return Results.Text(r.Message, statusCode: r.Status);
});

WebConsole.Map(app);

app.Run();

// IP de origen del cliente, normalizada a IPv4 cuando llega como IPv4-mapeada en IPv6.
static string? ClientIp(HttpContext http) => WebConsole.Address(http)?.ToString();

static string? BearerToken(HttpRequest http)
{
    var auth = http.Headers.Authorization.ToString();
    return auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? auth["Bearer ".Length..] : null;
}

static Func<string, string?> ApiStamp(UserStore users) => user => user == RegistryStore.Shared ? "" : users.Stamp(user);

// Quien ha entrado con su usuario; o la cuenta de la configuración, mientras se deje entrar a los programas antiguos.
static IResult RequireUser(HttpRequest http, RegistryStore store, UserStore users, Func<string, IResult> onAuthorized) =>
    store.ApiSessions.UserOf(BearerToken(http), ApiStamp(users)) is { } user && (user != RegistryStore.Shared || users.SharedAccount)
        ? onAuthorized(user == RegistryStore.Shared ? "cuenta compartida" : user) : Results.Unauthorized();

// Mantenimiento del servidor: solo la cuenta de la configuración, que quien entra en los programas o en la web no conoce.
static bool IsMaintenance(HttpRequest http, RegistryStore store, UserStore users) =>
    store.ApiSessions.UserOf(BearerToken(http), ApiStamp(users)) == RegistryStore.Shared;

// Hace accesible Program a WebApplicationFactory en el proyecto de tests.
public partial class Program;
