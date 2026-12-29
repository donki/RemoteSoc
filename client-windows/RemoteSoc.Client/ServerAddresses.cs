using System.Diagnostics;
using System.Net.Sockets;

namespace RemoteSoc.Client;

/// <summary>
/// Un servidor con varias direcciones (la de la VPN y la de Internet, por ejemplo). Las peticiones van
/// a la última que contestó; si deja de contestar, se prueba la siguiente y se sigue con ella. Cuando
/// una anterior vuelve a contestar se regresa a ella: van por orden de preferencia.
/// </summary>
public static class ServerAddresses
{
    /// <summary>Direcciones válidas (https) de un texto separado por «;», comas o espacios.</summary>
    public static IReadOnlyList<Uri> Parse(string? text) => (text ?? "")
        .Split([';', ',', ' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(s => Uri.TryCreate(s, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps ? u : null)
        .OfType<Uri>().Distinct().ToList();
}

/// <summary>Reparte las peticiones entre las direcciones de <see cref="ServerAddresses"/>.</summary>
public sealed class FailoverHandler(IReadOnlyList<Uri> addresses, HttpMessageHandler inner) : DelegatingHandler(inner)
{
    private int _current;
    private long _lastProbe = Stopwatch.GetTimestamp();

    /// <summary>Cada cuánto se mira si vuelve a contestar una dirección preferida.</summary>
    public TimeSpan ProbeInterval { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>¿Contesta esta dirección? Se mira aparte, sin hacer esperar a ninguna petición.</summary>
    public Func<Uri, Task<bool>> Probe { get; init; } = ConnectsAsync;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        int first = Volatile.Read(ref _current);
        for (int i = 0; ; i++)
        {
            int index = (first + i) % addresses.Count;
            request.RequestUri = new Uri(addresses[index], request.RequestUri!.PathAndQuery);
            try
            {
                var response = await base.SendAsync(request, ct);
                // Si entretanto se ha vuelto a una preferida, no se deshace.
                if (index != first) Volatile.Write(ref _current, index);
                else if (index > 0) ProbePreferred(index);
                return response;
            }
            // Solo si no se llegó a conectar: repetir una petición ya enviada podría duplicarla.
            catch (Exception ex) when (i + 1 < addresses.Count && !ct.IsCancellationRequested && NotConnected(ex)) { }
        }
    }

    private void ProbePreferred(int current)
    {
        long last = Interlocked.Read(ref _lastProbe);
        if (Stopwatch.GetElapsedTime(last) < ProbeInterval) return;
        if (Interlocked.CompareExchange(ref _lastProbe, Stopwatch.GetTimestamp(), last) != last) return;   // ya lo mira otra petición
        _ = Task.Run(async () =>
        {
            for (int i = 0; i < current; i++)
                if (await Probe(addresses[i])) { Interlocked.CompareExchange(ref _current, i, current); return; }
        });
    }

    private static async Task<bool> ConnectsAsync(Uri address)
    {
        using var tcp = new TcpClient();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        try { await tcp.ConnectAsync(address.Host, address.Port, timeout.Token); return true; }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException) { return false; }
    }

    // SecureConnectionError: en esa dirección contesta otro equipo, con otro certificado.
    private static bool NotConnected(Exception ex) =>
        ex is HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError or HttpRequestError.NameResolutionError }
        || ex is TaskCanceledException { InnerException: TimeoutException };   // ConnectTimeout
}
