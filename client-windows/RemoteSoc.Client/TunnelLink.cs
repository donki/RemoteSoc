using System.Collections.Concurrent;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Channels;
using RemoteSoc.Protocol;

namespace RemoteSoc.Client;

/// <summary>El otro equipo no deja abrir túneles, o su versión no los conoce.</summary>
public sealed class TunnelRefusedException(bool supported)
    : Exception(supported ? "El equipo no permite túneles." : "La versión del equipo no admite túneles.")
{
    public bool Supported { get; } = supported;
}

/// <summary>
/// Túneles como los de SSH (<c>ssh -L</c>): muchas conexiones TCP por una sola sesión cifrada de extremo a
/// extremo. Quien controla pide «conéctate a equipo:puerto» y el agente, que está en esa red, abre la
/// conexión y pasa los bytes. No hay adaptador de red ni hace falta ser administrador.
///
/// Cada conexión tiene su propio crédito (<see cref="Window"/>): una descarga a la que nadie atiende no llena
/// la memoria ni frena a las demás.
/// </summary>
public sealed class TunnelLink : IAsyncDisposable
{
    public const int Window = 1024 * 1024;
    private const int ChunkSize = 32 * 1024;
    private const int MaxStreams = 256;
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Silence = TimeSpan.FromSeconds(60);

    private sealed class Conduit
    {
        public readonly Channel<byte[]> Incoming = Channel.CreateUnbounded<byte[]>(new() { SingleReader = true });
        public readonly TaskCompletionSource<bool> Opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly CancellationTokenSource Stop = new();
        /// <summary>El otro lado ya no quiere más datos (lo que él mandó se sigue entregando).</summary>
        public readonly CancellationTokenSource StopSending = new();
        public volatile bool AllReceived;
        public readonly SemaphoreSlim Room = new(0);
        public long SendCredit = Window;
        public long Unread;
    }

    private readonly SslStream _ssl;
    private readonly SessionChannel _channel;
    private readonly bool _isAgent;
    private string _peer = "";   // para el registro: quién fue a dónde
    private readonly ConcurrentDictionary<int, Conduit> _conduits = new();
    private readonly CancellationTokenSource _stop = new();
    private Task _running = Task.CompletedTask;
    private int _nextId;
    private long _lastHeard = System.Diagnostics.Stopwatch.GetTimestamp();

    /// <summary>Conexiones abiertas ahora mismo.</summary>
    public int Active => _conduits.Count;
    public bool IsAlive => !_running.IsCompleted && !_stop.IsCancellationRequested;
    /// <summary>Acaba cuando se cierra la sesión, por cualquiera de los dos lados.</summary>
    public Task Completion => _running;

    private TunnelLink(SslStream ssl, bool isAgent) { _ssl = ssl; _channel = new SessionChannel(ssl); _isAgent = isAgent; }

    /// <summary>Lado que controla: abre la sesión y comprueba que el otro equipo admite túneles.</summary>
    public static async Task<TunnelLink> ConnectAsync(Stream relay, SessionTicket ticket, bool acceptSelfSigned, CancellationToken ct = default)
    {
        var ssl = new SslStream(relay, false, (_, cert, _, errors) =>
            SelfSignedCert.IsTrusted(cert, ticket.PeerCertSha256, acceptSelfSigned, errors == SslPolicyErrors.None));
        var link = new TunnelLink(ssl, isAgent: false);
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(40));   // puede haber alguien confirmándolo en el otro equipo
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "RemoteSoc", EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            }, limit.Token);
            await link._channel.SendAuthAsync(ticket.SessionKey, limit.Token);
            var first = await link._channel.ReadAsync(limit.Token);
            if (first is not { Type: SessionMessageType.TunnelReady } ready) throw new TunnelRefusedException(supported: first is null);
            if (ready.Payload is not [1]) throw new TunnelRefusedException(supported: true);
            link._running = Task.Run(link.RunAsync, CancellationToken.None);
            return link;
        }
        catch { await link.DisposeAsync(); throw; }
    }

    /// <summary>Lado que presta su red. Con <paramref name="allowed"/> a false contesta que no y cierra.</summary>
    public static async Task ServeAsync(Stream relay, X509Certificate2 certificate, string sessionKey, bool allowed, CancellationToken ct = default, string peer = "")
    {
        var ssl = new SslStream(relay, leaveInnerStreamOpen: false);
        await using var link = new TunnelLink(ssl, isAgent: true) { _peer = peer };
        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            limit.CancelAfter(TimeSpan.FromSeconds(15));
            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = certificate, EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            }, limit.Token);
            var first = await link._channel.ReadAsync(limit.Token);
            if (first is not { } m || !SessionChannel.IsAuth(m.Type, m.Payload, sessionKey))
                throw new UnauthorizedAccessException("El controlador no ha presentado la clave de sesión.");
            await link._channel.SendTunnelReadyAsync(allowed, limit.Token);
        }
        if (!allowed)
        {
            FileLog.Info("Túnel denegado: este equipo no los permite");
            await ssl.ShutdownAsync();
            return;
        }
        using var stop = ct.Register(link._stop.Cancel);
        link._running = link.RunAsync();
        await link._running;
    }

    /// <summary>Lleva una conexión local a <paramref name="host"/>:<paramref name="port"/> de la otra red, hasta que se
    /// cierre. False si el otro equipo no ha podido conectar.</summary>
    public async Task<bool> ForwardAsync(Socket local, string host, int port, CancellationToken ct = default)
    {
        int id = Interlocked.Increment(ref _nextId);
        var conduit = _conduits[id] = new Conduit();
        bool complete = false;
        try
        {
            if (!IsAlive) return false;
            await _channel.SendTunnelOpenAsync(id, host, port, _stop.Token);
            if (!await conduit.Opened.Task.WaitAsync(ConnectTimeout + TimeSpan.FromSeconds(5), ct)) return false;
            complete = await PumpAsync(id, conduit, local, ct);
            return true;
        }
        catch (TimeoutException) { return false; }
        finally { await CloseAsync(id, conduit, complete); }
    }

    private async Task RunAsync()
    {
        var ct = _stop.Token;
        var alive = KeepAliveAsync(ct);
        try
        {
            while (await _channel.ReadAsync(ct) is { } msg)
            {
                Interlocked.Exchange(ref _lastHeard, System.Diagnostics.Stopwatch.GetTimestamp());
                await HandleAsync(msg.Type, msg.Payload, ct);
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { /* se ha ido el otro lado */ }
        finally
        {
            await _stop.CancelAsync();
            foreach (var c in _conduits.Values) { c.Opened.TrySetResult(false); c.Incoming.Writer.TryComplete(); await c.Stop.CancelAsync(); }
            await alive;
        }
    }

    // Una red que se cae sin avisar no cierra la conexión: si no se oye nada, se da por perdida.
    private async Task KeepAliveAsync(CancellationToken ct)
    {
        try
        {
            while (true)
            {
                await Task.Delay(Silence / 4, ct);
                if (System.Diagnostics.Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastHeard)) > Silence) { await _stop.CancelAsync(); return; }
                await _channel.SendPingAsync(0, ct);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
    }

    // Nunca espera a una conexión concreta: si esperase, una lenta pararía a todas.
    private async Task HandleAsync(SessionMessageType type, byte[] p, CancellationToken ct)
    {
        switch (type)
        {
            case SessionMessageType.TunnelOpen when _isAgent:
                var (openId, host, port) = SessionChannel.ParseTunnelOpen(p);
                var opened = new Conduit();
                if (_conduits.Count >= MaxStreams || !_conduits.TryAdd(openId, opened)) await _channel.SendTunnelOpenedAsync(openId, false, ct);
                else _ = Task.Run(() => ConnectOutAsync(openId, opened, host, port), CancellationToken.None);
                break;

            case SessionMessageType.TunnelOpened:
                var (id, ok) = SessionChannel.ParseTunnelOpened(p);
                if (_conduits.TryGetValue(id, out var c)) c.Opened.TrySetResult(ok);
                break;

            case SessionMessageType.TunnelData:
                if (!_conduits.TryGetValue(SessionChannel.ParseTunnelId(p), out var target)) break;
                if (p.Length == 4) { target.AllReceived = true; target.Incoming.Writer.TryComplete(); break; }   // fin de datos en este sentido
                // Quien manda más de su crédito no respeta el protocolo.
                if (Interlocked.Add(ref target.Unread, p.Length - 4) > Window) { await target.Stop.CancelAsync(); break; }
                target.Incoming.Writer.TryWrite(p);
                break;

            case SessionMessageType.TunnelCredit:
                var (creditId, bytes) = SessionChannel.ParseTunnelCredit(p);
                if (bytes <= 0 || !_conduits.TryGetValue(creditId, out var sender)) break;
                Interlocked.Add(ref sender.SendCredit, bytes);
                sender.Room.Release();
                break;

            case SessionMessageType.TunnelClose:
                if (!_conduits.TryRemove(SessionChannel.ParseTunnelId(p), out var gone)) break;
                gone.Opened.TrySetResult(false);
                // Si ya lo mandó todo, lo que queda por entregar a la aplicación se entrega.
                await (gone.AllReceived ? gone.StopSending : gone.Stop).CancelAsync();
                break;

            case SessionMessageType.Ping:
                await _channel.SendPongAsync(p, ct);
                break;
        }
    }

    private async Task ConnectOutAsync(int id, Conduit conduit, string host, int port)
    {
        bool complete = false;
        try
        {
            using var tcp = new TcpClient { NoDelay = true };
            bool ok = false;
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, conduit.Stop.Token);
                limit.CancelAfter(ConnectTimeout);
                await tcp.ConnectAsync(host, port, limit.Token);
                ok = true;
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException or ArgumentException)
            {
                FileLog.Warn($"Túnel de '{_peer}': no se llega a {host}:{port} ({ex.Message})");
            }
            await _channel.SendTunnelOpenedAsync(id, ok, _stop.Token);
            if (!ok) return;
            FileLog.Info($"Túnel de '{_peer}' abierto hacia {host}:{port}");
            complete = await PumpAsync(id, conduit, tcp.Client, _stop.Token);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { /* sesión cerrada */ }
        finally { await CloseAsync(id, conduit, complete); }
    }

    // Los dos sentidos a la vez. Que uno acabe no corta el otro (medio cierre de TCP); un error, sí, salvo
    // que el otro lado ya lo hubiera mandado todo. True si los dos llegaron a su final.
    private async Task<bool> PumpAsync(int id, Conduit conduit, Socket socket, CancellationToken ct)
    {
        using var both = CancellationTokenSource.CreateLinkedTokenSource(ct, conduit.Stop.Token, _stop.Token);
        using var sending = CancellationTokenSource.CreateLinkedTokenSource(both.Token, conduit.StopSending.Token);
        var outgoing = Guard(SendLoopAsync(id, conduit, socket, sending.Token));
        var incoming = Guard(ReceiveLoopAsync(id, conduit, socket, both.Token));
        var ended = await Task.WhenAll(outgoing, incoming);
        return ended[0] && ended[1];

        async Task<bool> Guard(Task direction)
        {
            try { await direction; return true; }
            catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException or ObjectDisposedException)
            {
                if (!conduit.StopSending.IsCancellationRequested) await both.CancelAsync();
                return false;
            }
        }
    }

    private async Task SendLoopAsync(int id, Conduit conduit, Socket socket, CancellationToken ct)
    {
        var buffer = new byte[ChunkSize];
        while (true)
        {
            long credit;
            while ((credit = Interlocked.Read(ref conduit.SendCredit)) <= 0) await conduit.Room.WaitAsync(ct);
            int n = await socket.ReceiveAsync(buffer.AsMemory(0, (int)Math.Min(credit, buffer.Length)), ct);
            Interlocked.Add(ref conduit.SendCredit, -n);
            await _channel.SendTunnelDataAsync(id, buffer.AsMemory(0, n), ct);
            if (n == 0) return;
        }
    }

    private async Task ReceiveLoopAsync(int id, Conduit conduit, Socket socket, CancellationToken ct)
    {
        int owed = 0;
        await foreach (var p in conduit.Incoming.Reader.ReadAllAsync(ct))
        {
            for (int sent = 4; sent < p.Length;) sent += await socket.SendAsync(p.AsMemory(sent), ct);
            Interlocked.Add(ref conduit.Unread, -(p.Length - 4));
            owed += p.Length - 4;
            if (owed < Window / 4) continue;
            await _channel.SendTunnelCreditAsync(id, owed, ct);
            owed = 0;
        }
        socket.Shutdown(SocketShutdown.Send);
    }

    // Una conexión que acabó bien no manda nada: el otro lado ya tiene el fin de datos y puede estar entregándolos.
    private async Task CloseAsync(int id, Conduit conduit, bool complete)
    {
        await conduit.Stop.CancelAsync();
        if (!_conduits.TryRemove(id, out _) || complete || _stop.IsCancellationRequested) return;
        try { await _channel.SendTunnelCloseAsync(id, _stop.Token); }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _ssl.DisposeAsync();
        await _running;
    }
}
