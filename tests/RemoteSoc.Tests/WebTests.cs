// =====================================================================================
//  RemoteSoc — la web del servidor (entrar, equipos, contraseñas, exportar, control desde el
//  navegador), la importación en los clientes y las actualizaciones firmadas del servidor o de GitHub.
// =====================================================================================

using System.Net;
using System.Net.Http.Json;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RemoteSoc.Client;
using RemoteSoc.Protocol;
using RemoteSoc.WindowsApp;
using RemoteSocServer;
using Xunit;

namespace RemoteSoc.Tests;

public sealed class WebTests
{
    private const string Origin = "https://localhost";
    private const string Phrase = "una frase larga";

    private static WebApplicationFactory<Program> Server(params (string, string)[] more)
    {
        var cfg = new Dictionary<string, string?> { ["Web:Internet"] = "true", ["Server:AccessKey"] = "clave-acceso" };
        foreach (var (k, v) in more) cfg[k] = v;
        return ServerHost.Create(cfg);
    }

    private static HttpClient Browser(WebApplicationFactory<Program> f, string origin = Origin)
    {
        var http = f.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri(Origin) });
        http.DefaultRequestHeaders.Add("Origin", origin);
        return http;
    }

    private static async Task<HttpClient> SignedIn(WebApplicationFactory<Program> f)
    {
        var http = Browser(f);
        Assert.Equal(HttpStatusCode.NoContent, (await http.PostAsJsonAsync("/web/login", new LoginRequest(ServerHost.User, ServerHost.Pass))).StatusCode);
        return http;
    }

    private static void Add(WebApplicationFactory<Program> f, string id, string password, bool shares = true, string kind = ClientKind.Remote, string cert = "pk") =>
        f.Services.GetRequiredService<RegistryStore>().Register(new RegisterRequest(id, id.ToLowerInvariant(), RegistryStore.HashPassword(password), cert, "", kind, shares ? password : ""));

    [Fact]
    public async Task Sin_entrar_no_se_ve_nada_y_la_sesion_no_la_puede_leer_un_script()
    {
        await using var f = Server();
        var http = Browser(f);
        Add(f, "A", "clave-de-a");
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/web/devices")).StatusCode);
        foreach (var path in new[] { "devices/A/password", "devices/A/group", "export", "logout" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsJsonAsync("/web/" + path, new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/web/remote/A")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsJsonAsync("/web/login", new LoginRequest(ServerHost.User, "mala"))).StatusCode);

        var ok = await http.PostAsJsonAsync("/web/login", new LoginRequest(ServerHost.User, ServerHost.Pass));
        var cookie = Assert.Single(ok.Headers.GetValues("Set-Cookie")).ToLowerInvariant();
        foreach (var part in new[] { "httponly", "secure", "samesite=strict", "path=/web" }) Assert.Contains(part, cookie);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/web/devices")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await http.PostAsJsonAsync("/web/logout", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/web/devices")).StatusCode);
    }

    [Fact]
    public async Task Tras_diez_fallos_se_frena_a_quien_prueba_contrasenas()
    {
        await using var f = Server();
        var http = Browser(f);
        for (int i = 0; i < AttemptLimiter.MaxFailures; i++) await http.PostAsJsonAsync("/web/login", new LoginRequest("admin", "no" + i));
        Assert.Equal(HttpStatusCode.TooManyRequests, (await http.PostAsJsonAsync("/web/login", new LoginRequest(ServerHost.User, ServerHost.Pass))).StatusCode);
    }

    [Fact]
    public async Task Otra_pagina_no_puede_usar_la_sesion_del_navegador()
    {
        await using var f = Server();
        foreach (var origin in new[] { "https://otra.example", "http://localhost", "null" })
            Assert.Equal(HttpStatusCode.Forbidden, (await Browser(f, origin).PostAsJsonAsync("/web/login", new LoginRequest(ServerHost.User, ServerHost.Pass))).StatusCode);
    }

    [Fact]
    public async Task De_fabrica_solo_contesta_a_la_red_propia_y_se_puede_apagar()
    {
        foreach (var setting in new[] { ("Web:Internet", "false"), ("Web:Enabled", "false") })
        {
            await using var f = Server(setting);   // en las pruebas no hay IP de origen: cuenta como de fuera
            Assert.Equal("RemoteSocServer up", await Browser(f).GetStringAsync("/"));
            Assert.Equal(HttpStatusCode.NotFound, (await Browser(f).GetAsync("/web/app.js")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await Browser(f).PostAsJsonAsync("/web/login", new LoginRequest(ServerHost.User, ServerHost.Pass))).StatusCode);
        }
    }

    [Fact]
    public async Task Con_contrasena_de_admin_se_entra_desde_Internet_y_solo_con_esa_cuenta()
    {
        using var dir = new TempDir();
        var admin = new UserStore(dir.File("admin.json"));
        await using var f = Server(("Web:Internet", "false"), ("Web:AdminFile", dir.File("admin.json")));   // sin IP de origen: cuenta como de fuera
        var http = Browser(f);
        Assert.Equal("RemoteSocServer up", await http.GetStringAsync("/"));

        var password = admin.NewAdminPassword();
        Assert.Equal(20, password.Length);
        Assert.DoesNotContain(password, File.ReadAllText(dir.File("admin.json")));
        Assert.Contains("id=\"login\"", await http.GetStringAsync("/"));
        // En las pruebas la cuenta de gestión también se llama admin: aquí ya no vale su contraseña.
        foreach (var (user, tried) in new[] { (ServerHost.User, ServerHost.Pass), ("gestor", password), ("admin", ""), ("admin", password + "x") })
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsJsonAsync("/web/login", new LoginRequest(user, tried))).StatusCode);

        // La primera vez da el secreto; hasta escribir un código bueno no se entra ni se guarda.
        Task<HttpResponseMessage> Enter(string? code) => http.PostAsJsonAsync("/web/login", new { user = "admin", password, code });
        var setup = await (await Enter(null)).Content.ReadFromJsonAsync<JsonElement>();
        var shown = setup.GetProperty("secret").GetString()!;
        Assert.Equal(32, shown.Length);
        Assert.Contains("secret=" + shown, setup.GetProperty("uri").GetString());
        var rows = setup.GetProperty("qr").EnumerateArray().Select(r => r.GetString()!).ToList();
        Assert.True(rows.Count > 28 && rows.All(r => r.Length == rows.Count));
        var secret = FromBase32(shown);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/web/devices")).StatusCode);
        var now = Totp.Step(DateTimeOffset.UtcNow);
        var wrong = Enumerable.Range(0, 9).Select(i => i.ToString("D6")).First(c => Enumerable.Range(-2, 6).All(o => Totp.Code(secret, now + o) != c));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Enter(wrong)).StatusCode);
        Assert.Equal(shown, (await (await Enter("")).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("secret").GetString());
        now = Totp.Step(DateTimeOffset.UtcNow);
        var good = Totp.Code(secret, now);
        Assert.Equal(HttpStatusCode.NoContent, (await Enter(good)).StatusCode);
        Assert.DoesNotContain(shown, File.ReadAllText(dir.File("admin.json")));

        // Ya puesto: se pide sin volver a enseñar el secreto, y un código usado no vale otra vez.
        Assert.Equal(JsonValueKind.Null, (await (await Enter(null)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("secret").ValueKind);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Enter(good)).StatusCode);
        Assert.Equal("admin", (await http.GetFromJsonAsync<JsonElement>("/web/devices")).GetProperty("user").GetString());

        // Los programas siguen entrando con la cuenta de gestión, y con ella se renueva la de la web.
        var api = f.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.PostAsync("/api/web-password", null)).StatusCode);
        api.DefaultRequestHeaders.Add(ApiHeaders.AccessKey, "clave-acceso");
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.PostAsync("/api/web-password", null)).StatusCode);
        var token = (await (await api.PostAsJsonAsync("/api/login", new LoginRequest(ServerHost.User, ServerHost.Pass))).Content.ReadFromJsonAsync<LoginResponse>())!.ApiToken;
        api.DefaultRequestHeaders.Authorization = new("Bearer", token);
        var renewed = await (await api.PostAsync("/api/web-password", null)).Content.ReadAsStringAsync();
        Assert.True(admin.IsValid("admin", renewed));
        Assert.False(admin.IsValid("admin", password));
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/web/devices")).StatusCode);   // la sesión abierta con la anterior

        // Un fichero dañado cierra la puerta en vez de abrirla.
        File.WriteAllText(dir.File("admin.json"), "{}");
        Assert.False(admin.IsValid("admin", renewed));
    }

    internal static byte[] FromBase32(string text)
    {
        var bits = string.Concat(text.Select(c => Convert.ToString("ABCDEFGHIJKLMNOPQRSTUVWXYZ234567".IndexOf(c), 2).PadLeft(5, '0')));
        return Enumerable.Range(0, bits.Length / 8).Select(i => Convert.ToByte(bits.Substring(i * 8, 8), 2)).ToArray();
    }

    [Theory]   // RFC 6238, apéndice B (las 6 últimas cifras)
    [InlineData(59, "287082")]
    [InlineData(1111111109, "081804")]
    [InlineData(1234567890, "005924")]
    [InlineData(20000000000, "353130")]
    public void Los_codigos_son_los_del_estandar(long seconds, string code)
    {
        var secret = "12345678901234567890"u8.ToArray();
        var at = DateTimeOffset.FromUnixTimeSeconds(seconds);
        Assert.Equal(code, Totp.Code(secret, Totp.Step(at)));
        Assert.Equal("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", Totp.ToBase32(secret));
        Assert.NotNull(Totp.Match(secret, code.Insert(3, " "), at.AddSeconds(30), 0));
        Assert.Null(Totp.Match(secret, code, at.AddSeconds(90), 0));
        Assert.Null(Totp.Match(secret, code, at, Totp.Step(at)));
    }

    [Fact]
    public void El_segundo_paso_sobrevive_al_reinicio_y_se_quita_con_otra_contrasena()
    {
        using var dir = new TempDir();
        var clock = new ManualClock(DateTimeOffset.UnixEpoch.AddDays(20000));
        UserStore Open() => new(dir.File("admin.json"), clock);
        var admin = Open();
        var password = admin.NewAdminPassword();
        var (first, secret) = admin.TryEnter("admin", password, null);
        Assert.Equal(UserStore.SignIn.NeedsSetup, first);
        clock.Advance(TimeSpan.FromMinutes(11));   // el que no se confirma caduca
        Assert.NotEqual(secret, admin.TryEnter("admin", password, null).NewSecret);
        secret = admin.TryEnter("admin", password, null).NewSecret!;
        Assert.Equal(UserStore.SignIn.Ok, admin.TryEnter("admin", password, Totp.Code(secret, Totp.Step(clock.Now))).Result);
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(UserStore.SignIn.NeedsCode, Open().TryEnter("admin", password, null).Result);
        Assert.Equal(UserStore.SignIn.Wrong, Open().TryEnter("admin", "otra", Totp.Code(secret, Totp.Step(clock.Now))).Result);
        Assert.Equal(UserStore.SignIn.Ok, Open().TryEnter("admin", password, Totp.Code(secret, Totp.Step(clock.Now))).Result);
        Assert.Equal(UserStore.SignIn.NeedsSetup, admin.TryEnter("admin", admin.NewAdminPassword(), null).Result);
    }

    [Fact]
    public void El_fichero_de_cuando_solo_habia_admin_conserva_contrasena_y_codigo()
    {
        using var dir = new TempDir();
        var path = dir.File("admin.json");
        var clock = new ManualClock(DateTimeOffset.UnixEpoch.AddDays(20000));
        var users = new UserStore(path, clock);
        var password = users.NewAdminPassword();
        Assert.False(users.SharedAccount);   // en una instalación nueva no entra nadie sin código
        var secret = users.TryEnter("admin", password, null).NewSecret!;
        Assert.Equal(UserStore.SignIn.Ok, users.TryEnter("admin", password, Totp.Code(secret, Totp.Step(clock.Now))).Result);
        var now = JsonDocument.Parse(File.ReadAllText(path)).RootElement.GetProperty("Users")[0];
        File.WriteAllText(path, JsonSerializer.Serialize(new { Salt = now.GetProperty("Salt"), Hash = now.GetProperty("Hash"), Rounds = now.GetProperty("Rounds"), Totp = now.GetProperty("Totp") }));

        users = new UserStore(path, clock);
        Assert.True(users.SharedAccount);    // los programas de entonces siguen entrando hasta que se quite
        Assert.Equal(new UserStore.User("admin", true, true, true), Assert.Single(users.List()));
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(UserStore.SignIn.Ok, users.TryEnter("admin", password, Totp.Code(secret, Totp.Step(clock.Now))).Result);
        Assert.Equal(UserStore.SignIn.WrongCode, new UserStore(path, clock).TryEnter("admin", password, Totp.Code(secret, Totp.Step(clock.Now))).Result);   // ni reiniciando vale dos veces
        users.AllowSharedAccount(false);
        Assert.False(new UserStore(path, clock).SharedAccount);
    }

    [Fact]
    public void Cuentas_alta_acceso_contrasena_y_baja()
    {
        using var dir = new TempDir();
        var clock = new ManualClock(DateTimeOffset.UnixEpoch.AddDays(20000));
        var users = new UserStore(dir.File("admin.json"), clock);
        Assert.Equal(UserStore.Change.NotFound, users.Add("ana", false).Result);   // la primera es admin
        users.NewAdminPassword();
        foreach (var bad in new[] { null, "", "  ", "con espacio", "a/b", "<b>", new string('a', 33) }) Assert.Equal(UserStore.Change.BadName, users.Add(bad, false).Result);
        var (added, password) = users.Add(" Ana ", false);
        Assert.Equal((UserStore.Change.Ok, UserStore.Change.Exists), (added, users.Add("ANA", true).Result));
        Assert.Equal(["admin", "Ana"], users.List().Select(u => u.Name));

        // No se puede dejar el servidor sin quien lo administre.
        Assert.Equal(UserStore.Change.LastAdmin, users.SetAccess("admin", false, true));
        Assert.Equal(UserStore.Change.LastAdmin, users.SetAccess("admin", true, false));
        Assert.Equal(UserStore.Change.LastAdmin, users.Remove("admin"));

        string Code(byte[] s) => Totp.Code(s, Totp.Step(clock.Now));
        var secret = users.TryEnter("ana", password, "").NewSecret!;
        Assert.Equal(UserStore.SignIn.Ok, users.TryEnter("ana", password, Code(secret)).Result);
        clock.Advance(TimeSpan.FromMinutes(1));

        // Cambiar la propia conserva el código y cambia el sello de las sesiones.
        var stamp = users.Stamp("ana");
        Assert.False(users.ChangePassword("ana", "no es", "una contraseña nueva"));
        Assert.False(users.ChangePassword("ana", password, "corta"));
        Assert.True(users.ChangePassword("ana", password, "una contraseña nueva"));
        Assert.NotEqual(stamp, users.Stamp("ana"));
        Assert.Equal(UserStore.SignIn.Wrong, users.TryEnter("ana", password, Code(secret)).Result);
        Assert.Equal(UserStore.SignIn.Ok, users.TryEnter("ana", "una contraseña nueva", Code(secret)).Result);

        Assert.Equal(UserStore.Change.Ok, users.SetAccess("ana", true, false));
        Assert.Null(users.Stamp("ana"));
        Assert.False(users.IsValid("ana", "una contraseña nueva"));
        var renewed = users.Renew("ana").Password;
        Assert.False(users.IsValid("ana", renewed));   // sigue desactivada
        Assert.Equal(UserStore.Change.LastAdmin, users.Remove("admin"));   // la otra administradora no puede entrar
        Assert.Equal(UserStore.Change.Ok, users.SetAccess("ana", true, true));
        Assert.Equal(UserStore.SignIn.NeedsSetup, users.TryEnter("ana", renewed, "").Result);
        Assert.Equal(UserStore.Change.Ok, users.Remove("admin"));
        Assert.Equal(UserStore.Change.NotFound, users.Remove("admin"));
        Assert.Equal((UserStore.Change.NotFound, null), users.Renew("nadie"));
    }

    [Fact]
    public async Task Usuarios_en_la_web_y_en_los_programas()
    {
        using var dir = new TempDir();
        var users = new UserStore(dir.File("admin.json"));
        var admin = users.NewAdminPassword();
        await using var f = Server(("Web:AdminFile", dir.File("admin.json")));
        Add(f, "A", "clave-de-a");
        byte[] bossSecret = [];
        async Task<HttpClient> Enter(string user, string password)
        {
            var http = Browser(f);
            var step = await (await http.PostAsJsonAsync("/web/login", new LoginRequest(user, password))).Content.ReadFromJsonAsync<LoginStep>();
            bossSecret = FromBase32(step!.Secret!);
            Assert.Equal(HttpStatusCode.NoContent, (await http.PostAsJsonAsync("/web/login", new LoginRequest(user, password, Totp.Code(bossSecret, Totp.Step(DateTimeOffset.UtcNow))))).StatusCode);
            return http;
        }
        RemoteSocApiClient Program()
        {
            var http = f.CreateClient();
            http.DefaultRequestHeaders.Add(ApiHeaders.AccessKey, "clave-acceso");
            return new RemoteSocApiClient(http) { DeviceName = "Móvil de Ana" };
        }
        static async Task Refused(Task call) => Assert.Equal(HttpStatusCode.Unauthorized, (await Assert.ThrowsAsync<HttpRequestException>(() => call)).StatusCode);

        var boss = await Enter("admin", admin);
        Assert.Equal(HttpStatusCode.BadRequest, (await boss.PostAsJsonAsync("/web/users", new { name = "a b", admin = false })).StatusCode);
        var password = await (await boss.PostAsJsonAsync("/web/users", new { name = "ana", admin = false })).Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Conflict, (await boss.PostAsJsonAsync("/web/users", new { name = "Ana", admin = false })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await boss.PostAsJsonAsync("/web/users/admin/delete", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await boss.PostAsJsonAsync("/web/users/nadie/access", new { admin = true, enabled = true })).StatusCode);

        // Desde un programa: contraseña, código y a la lista.
        var program = Program();
        await Refused(program.SignInAsync("ana", "mala"));
        var setup = await program.SignInAsync("ana", password);
        var secret = FromBase32(setup!.Secret!);
        Assert.Contains("RemoteSoc:ana%40", setup.Uri);
        Assert.Equal(setup.Qr!.Length, setup.Qr[0].Length);
        await Refused(program.ListDevicesAsync());
        var step = Totp.Step(DateTimeOffset.UtcNow);
        Assert.Null(await program.SignInAsync("ana", password, Totp.Code(secret, step)));
        Assert.Equal("A", Assert.Single(await program.ListDevicesAsync()).DeviceId);
        Assert.Null((await Program().SignInAsync("ana", password))!.Secret);   // la siguiente vez solo pide el código

        // Quien no administra usa los equipos pero no toca las cuentas, ni se lleva la cuenta de mantenimiento.
        var ana = Browser(f);
        Assert.Equal(HttpStatusCode.NoContent, (await ana.PostAsJsonAsync("/web/login", new LoginRequest("ana", password, Totp.Code(secret, step + 1)))).StatusCode);
        var seen = await ana.GetFromJsonAsync<JsonElement>("/web/devices");
        Assert.Equal(("ana", false), (seen.GetProperty("user").GetString(), seen.GetProperty("admin").GetBoolean()));
        Assert.Equal(HttpStatusCode.Forbidden, (await ana.GetAsync("/web/users")).StatusCode);
        foreach (var path in new[] { "users", "users/admin/password", "users/ana/access", "users/admin/delete", "shared" })
            Assert.Equal(HttpStatusCode.Forbidden, (await ana.PostAsJsonAsync("/web/" + path, new { name = "x", admin = true, enabled = true, allowed = true })).StatusCode);
        Assert.DoesNotContain(ServerHost.Pass, ConfigVault.Decrypt(await (await ana.PostAsJsonAsync("/web/export", new { passphrase = Phrase, includeServer = true })).Content.ReadAsStringAsync(), Phrase));

        // El programa queda como dispositivo de confianza: cada cual ve los suyos y al quitarlo hay que volver a entrar.
        async Task<JsonElement[]> Trusted(HttpClient who) => [.. (await who.GetFromJsonAsync<JsonElement>("/web/trusted")).EnumerateArray()];
        var second = Program();
        Assert.Null(await second.SignInAsync("admin", admin, Totp.Code(bossSecret, Totp.Step(DateTimeOffset.UtcNow) + 1)));
        Assert.Equal(2, (await Trusted(boss)).Length);
        var mine = Assert.Single(await Trusted(ana));
        Assert.Equal(("ana", "Móvil de Ana"), (mine.GetProperty("user").GetString(), mine.GetProperty("device").GetString()));
        var other = (await Trusted(boss)).Single(d => d.GetProperty("user").GetString() == "admin").GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.NotFound, (await ana.PostAsJsonAsync($"/web/trusted/{other}/delete", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await boss.PostAsJsonAsync($"/web/trusted/{other}/delete", new { })).StatusCode);
        await Refused(second.ListDevicesAsync());
        Assert.Single(await program.ListDevicesAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, (await Browser(f).GetAsync("/web/trusted")).StatusCode);

        // La cuenta de la configuración: solo mantenimiento, salvo que se deje entrar a los programas antiguos.
        var old = f.CreateClient();
        old.DefaultRequestHeaders.Add(ApiHeaders.AccessKey, "clave-acceso");
        await Refused(Program().SignInAsync(ServerHost.User, ServerHost.Pass));
        var token = (await (await old.PostAsJsonAsync("/api/login", new { user = ServerHost.User, password = ServerHost.Pass })).Content.ReadFromJsonAsync<LoginResponse>())!.ApiToken;
        old.DefaultRequestHeaders.Authorization = new("Bearer", token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await old.GetAsync("/api/devices")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await boss.PostAsJsonAsync("/web/shared", new { allowed = true })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await old.GetAsync("/api/devices")).StatusCode);
        using var maintenance = new HttpRequestMessage(HttpMethod.Post, "/api/web-password") { Headers = { Authorization = new("Bearer", program.Token) } };
        Assert.Equal(HttpStatusCode.Unauthorized, (await old.SendAsync(maintenance)).StatusCode);

        // Cambiar la propia cierra las demás sesiones, no esta; desactivar las cierra todas.
        Assert.Equal(HttpStatusCode.Forbidden, (await ana.PostAsJsonAsync("/web/me/password", new { current = "no", password = "una contraseña nueva" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ana.PostAsJsonAsync("/web/me/password", new { current = password, password = "corta" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await ana.PostAsJsonAsync("/web/me/password", new { current = password, password = "una contraseña nueva" })).StatusCode);
        await Refused(program.ListDevicesAsync());
        Assert.Equal(HttpStatusCode.OK, (await ana.GetAsync("/web/devices")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await boss.PostAsJsonAsync("/web/users/ana/access", new { admin = true, enabled = false })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ana.GetAsync("/web/devices")).StatusCode);
        Assert.Equal(20, (await (await boss.PostAsJsonAsync("/web/users/ana/password", new { })).Content.ReadAsStringAsync()).Length);
        Assert.Equal(HttpStatusCode.NoContent, (await boss.PostAsJsonAsync("/web/users/ana/delete", new { })).StatusCode);
        Assert.Equal("admin", Assert.Single((await boss.GetFromJsonAsync<JsonElement>("/web/users")).GetProperty("users").EnumerateArray()).GetProperty("name").GetString());
    }

    [Fact]
    public async Task Con_admin_tambien_se_puede_dejar_solo_en_la_red_propia()
    {
        using var dir = new TempDir();
        new UserStore(dir.File("admin.json")).NewAdminPassword();
        await using var f = Server(("Web:Internet", "false"), ("Web:LocalOnly", "true"), ("Web:AdminFile", dir.File("admin.json")));
        Assert.Equal("RemoteSocServer up", await Browser(f).GetStringAsync("/"));
    }

    [Fact]
    public async Task Novedades_y_textos_legales_en_los_dos_idiomas()
    {
        await using var f = Server();
        Assert.Equal(HttpStatusCode.Unauthorized, (await Browser(f).GetAsync("/web/texts/es")).StatusCode);
        var http = await SignedIn(f);
        foreach (var (language, legal) in new[] { ("es", "Aviso legal"), ("en", "Legal notice"), ("fr", "Legal notice") })
        {
            var t = await http.GetFromJsonAsync<JsonElement>("/web/texts/" + language);
            Assert.Equal(AppVersion.Current, t.GetProperty("version").GetString());
            Assert.Equal(AppVersion.Current, t.GetProperty("news")[0].GetProperty("title").GetString());
            Assert.Equal(legal, t.GetProperty("legal")[2].GetProperty("title").GetString());
        }
        var (es, en) = (AppTexts.Legal("es"), AppTexts.Legal("en"));
        Assert.Equal(es.Select(s => s.Lines.Count), en.Select(s => s.Lines.Count));
        Assert.All(es.Concat(en), s => Assert.NotEmpty(s.Lines));
        Assert.Contains("tal como está", es[2].Lines[0]);
        Assert.Contains("as is", en[2].Lines[0]);
    }

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("10.1.2.3", true)]
    [InlineData("172.16.0.1", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("192.168.3.4", true)]
    [InlineData("192.169.3.4", false)]
    [InlineData("8.8.8.8", false)]
    [InlineData("::1", true)]
    [InlineData("fe80::1", true)]
    [InlineData("fd00::1", true)]
    [InlineData("2001:4860:4860::8888", false)]
    public void Red_propia(string ip, bool expected) => Assert.Equal(expected, WebConsole.IsPrivate(IPAddress.Parse(ip)));

    [Fact]
    public async Task La_pagina_va_dentro_del_servidor_y_solo_carga_lo_suyo()
    {
        await using var f = Server();
        var http = Browser(f);
        var page = await http.GetAsync("/");
        Assert.Contains("default-src 'self'", Assert.Single(page.Headers.GetValues("Content-Security-Policy")));
        var html = await page.Content.ReadAsStringAsync();
        Assert.DoesNotContain("style=", html);
        foreach (var file in new[] { "/web/app.js", "/web/app.css", "/web/icon.png" })
        {
            Assert.Contains(file, html);
            Assert.NotEmpty(await http.GetByteArrayAsync(file));
        }
    }

    [Fact]
    public async Task Equipos_grupos_y_contrasenas()
    {
        await using var f = Server();
        var http = await SignedIn(f);
        Add(f, "A", "clave-de-a");
        Add(f, "B", "clave-de-b", shares: false);   // versión antigua, o sin comprobar el certificado del servidor
        var list = (await http.GetFromJsonAsync<JsonElement>("/web/devices")).GetProperty("devices").EnumerateArray().ToDictionary(d => d.GetProperty("id").GetString()!);
        Assert.True(list["A"].GetProperty("hasPassword").GetBoolean());
        Assert.False(list["B"].GetProperty("hasPassword").GetBoolean());

        Assert.Equal("clave-de-a", await (await http.PostAsJsonAsync("/web/devices/A/password", new { })).Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await http.PostAsJsonAsync("/web/devices/B/password", new { })).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await http.PostAsJsonAsync("/web/devices/A/group", new { group = " Casa " })).StatusCode);
        Assert.Equal("Casa", f.Services.GetRequiredService<RegistryStore>().ListOnline().Single(d => d.DeviceId == "A").Group);
        Assert.Equal(HttpStatusCode.NotFound, (await http.PostAsJsonAsync("/web/devices/Z/group", new { group = "x" })).StatusCode);
    }

    [Fact]
    public void Una_contrasena_que_no_es_la_del_hash_no_se_guarda()
    {
        var s = new RegistryStore(TimeProvider.System, new ConfigurationBuilder().Build());
        s.Register(new RegisterRequest("A", "a", RegistryStore.HashPassword("buena"), "pk", ConnectionPassword: "otra"));
        Assert.Empty(s.Passwords());
    }

    [Fact]
    public async Task Exportar_e_importar()
    {
        await using var f = Server();
        var http = await SignedIn(f);
        Add(f, "A", "clave-de-a");
        Add(f, "YO", "clave-mia");
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync("/web/export", new { passphrase = "corta" })).StatusCode);

        var only = await (await http.PostAsJsonAsync("/web/export", new { passphrase = Phrase })).Content.ReadAsStringAsync();
        foreach (var secret in new[] { "clave-de-a", "clave-acceso", ServerHost.Pass }) Assert.DoesNotContain(secret, only);
        Assert.ThrowsAny<CryptographicException>(() => ConfigExport.Open(only, "otra frase larga"));
        Assert.ThrowsAny<CryptographicException>(() => ConfigExport.Open("cualquier cosa", Phrase));
        var export = ConfigExport.Open(only, Phrase);
        Assert.False(export.HasServer());
        Assert.Equal("", export.AccessKey);

        var cfg = new ClientConfig { DeviceId = "YO", Server = "https://10.0.0.1:1", Session = "vieja" };
        Assert.Equal(1, cfg.Import(export));   // la de este equipo no cuenta
        Assert.Equal(("clave-de-a", "vieja"), (cfg.DevicePasswords["A"], cfg.Session));
        Assert.DoesNotContain("YO", cfg.DevicePasswords.Keys);

        var all = ConfigExport.Open(await (await http.PostAsJsonAsync("/web/export", new { passphrase = Phrase, includeServer = true })).Content.ReadAsStringAsync(), Phrase);
        Assert.Equal((Origin, "clave-acceso", 64), (all.Server, all.AccessKey, all.ServerCertSha256.Length));
        cfg.Import(all);
        Assert.Equal(("https://10.0.0.1:1", "clave-acceso", ""), (cfg.Server, cfg.AccessKey, cfg.Session));
        var fresh = new ClientConfig { DeviceId = "NUEVO" };
        fresh.Import(all);
        Assert.Equal(Origin, fresh.Server);
    }

    [Fact]
    public async Task Exportar_para_un_cliente_solo_lo_abre_ese_cliente()
    {
        await using var f = Server();
        var http = await SignedIn(f);
        Add(f, "A", "clave-de-a");
        string mine = ConfigSeal.NewPrivateKey(), other = ConfigSeal.NewPrivateKey();
        foreach (var bad in new[] { "socpub1:", "socpub1:AAAA", "socpub1:no-es-base64", "otra cosa", mine })
            Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync("/web/export", new { publicKey = bad })).StatusCode);

        var answer = await http.PostAsJsonAsync("/web/export", new { publicKey = ConfigSeal.PublicCode(mine).Insert(40, "\r\n "), includeServer = true });
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        var file = await answer.Content.ReadAsStringAsync();
        foreach (var secret in new[] { "clave-de-a", "clave-acceso", ServerHost.Pass }) Assert.DoesNotContain(secret, file);
        Assert.True(ConfigSeal.IsSealed(file));

        var export = ConfigExport.OpenSealed(file, mine);
        Assert.Equal((Origin, "clave-acceso", "clave-de-a"), (export.Server, export.AccessKey, export.DevicePasswords["A"]));
        using var devices = JsonDocument.Parse(await http.GetStringAsync("/web/devices"));
        Assert.Equal(devices.RootElement.GetProperty("fingerprint").GetString(), export.SignedBy);   // la que enseña la web
        Assert.True(export.NeedsConfirmation(""));
        Assert.False(export.NeedsConfirmation(export.SignedBy.ToUpperInvariant()));

        Assert.ThrowsAny<CryptographicException>(() => ConfigExport.OpenSealed(file, other));
        Assert.ThrowsAny<CryptographicException>(() => ConfigExport.OpenSealed(file, ""));
        Assert.ThrowsAny<CryptographicException>(() => ConfigExport.OpenSealed("socconf2\n{}\nAA\nAA\n", mine));
        for (int line = 1; line < 4; line++)   // tocar la cabecera, el contenido o la firma lo invalida
        {
            var lines = file.Split('\n');
            var chars = lines[line].ToCharArray();
            chars[30] = chars[30] == 'A' ? 'B' : 'A';
            lines[line] = new string(chars);
            Assert.ThrowsAny<CryptographicException>(() => ConfigExport.OpenSealed(string.Join('\n', lines), mine));
        }
    }

    [Fact]
    public void Un_fichero_que_firma_otro_no_puede_hacerse_pasar_por_el_servidor()
    {
        using var dir = new TempDir();
        using var impostor = SelfSignedCert.LoadOrCreate(dir.File("otro.pfx"), "otro");
        var mine = ConfigSeal.NewPrivateKey();
        var code = ConfigSeal.PublicCode(mine);
        var known = new string('a', 64);
        var fake = new ConfigExport { Server = "https://malo", ServerCertSha256 = known }.EncryptFor(code, impostor);
        Assert.ThrowsAny<CryptographicException>(() => ConfigExport.OpenSealed(fake, mine));
        var passwords = new ConfigExport { DevicePasswords = { ["A"] = "x" } }.EncryptFor(code, impostor);
        Assert.True(ConfigExport.OpenSealed(passwords, mine).NeedsConfirmation(known));   // se puede abrir, pero preguntando
    }

    [Fact]
    public async Task Un_gestor_trae_las_contrasenas_y_un_remoto_no()
    {
        await using var f = Server();
        var http = f.CreateClient();
        http.DefaultRequestHeaders.Add(ApiHeaders.AccessKey, "clave-acceso");
        var api = new RemoteSocApiClient(http);
        await api.RegisterAsync("A", "a", "clave-de-a", "pk", sharePassword: true);
        await api.RegisterAsync("B", "b", "clave-de-b", "pk");
        await Assert.ThrowsAsync<HttpRequestException>(() => api.ListPasswordsAsync());
        await api.SignInAsync(ServerHost.User, ServerHost.Pass);
        Assert.Equal(new Dictionary<string, string> { ["A"] = "clave-de-a" }, await api.ListPasswordsAsync());
    }

    // --- Control desde el navegador, con un equipo de mentira al otro lado del relay ---

    private static async Task<(SessionMessageType Type, byte[] Payload)> Receive(WebSocket ws, CancellationToken ct)
    {
        using var all = new MemoryStream();
        var buffer = new byte[4096];
        while (true)
        {
            var r = await ws.ReceiveAsync(buffer, ct);
            if (r.MessageType == WebSocketMessageType.Close) return (0, []);
            all.Write(buffer, 0, r.Count);
            if (r.EndOfMessage) return ((SessionMessageType)all.ToArray()[0], all.ToArray()[1..]);
        }
    }

    private static async Task<WebSocket> Connect(WebApplicationFactory<Program> f, string id, string? token, string origin, CancellationToken ct)
    {
        var client = f.Server.CreateWebSocketClient();
        client.ConfigureRequest = r => { r.Headers.Origin = origin; if (token is not null) r.Headers.Cookie = "remotesoc-web=" + token; };
        return await client.ConnectAsync(new Uri($"wss://localhost/web/remote/{id}"), ct);
    }

    [Fact]
    public async Task El_navegador_ve_y_maneja_el_equipo()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = limit.Token;
        using var relay = Net.Listen();
        using var dir = new TempDir();
        var cert = SelfSignedCert.LoadOrCreate(dir.File("equipo.pfx"), "Equipo");
        await using var f = Server(("Relay:Port", relay.Port().ToString()));
        Add(f, "A", "clave-de-a", cert: SelfSignedCert.Fingerprint(cert));
        Add(f, "RED", "x", kind: ClientKind.Gateway);
        var store = f.Services.GetRequiredService<RegistryStore>();
        var token = store.WebSessions.Open(RegistryStore.Shared, "");

        await Assert.ThrowsAnyAsync<Exception>(() => Connect(f, "A", null, Origin, ct));
        await Assert.ThrowsAnyAsync<Exception>(() => Connect(f, "A", token, "https://otra.example", ct));
        await Assert.ThrowsAnyAsync<Exception>(() => Connect(f, "RED", token, Origin, ct));   // no tiene pantalla
        await Assert.ThrowsAnyAsync<Exception>(() => Connect(f, "Z", token, Origin, ct));
        Assert.Null(store.TakePendingSession("A"));

        using var browser = await Connect(f, "A", token, Origin, ct);
        using var tcp = await relay.AcceptTcpClientAsync(ct);
        var handshake = new byte[RelayProtocol.HandshakeSize];
        await tcp.GetStream().ReadExactlyAsync(handshake, ct);
        var ticket = store.TakePendingSession("A")!;
        Assert.StartsWith("WEB admin", ticket.Peer);
        Assert.True(RelayProtocol.TryParseHandshake(handshake, out var role, out var relayToken));
        Assert.Equal((RelayProtocol.Role.Controller, ticket.RelayTokenHex), (role, Convert.ToHexStringLower(relayToken)));

        await using var ssl = new SslStream(tcp.GetStream());
        await ssl.AuthenticateAsServerAsync(cert);
        var device = new SessionChannel(ssl);
        var (type, payload) = (await device.ReadAsync(ct))!.Value;
        Assert.True(SessionChannel.IsAuth(type, payload, ticket.SessionKey));

        var image = RandomNumberGenerator.GetBytes(50_000);
        await device.SendVideoConfigAsync(new VideoConfig(800, 600), ct);
        await device.SendFileOfferAsync(1, "no-pasa.txt", 3, ct);   // la web no recibe archivos
        await device.SendVideoPatchAsync(new VideoPatch(1, 2, 3, 4, image), ct);
        await device.SendPingAsync(7, ct);
        Assert.Equal(new VideoConfig(800, 600), SessionChannel.ParseVideoConfig((await Receive(browser, ct)).Payload));
        var patch = await Receive(browser, ct);
        Assert.Equal((SessionMessageType.VideoPatch, 1), (patch.Type, SessionChannel.ParseVideoPatch(patch.Payload).X));
        Assert.Equal(image, SessionChannel.ParseVideoPatch(patch.Payload).Encoded);
        Assert.Equal(SessionMessageType.Pong, (await device.ReadAsync(ct))!.Value.Type);

        byte[] Message(SessionMessageType t, params byte[] p) => [(byte)t, .. p];
        await browser.SendAsync(Message(SessionMessageType.TunnelOpen, 1, 2, 3), WebSocketMessageType.Binary, true, ct);   // no es de la web: no pasa
        await browser.SendAsync(Message(SessionMessageType.Input, new byte[24]), WebSocketMessageType.Binary, true, ct);
        Assert.Equal(SessionMessageType.Input, (await device.ReadAsync(ct))!.Value.Type);

        await browser.CloseAsync(WebSocketCloseStatus.NormalClosure, null, ct);
        Assert.Null(await device.ReadAsync(ct));   // al cerrar la página, el equipo queda libre
    }

    [Fact]
    public async Task El_control_tambien_se_abre_por_http2()
    {
        await using var f = Server();
        var remote = f.Services.GetRequiredService<Microsoft.AspNetCore.Routing.EndpointDataSource>().Endpoints
            .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>().Single(e => e.RoutePattern.RawText!.Contains("/remote/"));
        Assert.Contains("CONNECT", remote.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()!.HttpMethods);
    }

    [Fact]
    public async Task Un_equipo_suplantado_no_recibe_nada()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var relay = Net.Listen();
        using var dir = new TempDir();
        await using var f = Server(("Relay:Port", relay.Port().ToString()));
        Add(f, "A", "clave-de-a", cert: new string('a', 64));
        var token = f.Services.GetRequiredService<RegistryStore>().WebSessions.Open(RegistryStore.Shared, "");
        using var browser = await Connect(f, "A", token, Origin, limit.Token);
        using var tcp = await relay.AcceptTcpClientAsync(limit.Token);
        await tcp.GetStream().ReadExactlyAsync(new byte[RelayProtocol.HandshakeSize], limit.Token);
        await using var ssl = new SslStream(tcp.GetStream());
        try
        {
            await ssl.AuthenticateAsServerAsync(SelfSignedCert.LoadOrCreate(dir.File("otro.pfx"), "Otro"));
            Assert.Null(await new SessionChannel(ssl).ReadAsync(limit.Token));
        }
        catch (Exception ex) when (ex is IOException or System.Security.Authentication.AuthenticationException) { }
        Assert.Equal((SessionMessageType)0, (await Receive(browser, limit.Token)).Type);
    }
}

public sealed class SignedUpdateTests : IDisposable
{
    private const string Next = "2099.1.1.1";
    private readonly TempDir _dir = new();
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly byte[] _package = RandomNumberGenerator.GetBytes(5000);
    private readonly List<string> _asked = [];

    public void Dispose() { _dir.Dispose(); _key.Dispose(); }

    private string Sha => Convert.ToHexStringLower(SHA256.HashData(_package));
    private string Sign(string platform, string version) => PackageSignature.Sign(_key, platform, version, Sha);

    private HttpClient GitHub(object? manifest, byte[]? content = null) => new(new StubHandler(r =>
    {
        _asked.Add(r.RequestUri!.AbsoluteUri);
        if (r.RequestUri.AbsoluteUri == UpdateClient.ReleasesUrl + "latest/download/update.json")
            return manifest is null ? new(HttpStatusCode.NotFound) : new(HttpStatusCode.OK) { Content = JsonContent.Create(manifest) };
        return new(HttpStatusCode.OK) { Content = new ByteArrayContent(content ?? _package) };
    }));

    private UpdateClient Client(HttpClient server, HttpClient github, string platform = "windows") =>
        new(new RemoteSocApiClient(server), platform, github) { PublicKey = Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo()) };

    private static HttpClient Down() => StubHandler.Client(_ => throw new HttpRequestException("apagado"), out _);

    private object Manifest(string version, string? signature = null, string platform = "windows") => new Dictionary<string, object>
    {
        ["version"] = version,
        [platform] = new { file = "paquete.zip", size = _package.Length, sha256 = Sha, signature = signature ?? Sign(platform, version) },
    };

    [Theory]
    [InlineData("windows")]
    [InlineData("android")]
    public async Task Con_el_servidor_apagado_se_actualiza_desde_GitHub(string platform)
    {
        var found = "";
        var dest = _dir.File("p");
        Assert.Equal(Next, await Client(Down(), GitHub(Manifest(Next, platform: platform)), platform).FetchAsync(dest, 1, v => found = v));
        Assert.Equal((Next, UpdateClient.ReleasesUrl + $"download/v{Next}/paquete.zip"), (found, _asked[^1]));
        Assert.Equal(_package, File.ReadAllBytes(dest));
    }

    [Fact]
    public async Task Sin_firma_buena_o_sin_ser_mas_nueva_no_se_descarga()
    {
        object?[] bad = [null, Manifest(Next, ""), Manifest(Next, Sign("windows", "2099.1.1.2")), Manifest(Next, Sign("android", Next)),
            Manifest(AppVersion.Current), Manifest("2020.1.1.1"), Manifest(Next, platform: "android"), new { version = Next }];
        foreach (var m in bad) Assert.Null(await Client(Down(), GitHub(m)).FetchAsync(_dir.File("p"), 1));
        Assert.All(_asked, a => Assert.EndsWith("update.json", a));
        Assert.False(File.Exists(_dir.File("p")));
    }

    [Fact]
    public async Task Un_paquete_cambiado_se_borra()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Client(Down(), GitHub(Manifest(Next), [1, 2, 3])).FetchAsync(_dir.File("p"), 1));
        Assert.False(File.Exists(_dir.File("p")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task El_servidor_va_primero_si_su_paquete_esta_firmado(bool signed)
    {
        var win = Path.Combine(_dir.Path, "updates", "windows");
        Directory.CreateDirectory(win);
        File.WriteAllBytes(Path.Combine(win, "RemoteSocClient.zip"), _package);
        File.WriteAllText(Path.Combine(win, "version.txt"), Next);
        if (signed) File.WriteAllText(Path.Combine(win, "signature.txt"), Sign("windows", Next));
        await using var f = ServerHost.Create(updatesDir: Path.Combine(_dir.Path, "updates"));
        Assert.Equal(signed ? Next : null, await Client(f.CreateClient(), GitHub(null)).FetchAsync(_dir.File("p"), 1));
        Assert.Equal(signed ? 0 : 1, _asked.Count);
    }
}
