// =====================================================================================
//  RemoteSoc — Suite de tests: TunnelTests
//  Túneles al estilo de SSH: dos extremos de verdad (TLS incluido) unidos por un socket local en vez del
//  relay, y servidores TCP locales haciendo de «equipo de la otra red».
// =====================================================================================

using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using RemoteSoc.Client;
using RemoteSoc.Protocol;
using RemoteSocServer;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace RemoteSoc.Tests;

public sealed class TunnelTests
{
    private static readonly System.Security.Cryptography.X509Certificates.X509Certificate2 Cert =
        SelfSignedCert.LoadOrCreate(Path.Combine(Path.GetTempPath(), $"tunel-{Guid.NewGuid():N}.pfx"), "prueba");

    private static async Task<(NetworkStream A, NetworkStream B)> PairAsync()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var a = new TcpClient { NoDelay = true };
        var accept = l.AcceptTcpClientAsync();
        await a.ConnectAsync((IPEndPoint)l.LocalEndpoint);
        var b = await accept;
        l.Stop();
        return (a.GetStream(), b.GetStream());
    }

    private static SessionTicket Ticket(string key = "clave", string? print = null) =>
        new("s", "", 0, "", "Controller", SessionKey: key, PeerCertSha256: print ?? SelfSignedCert.Fingerprint(Cert), Mode: SessionMode.Tunnel);

    private static async Task<TunnelLink> LinkAsync(bool allowed = true, CancellationToken agentStop = default)
    {
        var (a, b) = await PairAsync();
        _ = TunnelLink.ServeAsync(b, Cert, "clave", allowed, agentStop);
        return await TunnelLink.ConnectAsync(a, Ticket(), false);
    }

    /// <summary>Servidor local que hace algo con cada conexión.</summary>
    private sealed class Peer : IDisposable
    {
        private readonly TcpListener _l = new(IPAddress.Loopback, 0);
        public int Port => ((IPEndPoint)_l.LocalEndpoint).Port;
        public Peer(Func<NetworkStream, Task> serve)
        {
            _l.Start();
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    TcpClient c;
                    try { c = await _l.AcceptTcpClientAsync(); } catch (Exception) { return; }
                    _ = Task.Run(async () => { using (c) try { await serve(c.GetStream()); } catch (IOException) { } });
                }
            });
        }
        public void Dispose() => _l.Stop();
        public static Peer Echo() => new(async s => { await s.CopyToAsync(s); });
    }

    private static async Task<TcpClient> OpenAsync(int port)
    {
        var c = new TcpClient { NoDelay = true };
        await c.ConnectAsync(IPAddress.Loopback, port);
        return c;
    }

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    [Fact]
    public async Task Los_datos_van_y_vuelven_enteros_por_varias_conexiones_a_la_vez()
    {
        using var echo = Peer.Echo();
        await using var link = await LinkAsync();
        using var manager = new TunnelManager((_, _) => Task.FromResult(link));
        var f = manager.Add(new TunnelRule("X", "127.0.0.1", echo.Port, 0));

        await Task.WhenAll(Enumerable.Range(0, 8).Select(async i =>
        {
            var data = RandomNumberGenerator.GetBytes(3_000_000 + i);   // más que el crédito de una conexión
            using var c = await OpenAsync(f.LocalPort);
            var back = new MemoryStream();
            var reading = c.GetStream().CopyToAsync(back);
            await c.GetStream().WriteAsync(data);
            c.Client.Shutdown(SocketShutdown.Send);                      // medio cierre: la vuelta sigue
            await reading;
            Assert.Equal(SHA256.HashData(data), SHA256.HashData(back.ToArray()));
        })).WaitAsync(Limit);
        await WaitAsync(() => link.Active == 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]     // cierra de golpe, sin leer lo que se le mandó
    public async Task Quien_lee_despacio_recibe_todo_aunque_el_otro_lado_ya_haya_cerrado(bool abrupt)
    {
        var data = RandomNumberGenerator.GetBytes(900_000);
        using var quick = new Peer(async s =>
        {
            if (!abrupt) await s.ReadExactlyAsync(new byte[4]);
            await s.WriteAsync(data);
        });
        await using var link = await LinkAsync();
        using var manager = new TunnelManager((_, _) => Task.FromResult(link));
        var f = manager.Add(new TunnelRule("X", "127.0.0.1", quick.Port, 0));
        using var c = await OpenAsync(f.LocalPort);
        c.ReceiveBufferSize = 8192;
        var stream = c.GetStream();
        if (!abrupt) { await stream.WriteAsync("hola"u8.ToArray()); c.Client.Shutdown(SocketShutdown.Send); }
        await Task.Delay(500);      // para entonces el otro lado ha acabado del todo
        if (abrupt) await stream.WriteAsync("tarde"u8.ToArray());
        await Task.Delay(300);
        var back = new MemoryStream();
        await stream.CopyToAsync(back).WaitAsync(Limit);
        Assert.Equal(data.Length, back.Length);
        Assert.Equal(SHA256.HashData(data), SHA256.HashData(back.ToArray()));
    }

    [Fact]
    public async Task Una_conexion_que_no_lee_no_frena_a_las_demas_ni_llena_la_memoria()
    {
        long sent = 0;
        using var flood = new Peer(async s => { var b = new byte[65536]; while (true) { await s.WriteAsync(b); Interlocked.Add(ref sent, b.Length); } });
        using var echo = Peer.Echo();
        await using var link = await LinkAsync();
        using var manager = new TunnelManager((_, _) => Task.FromResult(link));
        using var stuck = await OpenAsync(manager.Add(new TunnelRule("X", "127.0.0.1", flood.Port, 0)).LocalPort);
        await WaitAsync(() => Interlocked.Read(ref sent) > 0);
        long before;
        do { before = Interlocked.Read(ref sent); await Task.Delay(300); } while (Interlocked.Read(ref sent) != before);
        Assert.True(before < 40_000_000, $"{before} bytes sin que nadie lea");

        using var live = await OpenAsync(manager.Add(new TunnelRule("X", "127.0.0.1", echo.Port, 0)).LocalPort);
        await live.GetStream().WriteAsync("hola"u8.ToArray());
        var got = new byte[4];
        await live.GetStream().ReadExactlyAsync(got).AsTask().WaitAsync(Limit);
        Assert.Equal("hola"u8.ToArray(), got);
    }

    [Fact]
    public async Task Sin_permiso_no_hay_tunel()
    {
        var ex = await Assert.ThrowsAsync<TunnelRefusedException>(() => LinkAsync(allowed: false));
        Assert.True(ex.Supported);
    }

    [Fact]
    public async Task Una_version_antigua_que_manda_imagen_se_reconoce()
    {
        var (a, b) = await PairAsync();
        _ = Task.Run(async () =>
        {
            var ssl = new System.Net.Security.SslStream(b);
            await ssl.AuthenticateAsServerAsync(Cert);
            var ch = new SessionChannel(ssl);
            await ch.ReadAsync();
            await ch.SendVideoConfigAsync(new VideoConfig(1, 1));
        });
        var ex = await Assert.ThrowsAsync<TunnelRefusedException>(() => TunnelLink.ConnectAsync(a, Ticket(), false));
        Assert.False(ex.Supported);
    }

    [Fact]
    public async Task Sin_la_clave_de_sesion_o_con_otro_certificado_no_se_entra()
    {
        var (a, b) = await PairAsync();
        var serving = TunnelLink.ServeAsync(b, Cert, "clave", true);
        await Assert.ThrowsAnyAsync<Exception>(() => TunnelLink.ConnectAsync(a, Ticket("otra"), false));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => serving);

        (a, b) = await PairAsync();
        _ = TunnelLink.ServeAsync(b, Cert, "clave", true).ContinueWith(t => t.Exception);
        await Assert.ThrowsAsync<System.Security.Authentication.AuthenticationException>(() => TunnelLink.ConnectAsync(a, Ticket(print: new string('0', 64)), false));
    }

    [Fact]
    public async Task Un_destino_que_no_contesta_se_avisa_y_cierra_la_conexion_local()
    {
        var free = new TcpListener(IPAddress.Loopback, 0); free.Start();
        int closed = ((IPEndPoint)free.LocalEndpoint).Port; free.Stop();
        await using var link = await LinkAsync();
        using var manager = new TunnelManager((_, _) => Task.FromResult(link));
        var f = manager.Add(new TunnelRule("X", "127.0.0.1", closed, 0));
        var failed = new TaskCompletionSource<Exception?>();
        f.Failed += (_, e) => failed.TrySetResult(e);
        using var c = await OpenAsync(f.LocalPort);
        Assert.Null(await failed.Task.WaitAsync(Limit));
        Assert.True(await EndedAsync(c));
    }

    [Fact]
    public async Task Si_se_corta_la_sesion_la_siguiente_conexion_la_rehace()
    {
        using var echo = Peer.Echo();
        var stops = new List<CancellationTokenSource>();
        using var manager = new TunnelManager((_, _) => { stops.Add(new()); return LinkAsync(agentStop: stops[^1].Token); });
        var f = manager.Add(new TunnelRule("X", "127.0.0.1", echo.Port, 0));
        for (int i = 1; i <= 2; i++)
        {
            using var c = await OpenAsync(f.LocalPort);
            await c.GetStream().WriteAsync(new byte[] { 7 });
            Assert.Equal(7, await Task.Run(c.GetStream().ReadByte).WaitAsync(Limit));
            Assert.Equal(i, stops.Count);
            await stops[^1].CancelAsync();
            Assert.True(await EndedAsync(c));
        }
    }

    [Fact]
    public async Task Al_quitar_el_tunel_se_deja_de_escuchar_y_se_cierra_la_sesion()
    {
        var link = await LinkAsync();
        using var echo = Peer.Echo();
        var manager = new TunnelManager((_, _) => Task.FromResult(link));
        var f = manager.Add(new TunnelRule("X", "127.0.0.1", echo.Port, 0));
        using (var c = await OpenAsync(f.LocalPort)) { await c.GetStream().WriteAsync(new byte[] { 1 }); await Task.Run(c.GetStream().ReadByte).WaitAsync(Limit); }
        Assert.Throws<SocketException>(() => manager.Add(new TunnelRule("X", "127.0.0.1", 1, f.LocalPort)));   // puerto ocupado
        manager.Remove(f);
        await Assert.ThrowsAsync<SocketException>(() => OpenAsync(f.LocalPort));
        await WaitAsync(() => !link.IsAlive);
        Assert.Empty(manager.Open);
    }

    [Theory]
    [InlineData("192.168.1.20:3389", "192.168.1.20", 3389)]
    [InlineData(" nas.casa:443 ", "nas.casa", 443)]
    [InlineData("[fe80::1]:22", "fe80::1", 22)]
    public void Destinos_validos(string text, string host, int port) => Assert.Equal((host, port), TunnelRule.ParseTarget(text));

    [Theory]
    [InlineData(null)]
    [InlineData("nas")]
    [InlineData(":80")]
    [InlineData("nas:0")]
    [InlineData("nas:70000")]
    [InlineData("a b:80")]
    public void Destinos_que_no_valen(string? text) => Assert.Null(TunnelRule.ParseTarget(text));

    [Fact]
    public void Dos_sesiones_con_el_mismo_equipo_a_la_vez_no_se_pisan()
    {
        var clock = new ManualClock(DateTimeOffset.UnixEpoch);
        var s = new RegistryStore(clock, new ConfigurationBuilder().Build());
        s.Register(new RegisterRequest("A", "A", RegistryStore.HashPassword("pw"), "k"));
        var one = s.CreateSession(new CreateSessionRequest("C1", "A", "pw"))!;
        var two = s.CreateSession(new CreateSessionRequest("C2", "A", "pw", SessionMode.Tunnel))!;
        Assert.Equal(one.SessionId, s.TakePendingSession("A")!.SessionId);
        var second = s.TakePendingSession("A")!;
        Assert.Equal((two.SessionId, SessionMode.Tunnel), (second.SessionId, second.Mode));
        s.CreateSession(new CreateSessionRequest("C1", "A", "pw"));
        clock.Advance(TimeSpan.FromSeconds(61));
        Assert.Null(s.TakePendingSession("A"));   // caducado: el relay ya no espera
    }

    private static async Task<bool> EndedAsync(TcpClient c)
    {
        try { return await Task.Run(c.GetStream().ReadByte).WaitAsync(Limit) == -1; }
        catch (IOException) { return true; }
    }

    private static async Task WaitAsync(Func<bool> done)
    {
        for (int i = 0; i < 500 && !done(); i++) await Task.Delay(20);
        Assert.True(done());
    }
}
