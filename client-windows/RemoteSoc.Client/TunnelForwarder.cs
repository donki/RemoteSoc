using System.Net;
using System.Net.Sockets;

namespace RemoteSoc.Client;

/// <summary>Destino de un túnel: un puerto de este equipo que lleva a equipo:puerto de la otra red.</summary>
public sealed record TunnelRule(string DeviceId, string Host, int Port, int LocalPort)
{
    /// <summary>«192.168.1.20:3389», «nas:443» o «[fe80::1]:22». Null si no es un destino.</summary>
    public static (string Host, int Port)? ParseTarget(string? text)
    {
        text = (text ?? "").Trim();
        int colon = text.LastIndexOf(':');
        if (colon <= 0 || !int.TryParse(text.AsSpan(colon + 1), out int port) || port is < 1 or > 65535) return null;
        var host = text[..colon].Trim('[', ']');
        return Uri.CheckHostName(host) == UriHostNameType.Unknown ? null : (host, port);
    }
}

/// <summary>
/// Un túnel abierto en este equipo. Escucha SOLO en 127.0.0.1, así que nadie más de la red puede usarlo. La
/// sesión con el otro equipo se abre con la primera conexión y se rehace sola si se corta.
/// </summary>
public sealed class TunnelForwarder : IDisposable
{
    private readonly TcpListener _listener;
    private readonly Func<CancellationToken, Task<TunnelLink>> _link;
    private readonly CancellationTokenSource _stop = new();

    /// <summary>El túnel, ya con el puerto que le ha tocado.</summary>
    public TunnelRule Rule { get; }
    public int LocalPort => Rule.LocalPort;
    /// <summary>Una conexión no ha podido llegar a su destino (y por qué, si ha habido un error).</summary>
    public event Action<TunnelForwarder, Exception?>? Failed;
    /// <summary>Una conexión ha llegado a su destino.</summary>
    public event Action<TunnelForwarder>? Connected;

    /// <summary>Empieza a escuchar. Con LocalPort 0 elige Windows un puerto libre.</summary>
    /// <exception cref="SocketException">El puerto está ocupado.</exception>
    public TunnelForwarder(TunnelRule rule, Func<CancellationToken, Task<TunnelLink>> link)
    {
        _link = link;
        _listener = new TcpListener(IPAddress.Loopback, rule.LocalPort);
        _listener.ExclusiveAddressUse = true;
        _listener.Start();
        Rule = rule with { LocalPort = ((IPEndPoint)_listener.LocalEndpoint).Port };
        _ = AcceptAsync();
    }

    private async Task AcceptAsync()
    {
        try { while (true) _ = HandleAsync(await _listener.AcceptSocketAsync(_stop.Token)); }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
    }

    private async Task HandleAsync(Socket local)
    {
        using (local)
        {
            try
            {
                local.NoDelay = true;
                var link = await _link(_stop.Token);
                Connected?.Invoke(this);
                if (!await link.ForwardAsync(local, Rule.Host, Rule.Port, _stop.Token)) Failed?.Invoke(this, null);
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
            catch (Exception ex)
            {
                FileLog.Warn($"Túnel {LocalPort} -> {Rule.Host}:{Rule.Port}: sin sesión con '{Rule.DeviceId}'", ex);
                Failed?.Invoke(this, ex);
            }
        }
    }

    public void Dispose() { _stop.Cancel(); _listener.Dispose(); }
}

/// <summary>Los túneles abiertos en este equipo: una sola sesión por cada equipo de destino.</summary>
public sealed class TunnelManager(Func<string, CancellationToken, Task<TunnelLink>> connect) : IDisposable
{
    private sealed class Peer { public readonly SemaphoreSlim Gate = new(1, 1); public TunnelLink? Link; }

    private readonly Dictionary<string, Peer> _peers = [];
    private readonly List<TunnelForwarder> _open = [];
    private readonly Lock _lock = new();

    public IReadOnlyList<TunnelForwarder> Open { get { lock (_lock) return [.. _open]; } }

    /// <summary>Una conexión de cualquier túnel no ha llegado a su destino.</summary>
    public event Action<TunnelForwarder, Exception?>? Failed;

    /// <summary>Abre ya la sesión con el equipo, si no lo está: así los errores salen al abrir el túnel.</summary>
    public Task EnsureAsync(string deviceId, CancellationToken ct = default) => LinkAsync(deviceId, ct);

    public TunnelForwarder Add(TunnelRule rule)
    {
        var f = new TunnelForwarder(rule, ct => LinkAsync(rule.DeviceId, ct));
        f.Failed += (sender, ex) => Failed?.Invoke(sender, ex);
        lock (_lock) _open.Add(f);
        FileLog.Info($"Túnel: 127.0.0.1:{f.LocalPort} -> {rule.Host}:{rule.Port} por '{rule.DeviceId}'");
        return f;
    }

    public void Remove(TunnelForwarder f)
    {
        f.Dispose();
        TunnelLink? idle = null;
        lock (_lock)
        {
            _open.Remove(f);
            if (_open.All(o => o.Rule.DeviceId != f.Rule.DeviceId) && _peers.Remove(f.Rule.DeviceId, out var peer)) idle = peer.Link;
        }
        if (idle is not null) _ = idle.DisposeAsync().AsTask();
    }

    private async Task<TunnelLink> LinkAsync(string deviceId, CancellationToken ct)
    {
        Peer peer;
        lock (_lock) if (!_peers.TryGetValue(deviceId, out peer!)) _peers[deviceId] = peer = new Peer();
        await peer.Gate.WaitAsync(ct);
        try
        {
            if (peer.Link is { IsAlive: true } alive) return alive;
            if (peer.Link is { } dead) await dead.DisposeAsync();
            peer.Link = null;
            return peer.Link = await connect(deviceId, ct);
        }
        finally { peer.Gate.Release(); }
    }

    public void Dispose()
    {
        foreach (var f in Open) Remove(f);
        List<Peer> left;
        lock (_lock) { left = [.. _peers.Values]; _peers.Clear(); }
        foreach (var p in left) if (p.Link is { } link) _ = link.DisposeAsync().AsTask();
    }
}
