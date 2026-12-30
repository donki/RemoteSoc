// =====================================================================================
//  RemoteSoc — Suite de tests: ClientTests
// -------------------------------------------------------------------------------------
//  QUÉ SE PRUEBA (RemoteSoc.Client y lógica pura del cliente Windows)
//    · RemoteSocApiClient contra el servidor en proceso: registro, heartbeat, login, lista, grupos,
//      sesiones, sondeo, consulta y descarga de actualizaciones (200/503/404).
//    · UpdateClient: verificación SHA-256, descarga con rollout, hash que no cuadra, cancelación.
//    · DeviceAgent: registro, re-registro tras heartbeat rechazado, pérdida de conectividad y
//      sesión entrante que abre la conexión al relay (un TcpListener en 127.0.0.1).
//    · RelayConnection: handshake enviado al relay.
//    · FileTransfer: nombres peligrosos, duplicados, ids desconocidos.
//    · RemoteSocHttp y ClientConfig (remotesoc-client-conf.json y variables REMOTESOC_*).
// =====================================================================================

using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using RemoteSoc.Client;
using RemoteSoc.Protocol;
using RemoteSoc.WindowsApp;
using RemoteSocServer;

namespace RemoteSoc.Tests;

public sealed class ApiClientTests
{
    [Fact]
    public async Task Full_control_plane_round_trip()
    {
        await using var f = ServerHost.Create();
        var agent = new RemoteSocApiClient(f.CreateClient());
        var manager = new RemoteSocApiClient(f.CreateClient());

        Assert.False(await agent.HeartbeatAsync("A"));
        await agent.RegisterAsync("A", "Equipo A", "clave", "pk", "Casa", ClientKind.Manager);
        Assert.True(await agent.HeartbeatAsync("A"));
        Assert.Null(await agent.GetPendingSessionAsync("A"));

        await Assert.ThrowsAsync<HttpRequestException>(() => manager.SignInAsync("admin", "mala"));
        await Assert.ThrowsAsync<HttpRequestException>(() => manager.ListDevicesAsync());
        await manager.SignInAsync(ServerHost.User, ServerHost.Pass);

        var list = await manager.ListDevicesAsync();
        var a = Assert.Single(list);
        Assert.Equal(("A", "Casa", ClientKind.Manager), (a.DeviceId, a.Group, a.Kind));

        await manager.AssignGroupAsync("A", "Oficina");
        Assert.Equal("Oficina", (await manager.ListDevicesAsync()).Single().Group);
        await Assert.ThrowsAsync<HttpRequestException>(() => manager.AssignGroupAsync("Z", "x"));

        // El cliente manda el hash de la contraseña: el servidor valida la de texto claro contra él.
        await Assert.ThrowsAsync<HttpRequestException>(() => manager.CreateSessionAsync("C", "A", "mala"));
        var ticket = await manager.CreateSessionAsync("C", "A", "clave");
        var pending = await agent.GetPendingSessionAsync("A");
        Assert.Equal(ticket.RelayTokenHex, pending!.RelayTokenHex);
        Assert.Equal("Agent", pending.Role);
    }

    [Fact]
    public async Task Update_check_returns_null_when_disabled_and_download_reports_busy()
    {
        using var d = new TempDir();
        await using (var off = ServerHost.Create(new Dictionary<string, string?> { ["Update:Enabled"] = "false" }, d.Path))
            Assert.Null(await new RemoteSocApiClient(off.CreateClient()).CheckUpdateAsync("windows", "1.0"));

        var win = Path.Combine(d.Path, "windows");
        Directory.CreateDirectory(win);
        File.WriteAllBytes(Path.Combine(win, "RemoteSocClient.zip"), [1, 2, 3]);
        File.WriteAllText(Path.Combine(win, "version.txt"), "2099.1.1.1");
        await using var f = ServerHost.Create(new Dictionary<string, string?> { ["Update:MaxConcurrentDownloads"] = "1" }, d.Path);
        var api = new RemoteSocApiClient(f.CreateClient());

        var m = await api.CheckUpdateAsync("windows", "1.0 beta&x=1"); // se escapa en la URL
        Assert.True(m!.UpdateAvailable);

        var dest = d.File("bajada.zip");
        Assert.True(await api.DownloadUpdateAsync("windows", dest));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(dest));

        var upd = f.Services.GetRequiredService<UpdateService>();
        Assert.True(upd.TryBeginDownload());
        try { Assert.False(await api.DownloadUpdateAsync("windows", d.File("otra.zip"))); }
        finally { upd.EndDownload(); }

        await Assert.ThrowsAsync<HttpRequestException>(() => api.DownloadUpdateAsync("android", d.File("x.apk")));
    }

    [Fact]
    public async Task Entrar_en_dos_pasos_seguir_con_la_sesion_y_salir()
    {
        static HttpResponseMessage Json(string s, HttpStatusCode code = HttpStatusCode.OK) => new(code) { Content = new StringContent(s, System.Text.Encoding.UTF8, "application/json") };
        bool down = false;
        var http = StubHandler.Client(r =>
        {
            if (down) throw new HttpRequestException("sin red");
            if (r.RequestUri!.AbsolutePath != "/api/login") return r.Headers.Authorization?.Parameter == "t1" ? Json("[]") : new HttpResponseMessage(HttpStatusCode.Unauthorized);
            var sent = r.Content!.ReadAsStringAsync().Result;
            return sent.Contains("\"code\":\"123456\"") ? Json("{\"apiToken\":\"t1\"}")
                : sent.Contains("\"code\":\"\"") && sent.Contains("buena") ? Json("{\"needsCode\":true,\"secret\":\"ABC\"}", HttpStatusCode.Unauthorized) : new HttpResponseMessage(HttpStatusCode.Unauthorized);
        }, out _);
        var api = new RemoteSocApiClient(http);
        await Assert.ThrowsAsync<HttpRequestException>(() => api.ListDevicesAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, (await Assert.ThrowsAsync<HttpRequestException>(() => api.SignInAsync("u", "mala"))).StatusCode);
        Assert.Equal("ABC", (await api.SignInAsync("u", "buena"))!.Secret);
        Assert.Equal("", api.Token);
        Assert.Null(await api.SignInAsync("u", "buena", "123456"));
        Assert.Empty(await api.ListDevicesAsync());

        var later = new RemoteSocApiClient(http);   // otro arranque del programa
        later.Resume("t1");
        Assert.Empty(await later.ListDevicesAsync());
        down = true;
        await later.SignOutAsync();   // sin red también se sale aquí
        Assert.Equal("", later.Token);
        Assert.Null(http.DefaultRequestHeaders.Authorization);
    }

    [Fact]
    public async Task Server_errors_surface_as_exceptions_and_empty_lists_as_empty()
    {
        var http = StubHandler.Client(r => r.RequestUri!.AbsolutePath switch
        {
            "/api/devices" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("null", System.Text.Encoding.UTF8, "application/json") },
            _ => new HttpResponseMessage(HttpStatusCode.InternalServerError),
        }, out _);
        var api = new RemoteSocApiClient(http);
        Assert.Empty(await api.ListDevicesAsync());
        await Assert.ThrowsAsync<HttpRequestException>(() => api.RegisterAsync("A", "a", "p", "k"));
        await Assert.ThrowsAsync<HttpRequestException>(() => api.GetPendingSessionAsync("A"));
        await Assert.ThrowsAsync<HttpRequestException>(() => api.CheckUpdateAsync("windows", "1"));
    }
}

public sealed class UpdateClientTests
{
    private static async Task<(TempDir Dir, Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> F, byte[] Content)> Server()
    {
        var d = new TempDir();
        var win = Path.Combine(d.Path, "windows");
        Directory.CreateDirectory(win);
        var content = RandomNumberGenerator.GetBytes(10_000);
        await File.WriteAllBytesAsync(Path.Combine(win, "RemoteSocClient.zip"), content);
        await File.WriteAllTextAsync(Path.Combine(win, "version.txt"), "2099.1.1.1");
        return (d, ServerHost.Create(new Dictionary<string, string?> { ["Update:MaxConcurrentDownloads"] = "1" }, d.Path), content);
    }

    [Fact]
    public async Task Verify_compares_sha256_case_insensitively()
    {
        using var d = new TempDir();
        var p = d.File("f.bin");
        await File.WriteAllBytesAsync(p, [1, 2, 3]);
        var sha = Convert.ToHexStringLower(SHA256.HashData(new byte[] { 1, 2, 3 }));
        Assert.True(await UpdateClient.VerifyAsync(p, sha));
        Assert.True(await UpdateClient.VerifyAsync(p, sha.ToUpperInvariant()));
        Assert.False(await UpdateClient.VerifyAsync(p, new string('0', 64)));
        Assert.False(await UpdateClient.VerifyAsync(p, ""));
    }

    [Fact]
    public async Task Checks_and_downloads_a_verified_update()
    {
        var (d, f, content) = await Server();
        using (d)
        await using (f)
        {
            var uc = new UpdateClient(new RemoteSocApiClient(f.CreateClient()), "windows");
            Assert.Equal(AppVersion.Current, uc.CurrentVersion);
            var m = (await uc.CheckAsync())!;
            Assert.Equal("2099.1.1.1", m.LatestVersion);

            var dest = d.File("u.zip");
            Assert.True(await uc.DownloadWithRolloutAsync(m, dest, seed: 1));
            Assert.Equal(content, File.ReadAllBytes(dest));

            Assert.False(await uc.DownloadWithRolloutAsync(m, d.File("nada.zip"), seed: 1, maxAttempts: 0));
            Assert.False(File.Exists(d.File("nada.zip")));
        }
    }

    [Fact]
    public async Task A_download_that_fails_verification_is_deleted()
    {
        var (d, f, _) = await Server();
        using (d)
        await using (f)
        {
            var uc = new UpdateClient(new RemoteSocApiClient(f.CreateClient()), "windows");
            var m = (await uc.CheckAsync())! with { Sha256 = new string('a', 64) };
            var dest = d.File("u.zip");
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => uc.DownloadWithRolloutAsync(m, dest, 1));
            Assert.Contains("SHA-256", ex.Message);
            Assert.False(File.Exists(dest));
        }
    }

    [Fact]
    public async Task Waits_for_a_slot_and_honours_cancellation()
    {
        var (d, f, _) = await Server();
        using (d)
        await using (f)
        {
            var uc = new UpdateClient(new RemoteSocApiClient(f.CreateClient()), "windows");
            var m = (await uc.CheckAsync())!;
            var upd = f.Services.GetRequiredService<UpdateService>();
            Assert.True(upd.TryBeginDownload());
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    uc.DownloadWithRolloutAsync(m, d.File("u.zip"), 1, ct: cts.Token));
            }
            finally { upd.EndDownload(); }
        }
    }
}

public sealed class RelayAndAgentTests
{
    private static async Task<byte[]> ReadHandshake(TcpListener l)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var c = await l.AcceptTcpClientAsync(cts.Token);
        var buf = new byte[RelayProtocol.HandshakeSize];
        await c.GetStream().ReadExactlyAsync(buf, cts.Token);
        return buf;
    }

    [Fact]
    public async Task RelayConnection_sends_the_handshake_of_the_ticket()
    {
        using var listener = Net.Listen();
        var token = RandomNumberGenerator.GetBytes(16);
        var ticket = new SessionTicket("s", "127.0.0.1", listener.Port(), Convert.ToHexString(token), "Controller");

        var accept = ReadHandshake(listener);
        using var conn = await RelayConnection.OpenAsync(ticket);
        Assert.NotNull(conn.Stream);
        var hs = await accept;

        Assert.True(RelayProtocol.TryParseHandshake(hs, out var role, out var got));
        Assert.Equal(RelayProtocol.Role.Controller, role);
        Assert.Equal(token, got);
    }

    [Fact]
    public async Task RelayConnection_rejects_bad_tickets()
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            RelayConnection.OpenAsync(new SessionTicket("s", "127.0.0.1", 1, "00", "Jefe")));
        await Assert.ThrowsAsync<FormatException>(() =>
            RelayConnection.OpenAsync(new SessionTicket("s", "127.0.0.1", 1, "zz", "Agent")));
    }

    [Fact]
    public async Task Agent_registers_and_opens_the_relay_when_a_session_arrives()
    {
        await using var f = ServerHost.Create();
        using var relay = Net.Listen();

        var agent = new DeviceAgent(new RemoteSocApiClient(f.CreateClient()), "AG", "Agente", "clave", "pk")
        {
            HeartbeatInterval = TimeSpan.FromMilliseconds(30),
            PollInterval = TimeSpan.FromMilliseconds(20),
            Group = "Taller",
            Kind = ClientKind.Remote,
            RelayHostOverride = "127.0.0.1",
            RelayPortOverride = relay.Port(),
        };
        Assert.Equal("Taller", agent.Group);
        var online = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var accepted = new TaskCompletionSource<SessionTicket>(TaskCreationOptions.RunContinuationsAsynchronously);
        agent.ConnectivityChanged += up => { if (up) online.TrySetResult(); };
        agent.SessionAccepted += (conn, t) => { conn.Dispose(); accepted.TrySetResult(t); return Task.CompletedTask; };

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var run = agent.RunAsync(cts.Token);
        await online.Task.WaitAsync(cts.Token);
        await Task.Delay(100); // deja pasar algún heartbeat

        var manager = new RemoteSocApiClient(f.CreateClient());
        await manager.SignInAsync(ServerHost.User, ServerHost.Pass);
        var dev = (await manager.ListDevicesAsync()).Single();
        Assert.Equal(("AG", "Agente", "Taller"), (dev.DeviceId, dev.Alias, dev.Group));

        var hsTask = ReadHandshake(relay);
        var ctrl = await manager.CreateSessionAsync("CTRL", "AG", "clave");
        var got = await accepted.Task.WaitAsync(cts.Token);
        var hs = await hsTask;

        Assert.Equal(("127.0.0.1", relay.Port()), (got.RelayHost, got.RelayPort)); // override aplicado
        Assert.Equal("CTRL", got.Peer);
        Assert.True(RelayProtocol.TryParseHandshake(hs, out var role, out var token));
        Assert.Equal(RelayProtocol.Role.Agent, role);
        Assert.Equal(Convert.FromHexString(ctrl.RelayTokenHex), token);

        cts.Cancel();
        await run; // termina limpio al cancelar
    }

    [Fact]
    public async Task Agent_without_handler_drops_the_relay_connection()
    {
        using var relay = Net.Listen();
        await using var f = ServerHost.Create(new Dictionary<string, string?> { ["Relay:Port"] = relay.Port().ToString() });
        var agent = new DeviceAgent(new RemoteSocApiClient(f.CreateClient()), "AG", "a", "clave", "pk")
        {
            PollInterval = TimeSpan.FromMilliseconds(20),
        };
        Assert.Equal(ClientKind.Remote, agent.Kind);
        var online = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        agent.ConnectivityChanged += up => { if (up) online.TrySetResult(); };

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var run = agent.RunAsync(cts.Token);
        await online.Task.WaitAsync(cts.Token);

        var manager = new RemoteSocApiClient(f.CreateClient());
        await manager.SignInAsync(ServerHost.User, ServerHost.Pass);
        await manager.CreateSessionAsync("C", "AG", "clave");

        // Sin nadie que atienda la sesión, el agente conecta al relay del billete y cierra.
        using var c = await relay.AcceptTcpClientAsync(cts.Token);
        var buf = new byte[RelayProtocol.HandshakeSize];
        await c.GetStream().ReadExactlyAsync(buf, cts.Token);
        Assert.True(RelayProtocol.TryParseHandshake(buf, out var role, out _));
        Assert.Equal(RelayProtocol.Role.Agent, role);
        Assert.Equal(0, await c.GetStream().ReadAsync(new byte[1], cts.Token));
        Assert.False(run.IsCompleted); // el agente sigue disponible

        cts.Cancel();
        await run;
    }

    [Fact]
    public async Task Agent_re_registers_when_the_server_forgets_it_and_reports_lost_connectivity()
    {
        int registers = 0, heartbeats = 0, polls = 0;
        var events = new List<bool>();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var http = StubHandler.Client(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path.EndsWith("/register"))
            {
                // El primer intento falla (servidor caído): no hay evento de conectividad.
                return Interlocked.Increment(ref registers) == 1
                    ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                    : new HttpResponseMessage(HttpStatusCode.NoContent);
            }
            if (path.EndsWith("/heartbeat"))
                return Interlocked.Increment(ref heartbeats) == 1
                    ? new HttpResponseMessage(HttpStatusCode.NotFound) // el servidor ya no nos conoce
                    : new HttpResponseMessage(HttpStatusCode.NoContent);
            // Sondeo: la 5.ª vez el servidor falla -> se pierde la conectividad.
            var n = Interlocked.Increment(ref polls);
            if (n == 5) return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            if (n >= 8) cts.Cancel();
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }, out var handler);

        var agent = new DeviceAgent(new RemoteSocApiClient(http), "X", "x", "p", "k")
        {
            HeartbeatInterval = TimeSpan.Zero,
            PollInterval = TimeSpan.FromMilliseconds(5),
        };
        agent.ConnectivityChanged += up => { lock (events) events.Add(up); };
        await agent.RunAsync(cts.Token);

        Assert.True(registers >= 3); // fallo inicial + alta + re-alta tras el 404 (y tras el 500)
        Assert.True(heartbeats >= 2);
        lock (events)
        {
            Assert.True(events[0]);
            Assert.Contains(false, events);
            Assert.True(events[events.IndexOf(false) + 1]);
        }
    }
}

public sealed class FileTransferTests
{
    [Theory]
    [InlineData("informe.pdf", "informe.pdf")]
    [InlineData(@"C:\Windows\System32\evil.dll", "evil.dll")]
    [InlineData("../../evil.txt", "evil.txt")]
    [InlineData(@"..\..\evil.txt", "evil.txt")]
    [InlineData("..", "archivo")]
    [InlineData(".", "archivo")]
    [InlineData("", "archivo")]
    [InlineData(null, "archivo")]
    [InlineData("carpeta/", "archivo")]
    [InlineData("datos.txt:flujo", "datos.txt_flujo")]
    [InlineData("a*b?c<d>e|f\"g", "a_b_c_d_e_f_g")]
    [InlineData("tab\tnull\0", "tab_null_")]
    [InlineData("  nombre.txt . ", "nombre.txt")]
    [InlineData("año €.txt", "año €.txt")]
    public void SafeFileName_keeps_names_inside_the_download_folder(string? input, string expected)
    {
        Assert.Equal(expected, FileTransfer.SafeFileName(input));
    }

    [Theory]
    [InlineData("..")]
    [InlineData("../../fuera.txt")]
    [InlineData("x.txt:ads")]
    [InlineData("")]
    public void Hostile_offers_are_written_inside_the_download_folder(string name)
    {
        using var d = new TempDir();
        var dl = Path.Combine(d.Path, "dl");
        var ft = new FileTransfer(new SessionChannel(new MemoryStream()), dl);
        string? got = null;
        ft.FileReceived += p => got = p;

        ft.OnOffer(1, name, 3);
        ft.OnChunk(1, [1, 2, 3]);
        ft.OnEnd(1);

        Assert.NotNull(got);
        Assert.Equal(Path.GetFullPath(dl), Path.GetDirectoryName(Path.GetFullPath(got!)));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(got!));
        Assert.Single(Directory.GetFiles(d.Path, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void Duplicate_names_get_a_counter_and_unknown_ids_are_ignored()
    {
        using var d = new TempDir();
        var ft = new FileTransfer(new SessionChannel(new MemoryStream()), d.Path);
        var received = new List<string>();
        ft.FileReceived += received.Add;

        for (int id = 1; id <= 3; id++)
        {
            ft.OnOffer(id, "foto.jpg", 1);
            ft.OnChunk(id, [(byte)id]);
            ft.OnEnd(id);
        }
        ft.OnChunk(99, [1]); // id desconocido
        ft.OnEnd(99);

        Assert.Equal(["foto.jpg", "foto (1).jpg", "foto (2).jpg"], received.Select(Path.GetFileName));
        Assert.Equal(new byte[] { 3 }, File.ReadAllBytes(received[2]));
    }

    [Fact]
    public void Two_sessions_receiving_the_same_name_at_once_get_two_files()
    {
        using var d = new TempDir();
        using var one = new FileTransfer(new SessionChannel(new MemoryStream()), d.Path);
        using var two = new FileTransfer(new SessionChannel(new MemoryStream()), d.Path);
        one.OnOffer(1, "a.txt", 1);
        two.OnOffer(1, "a.txt", 1);
        one.OnChunk(1, [1]); two.OnChunk(1, [2]);
        one.OnEnd(1); two.OnEnd(1);
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(d.File("a.txt")));
        Assert.Equal(new byte[] { 2 }, File.ReadAllBytes(d.File("a (1).txt")));
    }

    [Fact]
    public void A_folder_that_cannot_be_written_rejects_the_file_not_the_session()
    {
        using var d = new TempDir();
        var dir = Path.Combine(d.Path, "fuera");
        using var ft = new FileTransfer(new SessionChannel(new MemoryStream()), dir);
        var received = 0;
        ft.FileReceived += _ => received++;
        Directory.Delete(dir);
        ft.OnOffer(1, "a.txt", 1);
        ft.OnChunk(1, [1]);
        ft.OnEnd(1);
        Assert.Equal(0, received);
    }

    [Fact]
    public void A_repeated_offer_closes_the_previous_file()
    {
        using var d = new TempDir();
        var ft = new FileTransfer(new SessionChannel(new MemoryStream()), d.Path);
        ft.OnOffer(1, "a.txt", 1);
        ft.OnChunk(1, [1]);
        ft.OnOffer(1, "b.txt", 1); // el emisor reutiliza el id
        ft.OnChunk(1, [2]);
        ft.OnEnd(1);

        File.Delete(d.File("a.txt")); // si siguiera abierto, no se podría borrar
        Assert.Equal(new byte[] { 2 }, File.ReadAllBytes(d.File("b.txt")));
    }

    [Fact]
    public async Task Sending_an_empty_file_produces_offer_and_end_only()
    {
        using var d = new TempDir();
        var src = d.File("vacío.txt");
        File.WriteAllBytes(src, []);
        var ms = new MemoryStream();
        var ft = new FileTransfer(new SessionChannel(ms), d.Path);
        foreach (var id in new[] { 1, 2 })
        {
            var sending = ft.SendFileAsync(src);
            ft.OnResult(id, ok: true);
            await sending;
        }

        ms.Position = 0;
        var r = new SessionChannel(ms);
        var types = new List<SessionMessageType>();
        var ids = new List<int>();
        while (await r.ReadAsync() is { } m)
        {
            types.Add(m.Type);
            if (m.Type == SessionMessageType.FileOffer)
            {
                var o = SessionChannel.ParseFileOffer(m.Payload);
                Assert.Equal(("vacío.txt", 0L), (o.Name, o.Length));
                ids.Add(o.Id);
            }
        }
        Assert.Equal([SessionMessageType.FileOffer, SessionMessageType.FileEnd,
                      SessionMessageType.FileOffer, SessionMessageType.FileEnd], types);
        Assert.Equal([1, 2], ids); // ids crecientes por transferencia
    }
}

public sealed class RemoteSocHttpTests
{
    [Fact]
    public void Creates_a_client_with_base_address_and_timeouts()
    {
        using var a = RemoteSocHttp.Create("https://srv:21114");
        Assert.Equal(new Uri("https://srv:21114/"), a.BaseAddress);
        Assert.Equal(TimeSpan.FromSeconds(15), a.Timeout);

        using var b = RemoteSocHttp.Create("https://srv", acceptSelfSigned: false, timeout: TimeSpan.FromSeconds(3));
        Assert.Equal(TimeSpan.FromSeconds(3), b.Timeout);

        Assert.ThrowsAny<UriFormatException>(() => RemoteSocHttp.Create("no es una url"));
    }
}

[Collection(ClientConfigCollection.Name)]
public sealed class ClientConfigTests : IDisposable
{
    private static readonly string[] Vars = ["REMOTESOC_SERVER", "REMOTESOC_DEVICE_ID", "REMOTESOC_ALIAS", "REMOTESOC_CONN_PWD", "REMOTESOC_ROLE", "REMOTESOC_GROUP"];
    private readonly string _path = Path.Combine(ClientConfig.AppDir, "remotesoc-client-conf.json");
    private readonly string? _backup;

    public ClientConfigTests()
    {
        _backup = File.Exists(_path) ? File.ReadAllText(_path) : null;
        Clean();
    }

    public void Dispose()
    {
        Clean();
        if (_backup is not null) File.WriteAllText(_path, _backup);
    }

    private void Clean()
    {
        foreach (var v in Vars) Environment.SetEnvironmentVariable(v, null);
        if (File.Exists(_path)) File.Delete(_path);
    }

    [Theory]
    [InlineData("Manager", true)]
    [InlineData("remote", false)]
    [InlineData("REMOTE", false)]
    [InlineData("", true)]
    [InlineData("otro", true)]
    public void IsManager_treats_anything_but_remote_as_manager(string role, bool manager)
    {
        Assert.Equal(manager, new ClientConfig { Role = role }.IsManager);
    }

    [Fact]
    public void Defaults_without_file_use_the_machine_name()
    {
        var c = ClientConfig.Load();
        Assert.Equal("", c.Server);
        Assert.Equal(Environment.MachineName.ToUpperInvariant(), c.DeviceId);
        Assert.Equal(Environment.MachineName, c.Alias);
        Assert.Equal(ClientRole.Manager, c.Role);
        Assert.True(c.AcceptSelfSignedCerts);
        Assert.True(c.AutoStart);
        Assert.False(c.ConfirmAccess);
        Assert.Equal(("", 0), (c.RelayHost, c.RelayPort));
    }

    [Fact]
    public void Reads_the_file_case_insensitively_and_normalizes_the_role()
    {
        File.WriteAllText(_path, """
            { "server": "https://srv:1", "deviceid": "EQ1", "Alias": "Equipo 1", "role": "remote",
              "Group": "Casa", "RelayHost": "10.0.0.1", "RelayPort": 99, "ConfirmAccess": true,
              "AcceptSelfSignedCerts": false, "AutoStart": false, "User": "u", "Session": "s", "ApiPassword": "de antes",
              "ConnectionPassword": "c" }
            """);
        var c = ClientConfig.Load();
        Assert.Equal(("https://srv:1", "EQ1", "Equipo 1", ClientRole.Remote, "Casa"), (c.Server, c.DeviceId, c.Alias, c.Role, c.Group));
        Assert.Equal(("10.0.0.1", 99, true, false, false), (c.RelayHost, c.RelayPort, c.ConfirmAccess, c.AcceptSelfSignedCerts, c.AutoStart));
        Assert.Equal(("u", "s", "c"), (c.User, c.Session, c.ConnectionPassword));
        c.Save();
        Assert.DoesNotContain("de antes", File.ReadAllText(_path));
        Assert.False(c.IsManager);
    }

    [Theory]
    [InlineData("{ esto no es json")]
    [InlineData("null")]
    public void A_broken_file_falls_back_to_defaults(string json)
    {
        File.WriteAllText(_path, json);
        var c = ClientConfig.Load();
        Assert.Equal("", c.Server);
        Assert.Equal(ClientRole.Manager, c.Role);
    }

    [Fact]
    public void Environment_variables_override_the_file_but_blank_ones_do_not()
    {
        File.WriteAllText(_path, """{ "Server": "https://fichero", "DeviceId": "F", "Group": "G" }""");
        Environment.SetEnvironmentVariable("REMOTESOC_SERVER", "https://entorno");
        Environment.SetEnvironmentVariable("REMOTESOC_DEVICE_ID", "E");
        Environment.SetEnvironmentVariable("REMOTESOC_ALIAS", "Alias E");
        Environment.SetEnvironmentVariable("REMOTESOC_CONN_PWD", "pw");
        Environment.SetEnvironmentVariable("REMOTESOC_ROLE", "Remote");
        Environment.SetEnvironmentVariable("REMOTESOC_GROUP", "  ");

        var c = ClientConfig.Load();
        Assert.Equal(("https://entorno", "E", "Alias E", "pw", ClientRole.Remote, "G"),
            (c.Server, c.DeviceId, c.Alias, c.ConnectionPassword, c.Role, c.Group));
    }

    [Fact]
    public void Save_and_load_round_trip()
    {
        var c = new ClientConfig
        {
            Server = "https://s", DeviceId = "D", Alias = "A", Role = ClientRole.Remote, Group = "G",
            RelayHost = "h", RelayPort = 5, ConfirmAccess = true, AutoStart = false,
            DevicePasswords = { ["PC-1"] = ClientConfig.NewPassword(), ["PC-2"] = ClientConfig.NewPassword() },
        };
        c.Save();
        Assert.NotEqual(c.DevicePasswords["PC-1"], c.DevicePasswords["PC-2"]);
        Assert.DoesNotContain(c.DevicePasswords["PC-1"], File.ReadAllText(_path));   // en el fichero van cifradas
        Assert.Equal(c.DevicePasswords, ClientConfig.Load().DevicePasswords);
        var json = JsonDocument.Parse(File.ReadAllText(_path)).RootElement;
        Assert.Equal("https://s", json.GetProperty("Server").GetString());

        var back = ClientConfig.Load();
        Assert.Equal((c.Server, c.DeviceId, c.Alias, c.Role, c.Group, c.RelayHost, c.RelayPort, c.ConfirmAccess, c.AutoStart),
            (back.Server, back.DeviceId, back.Alias, back.Role, back.Group, back.RelayHost, back.RelayPort, back.ConfirmAccess, back.AutoStart));
    }
}

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ClientConfigCollection { public const string Name = "ClientConfig (fichero y entorno)"; }
