// =====================================================================================
//  RemoteSoc — Suite de tests: ServerTests
// -------------------------------------------------------------------------------------
//  QUÉ SE PRUEBA (RemoteSocServer, sin puertos ni servidores reales)
//    · RegistryStore: login y tokens, registro, heartbeat, caducidad con reloj manual, grupos
//      reasignados, sesiones (contraseña, billetes de ambos extremos, consumo único).
//    · UpdateService: manifiesto, versiones, hash, caché, ranuras de descarga y plataforma.
//    · API HTTP completa en proceso (WebApplicationFactory/TestServer): autorización por
//      bearer, códigos de estado de cada ruta y descarga de actualizaciones con rollout.
// =====================================================================================

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using RemoteSoc.Protocol;
using RemoteSocServer;

namespace RemoteSoc.Tests;

public sealed class RegistryStoreTests
{
    private static readonly DateTimeOffset T0 = new(2026, 9, 29, 12, 0, 0, TimeSpan.Zero);

    private static (RegistryStore Store, ManualClock Clock) Make(Dictionary<string, string?>? extra = null)
    {
        var cfg = new Dictionary<string, string?>
        {
            ["Api:User"] = "admin",
            ["Api:Password"] = "clave",
            ["Relay:Host"] = "relay.example",
            ["Relay:Port"] = "4000",
            ["Server:PeerTimeoutSecs"] = "60",
        };
        if (extra is not null) foreach (var kv in extra) cfg[kv.Key] = kv.Value;
        var clock = new ManualClock(T0);
        return (new RegistryStore(clock, new ConfigurationBuilder().AddInMemoryCollection(cfg).Build()), clock);
    }

    private static RegisterRequest Reg(string id, string pwd = "pw", string group = "", string kind = ClientKind.Remote) =>
        new(id, "Alias " + id, RegistryStore.HashPassword(pwd), "pk", group, kind);

    [Fact]
    public void HashPassword_is_lowercase_sha256_hex()
    {
        Assert.Equal("2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824", RegistryStore.HashPassword("hello"));
        Assert.Equal(64, RegistryStore.HashPassword("").Length);
    }

    [Fact]
    public void Login_issues_distinct_valid_tokens_only_for_the_right_credentials()
    {
        var (s, _) = Make();
        Assert.False(s.IsApiUser(new LoginRequest("admin", "mala")));
        Assert.False(s.IsApiUser(new LoginRequest("Admin", "clave"))); // distingue mayúsculas
        Assert.True(s.IsApiUser(new LoginRequest("admin", "clave")));
        string? User(string? token) => s.ApiSessions.UserOf(token, u => u == "ana" ? "sello" : null);
        var t1 = s.ApiSessions.Open("ana", "sello");
        var t2 = s.ApiSessions.Open("ana", "sello");
        Assert.NotEqual(t1, t2);
        Assert.Equal(48, t1.Length);
        Assert.Equal(("ana", "ana"), (User(t1), User(t2)));
        foreach (var bad in new[] { null, "", t1.ToUpperInvariant() }) Assert.Null(User(bad));
        Assert.Null(s.WebSessions.UserOf(t1, _ => "sello"));   // la de un programa no vale en la web
        s.ApiSessions.Close(t1);
        Assert.Equal((null, "ana"), (User(t1), User(t2)));
        Assert.Null(s.ApiSessions.UserOf(t2, _ => "otro sello"));   // contraseña nueva
        Assert.Null(User(t2));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("admin", "")]
    [InlineData("", "clave")]
    [InlineData(null, null)]
    public void Without_configured_credentials_nobody_logs_in(string? user, string? pass)
    {
        var (s, _) = Make(new() { ["Api:User"] = user, ["Api:Password"] = pass });
        Assert.False(s.IsApiUser(new LoginRequest("", "")));
        Assert.False(s.IsApiUser(new LoginRequest("admin", "clave")));
    }

    [Fact]
    public void Defaults_apply_when_nothing_is_configured()
    {
        var s = new RegistryStore(new ManualClock(T0), new ConfigurationBuilder().Build());
        Assert.Equal(TimeSpan.FromSeconds(300), s.PeerTimeout);
        s.Register(Reg("A"));
        var t = s.CreateSession(new CreateSessionRequest("C", "A", "pw"))!;
        Assert.Equal(("", 21117), (t.RelayHost, t.RelayPort));
    }

    [Fact]
    public void Register_then_list_shows_device_details()
    {
        var (s, _) = Make();
        s.Register(Reg("A", group: "Oficina", kind: ClientKind.Manager), "10.0.0.5");
        var d = Assert.Single(s.ListOnline());
        Assert.Equal(new DeviceInfo("A", "Alias A", true, T0, "Oficina", ClientKind.Manager, "10.0.0.5"), d);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Blank_kind_defaults_to_remote(string kind)
    {
        var (s, _) = Make();
        s.Register(Reg("A", kind: kind));
        Assert.Equal(ClientKind.Remote, s.ListOnline().Single().Kind);
    }

    [Fact]
    public void Null_group_and_address_become_empty()
    {
        var (s, _) = Make();
        s.Register(new RegisterRequest("A", "a", "h", "pk", null!, ClientKind.Remote));
        var d = s.ListOnline().Single();
        Assert.Equal(("", ""), (d.Group, d.Address));
    }

    [Fact]
    public void Heartbeat_refreshes_last_seen_and_keeps_address_when_blank()
    {
        var (s, clock) = Make();
        Assert.False(s.Heartbeat("desconocido"));

        s.Register(Reg("A"), "1.1.1.1");
        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.True(s.Heartbeat("A", " "));
        var d = s.ListOnline().Single();
        Assert.Equal(T0.AddSeconds(30), d.LastSeen);
        Assert.Equal("1.1.1.1", d.Address);

        Assert.True(s.Heartbeat("A", "2.2.2.2"));
        Assert.Equal("2.2.2.2", s.ListOnline().Single().Address);
    }

    [Fact]
    public void Devices_expire_after_the_peer_timeout_and_lose_their_group_override()
    {
        var (s, clock) = Make();
        s.Register(Reg("A", group: "propio"));
        s.Register(Reg("B"));
        Assert.True(s.AssignGroup("A", "gestor"));

        clock.Advance(TimeSpan.FromSeconds(60)); // justo en el límite: sigue
        Assert.Equal(2, s.ListOnline().Count());

        s.Heartbeat("B");
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(["B"], s.ListOnline().Select(d => d.DeviceId));
        Assert.False(s.Heartbeat("A")); // purgado: debe re-registrarse

        s.Register(Reg("A", group: "propio"));
        Assert.Equal("propio", s.ListOnline().Single(d => d.DeviceId == "A").Group);
    }

    [Fact]
    public void Group_override_wins_over_re_registration_and_can_be_cleared()
    {
        var (s, _) = Make();
        Assert.False(s.AssignGroup("A", "x"));
        s.Register(Reg("A", group: "propio"));
        Assert.True(s.AssignGroup("A", "gestor"));
        s.Register(Reg("A", group: "otro"));
        Assert.Equal("gestor", s.ListOnline().Single().Group);

        Assert.True(s.AssignGroup("A", null!));
        Assert.Equal("", s.ListOnline().Single().Group);
    }

    [Fact]
    public void Session_requires_existing_target_and_correct_password()
    {
        var (s, _) = Make();
        Assert.Null(s.CreateSession(new CreateSessionRequest("C", "A", "pw")));
        s.Register(Reg("A", "pw"));
        Assert.Null(s.CreateSession(new CreateSessionRequest("C", "A", "PW")));
        Assert.Null(s.CreateSession(new CreateSessionRequest("C", "A", "")));
        Assert.Null(s.TakePendingSession("A"));
    }

    [Fact]
    public void Session_hands_matching_tickets_to_both_ends_once()
    {
        var (s, _) = Make();
        s.Register(Reg("A", "pw"));
        var ctrl = s.CreateSession(new CreateSessionRequest("C", "A", "pw"))!;

        Assert.Equal("Controller", ctrl.Role);
        Assert.Equal("A", ctrl.Peer);
        Assert.Equal(("relay.example", 4000), (ctrl.RelayHost, ctrl.RelayPort));
        Assert.Equal(RelayProtocol.TokenSize, Convert.FromHexString(ctrl.RelayTokenHex).Length);
        Assert.Equal(24, ctrl.SessionId.Length);

        var agent = s.TakePendingSession("A")!;
        Assert.Equal("Agent", agent.Role);
        Assert.Equal("C", agent.Peer);
        Assert.Equal(ctrl with { Role = "Agent", Peer = "C", PeerCertSha256 = "" }, agent);
        Assert.Null(s.TakePendingSession("A")); // se consume

        var again = s.CreateSession(new CreateSessionRequest("C", "A", "pw"))!;
        Assert.NotEqual(ctrl.RelayTokenHex, again.RelayTokenHex);
        Assert.NotEqual(ctrl.SessionId, again.SessionId);
    }

    [Fact]
    public void Two_pending_sessions_are_delivered_in_order()
    {
        var (s, _) = Make();
        s.Register(Reg("A", "pw"));
        var first = s.CreateSession(new CreateSessionRequest("C1", "A", "pw"))!;
        var second = s.CreateSession(new CreateSessionRequest("C2", "A", "pw"))!;
        Assert.Equal(first.SessionId, s.TakePendingSession("A")!.SessionId);
        Assert.Equal(second.SessionId, s.TakePendingSession("A")!.SessionId);
        Assert.Null(s.TakePendingSession("A"));
    }
}

public sealed class UpdateServiceTests
{
    private static UpdateService Make(string dir, Dictionary<string, string?>? cfg = null) =>
        new(new ConfigurationBuilder().AddInMemoryCollection(cfg ?? new()).Build(),
            NullLogger<UpdateService>.Instance, dir);

    private static string Put(TempDir d, string platform, string file, byte[] content, string? version)
    {
        var dir = Path.Combine(d.Path, platform);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, file);
        File.WriteAllBytes(path, content);
        if (version is not null) File.WriteAllText(Path.Combine(dir, "version.txt"), version + "\r\n");
        return path;
    }

    [Fact]
    public void Configuration_defaults_and_floors()
    {
        using var d = new TempDir();
        var u = Make(d.Path);
        Assert.True(u.Enabled);
        Assert.Equal(3, u.MaxConcurrent);
        Assert.Equal(3, u.AvailableSlots);
        Assert.Equal(30, u.RetryAfterSeconds);

        var v = Make(d.Path, new() { ["Update:Enabled"] = "false", ["Update:MaxConcurrentDownloads"] = "0", ["Update:RetryAfterSeconds"] = "1" });
        Assert.False(v.Enabled);
        Assert.Equal(1, v.MaxConcurrent);
        Assert.Equal(5, v.RetryAfterSeconds);
    }

    [Fact]
    public void Without_artifact_there_is_no_update()
    {
        using var d = new TempDir();
        var u = Make(d.Path);
        var m = u.Check("Android", "1.0");
        Assert.Equal(new UpdateManifest("android", "1.0", false, false, 0, "", "RemoteSoc.apk", 30), m);
        Assert.Null(u.GetFile("android"));
        Assert.Equal("RemoteSocClient.zip", u.Check("loquesea", "1.0").FileName);
    }

    [Fact]
    public void Manifest_reports_version_size_and_sha()
    {
        using var d = new TempDir();
        var content = RandomNumberGenerator.GetBytes(1234);
        var path = Put(d, "windows", "RemoteSocClient.zip", content, "2099.01.01.1");
        var u = Make(d.Path);

        var m = u.Check("windows", "2026.09.29.1");
        Assert.Equal("windows", m.Platform);
        Assert.Equal("2099.01.01.1", m.LatestVersion);
        Assert.True(m.UpdateAvailable);
        Assert.True(m.DownloadAllowed);
        Assert.Equal(1234, m.Size);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(content)), m.Sha256);
        Assert.Equal("RemoteSocClient.zip", m.FileName);

        var same = u.Check("WINDOWS", "2099.01.01.1");
        Assert.False(same.UpdateAvailable);
        Assert.False(same.DownloadAllowed);

        Assert.Equal((path, "RemoteSocClient.zip"), u.GetFile("windows"));
    }

    [Fact]
    public void Missing_version_file_means_the_servers_own_version()
    {
        using var d = new TempDir();
        Put(d, "android", "RemoteSoc.apk", [1, 2, 3], version: null);
        var m = Make(d.Path).Check("android", "0.0.0");
        Assert.Equal(AppVersion.Current, m.LatestVersion);
        Assert.True(m.UpdateAvailable);
        Assert.Equal("RemoteSoc.apk", m.FileName);
    }

    [Fact]
    public void Hash_is_recomputed_when_the_artifact_changes()
    {
        using var d = new TempDir();
        var path = Put(d, "windows", "RemoteSocClient.zip", [1, 2, 3], "2099.1.1.1");
        var u = Make(d.Path);
        var first = u.Check("windows", "1.0").Sha256;
        Assert.Equal(first, u.Check("windows", "1.0").Sha256); // caché

        File.WriteAllBytes(path, [4, 5, 6, 7]);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        var m = u.Check("windows", "1.0");
        Assert.NotEqual(first, m.Sha256);
        Assert.Equal(4, m.Size);
    }

    [Fact]
    public void Download_slots_limit_the_rollout()
    {
        using var d = new TempDir();
        Put(d, "windows", "RemoteSocClient.zip", [1], "2099.1.1.1");
        var u = Make(d.Path, new() { ["Update:MaxConcurrentDownloads"] = "2" });

        Assert.True(u.TryBeginDownload());
        Assert.True(u.TryBeginDownload());
        Assert.False(u.TryBeginDownload());
        Assert.Equal(0, u.AvailableSlots);
        var busy = u.Check("windows", "1.0");
        Assert.True(busy.UpdateAvailable);
        Assert.False(busy.DownloadAllowed);

        u.EndDownload();
        Assert.True(u.Check("windows", "1.0").DownloadAllowed);
        Assert.True(u.TryBeginDownload());
        u.EndDownload(); u.EndDownload();
        Assert.Throws<SemaphoreFullException>(() => u.EndDownload());
    }

    [Theory]
    [InlineData("Android")]
    [InlineData("ANDROID")]
    public void GetFile_accepts_the_platform_in_any_case(string platform)
    {
        using var d = new TempDir();
        var apk = Put(d, "android", "RemoteSoc.apk", [9], "2099.1.1.1");
        Assert.Equal((apk, "RemoteSoc.apk"), Make(d.Path).GetFile(platform));
    }

    [Theory]
    [InlineData("..\\fuera")]
    [InlineData("../fuera")]
    [InlineData("fuera")]
    public void GetFile_never_builds_a_path_from_the_platform_text(string platform)
    {
        // La plataforma llega sin autenticar en /api/update/download: no puede servir ficheros de
        // otra carpeta (antes se usaba tal cual en Path.Combine).
        using var root = new TempDir();
        var updates = Path.Combine(root.Path, "updates");
        Directory.CreateDirectory(updates);
        var outside = Path.Combine(root.Path, "fuera");
        Directory.CreateDirectory(outside);
        File.WriteAllBytes(Path.Combine(outside, "RemoteSocClient.zip"), [6, 6, 6]);
        Directory.CreateDirectory(Path.Combine(updates, "fuera"));
        File.WriteAllBytes(Path.Combine(updates, "fuera", "RemoteSocClient.zip"), [6, 6, 6]);

        var u = Make(updates);
        Assert.Null(u.GetFile(platform));

        var win = Path.Combine(updates, "windows");
        Directory.CreateDirectory(win);
        File.WriteAllBytes(Path.Combine(win, "RemoteSocClient.zip"), [1]);
        Assert.Equal(Path.Combine(win, "RemoteSocClient.zip"), u.GetFile(platform)!.Value.Path);
    }
}

public sealed class ServerApiTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static async Task<HttpClient> LoggedIn(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> f)
    {
        var http = f.CreateClient();
        var resp = await http.PostAsJsonAsync("/api/login", new LoginRequest(ServerHost.User, ServerHost.Pass), Json);
        resp.EnsureSuccessStatusCode();
        var token = (await resp.Content.ReadFromJsonAsync<LoginResponse>(Json))!.ApiToken;
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return http;
    }

    [Fact]
    public async Task Root_answers()
    {
        await using var f = ServerHost.Create();
        Assert.Equal("RemoteSocServer up", await f.CreateClient().GetStringAsync("/"));
    }

    [Fact]
    public async Task Login_rejects_bad_credentials_and_unconfigured_servers()
    {
        await using var f = ServerHost.Create();
        var http = f.CreateClient();
        var bad = await http.PostAsJsonAsync("/api/login", new LoginRequest("admin", "no"), Json);
        Assert.Equal(HttpStatusCode.Unauthorized, bad.StatusCode);

        await using var empty = ServerHost.Create(new Dictionary<string, string?> { ["Api:User"] = "", ["Api:Password"] = "" });
        var r = await empty.CreateClient().PostAsJsonAsync("/api/login", new LoginRequest("", ""), Json);
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Bearer ")]
    [InlineData("Bearer inventado")]
    [InlineData("Basic YWRtaW46c2VjcmV0bw==")]
    public async Task Protected_routes_require_a_valid_bearer(string? auth)
    {
        await using var f = ServerHost.Create();
        var http = f.CreateClient();
        if (auth is not null) http.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", auth);

        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/devices")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsJsonAsync("/api/devices/A/group",
            new AssignGroupRequest("A", "g"), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsJsonAsync("/api/sessions",
            new CreateSessionRequest("C", "A", "pw"), Json)).StatusCode);
    }

    [Fact]
    public async Task Bearer_scheme_is_case_insensitive()
    {
        await using var f = ServerHost.Create();
        var http = await LoggedIn(f);
        var token = http.DefaultRequestHeaders.Authorization!.Parameter!;
        http.DefaultRequestHeaders.Authorization = null;
        http.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "bearer " + token);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/api/devices")).StatusCode);
    }

    [Fact]
    public async Task Device_lifecycle_group_and_session_over_http()
    {
        await using var f = ServerHost.Create();
        var anon = f.CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, (await anon.PostAsync("/api/devices/A/heartbeat", null)).StatusCode);

        var reg = new RegisterRequest("A", "Equipo A", RegistryStore.HashPassword("pw"), "pk", "Casa", ClientKind.Remote);
        Assert.Equal(HttpStatusCode.NoContent, (await anon.PostAsJsonAsync("/api/devices/register", reg, Json)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await anon.PostAsync("/api/devices/A/heartbeat", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await anon.GetAsync("/api/sessions/pending/A")).StatusCode);

        var http = await LoggedIn(f);
        var list = await http.GetFromJsonAsync<List<DeviceInfo>>("/api/devices", Json);
        var a = Assert.Single(list!);
        Assert.Equal(("A", "Equipo A", "Casa", true), (a.DeviceId, a.Alias, a.Group, a.Online));

        Assert.Equal(HttpStatusCode.NotFound, (await http.PostAsJsonAsync("/api/devices/Z/group",
            new AssignGroupRequest("Z", "g"), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await http.PostAsJsonAsync("/api/devices/A/group",
            new AssignGroupRequest("A", "Oficina"), Json)).StatusCode);
        Assert.Equal("Oficina", (await http.GetFromJsonAsync<List<DeviceInfo>>("/api/devices", Json))!.Single().Group);

        var denied = await http.PostAsJsonAsync("/api/sessions", new CreateSessionRequest("C", "A", "mala"), Json);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Contains("contraseña", await denied.Content.ReadAsStringAsync());

        var ok = await http.PostAsJsonAsync("/api/sessions", new CreateSessionRequest("C", "A", "pw"), Json);
        var ticket = (await ok.Content.ReadFromJsonAsync<SessionTicket>(Json))!;
        Assert.Equal(("Controller", "A", "127.0.0.1", 21117), (ticket.Role, ticket.Peer, ticket.RelayHost, ticket.RelayPort));

        var pending = await anon.GetFromJsonAsync<SessionTicket>("/api/sessions/pending/A", Json);
        Assert.Equal(ticket.RelayTokenHex, pending!.RelayTokenHex);
        Assert.Equal(("Agent", "C"), (pending.Role, pending.Peer));
        Assert.Equal(HttpStatusCode.NoContent, (await anon.GetAsync("/api/sessions/pending/A")).StatusCode);
    }

    [Fact]
    public async Task Update_routes_are_404_when_disabled()
    {
        using var d = new TempDir();
        await using var f = ServerHost.Create(new Dictionary<string, string?> { ["Update:Enabled"] = "false" }, d.Path);
        var http = f.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/api/update/check?platform=windows&version=1.0")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/api/update/download?platform=windows")).StatusCode);
    }

    [Fact]
    public async Task Update_check_and_download_with_rollout()
    {
        using var d = new TempDir();
        var win = Path.Combine(d.Path, "windows");
        Directory.CreateDirectory(win);
        var content = RandomNumberGenerator.GetBytes(50_000);
        File.WriteAllBytes(Path.Combine(win, "RemoteSocClient.zip"), content);
        File.WriteAllText(Path.Combine(win, "version.txt"), "2099.1.1.1");
        await using var f = ServerHost.Create(new Dictionary<string, string?> { ["Update:MaxConcurrentDownloads"] = "1" }, d.Path);
        var http = f.CreateClient();

        var m = await http.GetFromJsonAsync<UpdateManifest>("/api/update/check?platform=windows&version=2026.1.1.1", Json);
        Assert.True(m!.UpdateAvailable);
        Assert.True(m.DownloadAllowed);

        var noArgs = await http.GetFromJsonAsync<UpdateManifest>("/api/update/check", Json); // por defecto windows 0.0.0
        Assert.Equal(("windows", true), (noArgs!.Platform, noArgs.UpdateAvailable));

        var current = await http.GetFromJsonAsync<UpdateManifest>("/api/update/check?platform=windows&version=2099.1.1.1", Json);
        Assert.False(current!.UpdateAvailable);

        var dl = await http.GetAsync("/api/update/download?platform=windows");
        Assert.Equal(HttpStatusCode.OK, dl.StatusCode);
        Assert.Equal("application/octet-stream", dl.Content.Headers.ContentType!.MediaType);
        Assert.Contains("RemoteSocClient.zip", dl.Content.Headers.ContentDisposition!.ToString());
        Assert.Equal(content, await dl.Content.ReadAsByteArrayAsync());

        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/api/update/download")).StatusCode); // ranura liberada
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/api/update/download?platform=android")).StatusCode);

        var upd = f.Services.GetRequiredService<UpdateService>();
        Assert.True(upd.TryBeginDownload()); // ocupa la única ranura
        try
        {
            var busy = await http.GetAsync("/api/update/download?platform=windows");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, busy.StatusCode);
            Assert.Equal(TimeSpan.FromSeconds(30), busy.Headers.RetryAfter!.Delta);
            var mb = await http.GetFromJsonAsync<UpdateManifest>("/api/update/check?platform=windows&version=1.0", Json);
            Assert.False(mb!.DownloadAllowed);
        }
        finally { upd.EndDownload(); }
    }
}
