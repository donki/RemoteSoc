namespace RemoteSoc.Client;

/// <summary>
/// Un servidor con varias direcciones (la de la VPN y la de Internet, por ejemplo). Las peticiones van
/// a la última que contestó; si deja de contestar, se prueba la siguiente y se sigue con ella.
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
                Volatile.Write(ref _current, index);
                return response;
            }
            // Solo si no se llegó a conectar: repetir una petición ya enviada podría duplicarla.
            catch (Exception ex) when (i + 1 < addresses.Count && !ct.IsCancellationRequested && NotConnected(ex)) { }
        }
    }

    private static bool NotConnected(Exception ex) =>
        ex is HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError }
        || ex is TaskCanceledException { InnerException: TimeoutException };   // ConnectTimeout
}
