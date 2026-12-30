// =====================================================================================
//  RemoteSoc — publicación firmada de versiones (clientes y el propio servidor) y el servidor
//  como salida de túneles.
// =====================================================================================

using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using RemoteSoc.Client;
using RemoteSoc.Protocol;
using RemoteSocServer;
using Xunit;

namespace RemoteSoc.Tests;

public sealed class PackagePublisherTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly byte[] _package = [.. "programa nuevo"u8];
    private int _restarts;

    public void Dispose() { _dir.Dispose(); _key.Dispose(); }

    private string Exe => _dir.File("RemoteSocServer.exe");

    private PackagePublisher Make(string? says = "2026.12.30.1", bool service = true)
    {
        File.WriteAllText(Exe, "programa viejo");
        return new(NullLogger<PackagePublisher>.Instance)
        {
            BaseDir = _dir.Path, ExePath = Exe, PublicKey = Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo()), CurrentVersion = "2026.12.29.2",
            IsService = () => service, AskVersion = _ => Task.FromResult(says), Restart = () => Interlocked.Increment(ref _restarts),
        };
    }

    private string Sign(string platform, string version, byte[]? content = null) =>
        PackageSignature.Sign(_key, platform, version, Convert.ToHexStringLower(SHA256.HashData(content ?? _package)));

    private Task<PackagePublisher.Result> Publish(PackagePublisher p, string platform, string version, string? signature) =>
        p.PublishAsync(platform, version, signature, new MemoryStream(_package), default);

    [Fact]
    public async Task El_servidor_se_cambia_por_el_nuevo_y_guarda_el_viejo()
    {
        var p = Make();
        File.WriteAllText(_dir.File("remotesoc-server-config.json"), "mis claves");
        var r = await Publish(p, "server", "2026.12.30.1", Sign("server", "2026.12.30.1"));
        Assert.Equal((200, true), (r.Status, r.Restarting));
        Assert.Equal(_package, File.ReadAllBytes(Exe));
        Assert.Equal("programa viejo", File.ReadAllText(_dir.File("RemoteSocServer.old.exe")));
        Assert.Equal("mis claves", File.ReadAllText(_dir.File("remotesoc-server-config.json")));
        Assert.Equal(0, _restarts);
        p.RestartSoon();
        await Task.Delay(1500);
        Assert.Equal(1, _restarts);
    }

    [Theory]
    [InlineData(null)]              // no arranca
    [InlineData("2026.12.29.9")]    // es otro programa
    public async Task Si_el_nuevo_no_arranca_se_queda_el_que_hay(string? says)
    {
        var r = await Publish(Make(says), "server", "2026.12.30.1", Sign("server", "2026.12.30.1"));
        Assert.Equal((422, false), (r.Status, r.Restarting));
        Assert.Equal("programa viejo", File.ReadAllText(Exe));
        Assert.False(File.Exists(_dir.File("RemoteSocServer.new.exe")));
    }

    [Fact]
    public async Task Sin_firma_buena_no_se_cambia_nada()
    {
        var p = Make();
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var sha = Convert.ToHexStringLower(SHA256.HashData(_package));
        string?[] bad = [null, "", "basura", Sign("windows", "2026.12.30.1"), Sign("server", "2026.12.30.2"),
            Sign("server", "2026.12.30.1", [1, 2, 3]), PackageSignature.Sign(other, "server", "2026.12.30.1", sha)];
        foreach (var signature in bad) Assert.Equal(403, (await Publish(p, "server", "2026.12.30.1", signature)).Status);
        Assert.Equal("programa viejo", File.ReadAllText(Exe));
        Assert.Empty(Directory.GetFiles(Path.Combine(_dir.Path, "updates", "server")));
    }

    [Fact]
    public async Task No_se_vuelve_a_una_version_anterior_ni_se_cambia_si_no_es_un_servicio()
    {
        Assert.Equal(409, (await Publish(Make(), "server", "2026.12.29.2", Sign("server", "2026.12.29.2"))).Status);
        Assert.Equal(409, (await Publish(Make(service: false), "server", "2026.12.30.1", Sign("server", "2026.12.30.1"))).Status);
        Assert.Equal(400, (await Publish(Make(), "../fuera", "2026.12.30.1", "x")).Status);
        Assert.Equal(400, (await Publish(Make(), "windows", "nueva", "x")).Status);
    }

    [Fact]
    public async Task Los_paquetes_de_los_clientes_quedan_listos_para_bajar()
    {
        var p = Make();
        Assert.Equal(200, (await Publish(p, "windows", "2026.12.30.1", Sign("windows", "2026.12.30.1"))).Status);
        Assert.Equal(200, (await Publish(p, "android", "2026.12.30.1", Sign("android", "2026.12.30.1"))).Status);
        var updates = new UpdateService(new ConfigurationBuilder().Build(), NullLogger<UpdateService>.Instance, Path.Combine(_dir.Path, "updates"));
        foreach (var platform in new[] { "windows", "android" })
        {
            var m = updates.Check(platform, "2026.12.29.2");
            Assert.Equal((true, "2026.12.30.1", Convert.ToHexStringLower(SHA256.HashData(_package))), (m.UpdateAvailable, m.LatestVersion, m.Sha256));
        }
    }

    [Fact]
    public async Task Publicar_por_la_red_exige_el_usuario_de_gestion_y_la_firma()
    {
        using var server = ServerHost.Create();
        var http = server.CreateClient();
        const string url = "/api/update/publish?platform=windows&version=2026.12.30.1&signature=AAAA";
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsync(url, new ByteArrayContent(_package))).StatusCode);
        await new RemoteSocApiClient(http).SignInAsync(ServerHost.User, ServerHost.Pass);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.PostAsync(url, new ByteArrayContent(_package))).StatusCode);
    }

    [Fact]
    public void La_clave_publica_del_programa_es_valida()
    {
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(PackageSignature.PublicKey), out _);
        Assert.Equal(256, key.KeySize);
    }
}

public sealed class GatewayTests
{
    [Fact]
    public async Task Apagado_o_sin_contrasena_no_se_ofrece()
    {
        foreach (var settings in new Dictionary<string, string?>[] { new(), new() { ["Gateway:Enabled"] = "true" } })
        {
            using var server = ServerHost.Create(settings);
            var api = new RemoteSocApiClient(server.CreateClient());
            await api.SignInAsync(ServerHost.User, ServerHost.Pass);
            await Task.Delay(300);
            Assert.Empty(await api.ListDevicesAsync());
        }
    }

    [RelayFact]
    public async Task El_servidor_presta_su_red_por_el_relay_y_no_se_deja_controlar()
    {
        int relayPort = EndToEndRelayTests.GetFreeTcpPort();
        using var relay = EndToEndRelayTests.StartRelay(relayPort);
        using var stop = new KillOnDispose(relay);
        await EndToEndRelayTests.WaitForTcpAsync(relayPort, TimeSpan.FromSeconds(10));
        using var server = ServerHost.Create(new Dictionary<string, string?>
        {
            ["Relay:Port"] = relayPort.ToString(), ["Gateway:Enabled"] = "true", ["Gateway:Password"] = "de-la-red", ["Gateway:Alias"] = "Oficina",
        });
        var api = new RemoteSocApiClient(server.CreateClient());
        await api.SignInAsync(ServerHost.User, ServerHost.Pass);
        DeviceInfo? gateway = null;
        for (int i = 0; gateway is null && i < 50; i++) { gateway = (await api.ListDevicesAsync()).SingleOrDefault(); await Task.Delay(100); }
        Assert.Equal((ClientKind.Gateway, "Oficina"), (gateway!.Kind, gateway.Alias));

        // Contraseña equivocada: ni billete.
        await Assert.ThrowsAsync<HttpRequestException>(() => api.CreateSessionAsync("yo", gateway.DeviceId, "otra", default, SessionMode.Tunnel));

        async Task<TunnelLink> Connect(string mode)
        {
            var ticket = await api.CreateSessionAsync("yo", gateway.DeviceId, "de-la-red", default, mode);
            return await TunnelLink.ConnectAsync((await RelayConnection.OpenAsync(ticket)).Stream, ticket, acceptSelfSigned: false);
        }
        await Assert.ThrowsAsync<TunnelRefusedException>(() => Connect(SessionMode.Control));

        using var target = new TcpListener(IPAddress.Loopback, 0);
        target.Start();
        using var tunnels = new TunnelManager((_, _) => Connect(SessionMode.Tunnel));
        var open = tunnels.Add(new TunnelRule(gateway.DeviceId, "127.0.0.1", ((IPEndPoint)target.LocalEndpoint).Port, 0));
        using var c = new TcpClient();
        await c.ConnectAsync(IPAddress.Loopback, open.LocalPort);
        using var far = await target.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(15));
        await c.GetStream().WriteAsync("hola"u8.ToArray());
        var buf = new byte[4];
        await far.GetStream().ReadExactlyAsync(buf).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("hola"u8.ToArray(), buf);
    }
}
