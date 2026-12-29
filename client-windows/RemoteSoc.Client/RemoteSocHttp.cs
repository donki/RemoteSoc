using RemoteSoc.Protocol;

namespace RemoteSoc.Client;

/// <summary>
/// Fábrica de <see cref="HttpClient"/> para hablar con la API por HTTPS. El certificado del servidor
/// es autofirmado: con su huella en la configuración solo se acepta ese; la clave de acceso va en
/// todas las peticiones.
/// </summary>
public static class RemoteSocHttp
{
    public static HttpClient Create(string baseUrl, bool acceptSelfSigned = true, TimeSpan? timeout = null,
        string? accessKey = null, string? certSha256 = null)
    {
        var addresses = ServerAddresses.Parse(baseUrl);
        // Con varias direcciones, la que no contesta se descarta pronto.
        var handler = new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(addresses.Count > 1 ? 4 : 10) };
        if (acceptSelfSigned || !string.IsNullOrWhiteSpace(certSha256))
            handler.SslOptions.RemoteCertificateValidationCallback = (_, cert, _, errors) =>
                SelfSignedCert.IsTrusted(cert, certSha256, acceptSelfSigned, errors == System.Net.Security.SslPolicyErrors.None);
        // Si no, la validación estándar del sistema (exige CA de confianza).
        var http = new HttpClient(addresses.Count > 1 ? new FailoverHandler(addresses, handler) : handler)
        {
            BaseAddress = addresses.Count > 0 ? addresses[0] : new Uri(baseUrl),
            Timeout = timeout ?? TimeSpan.FromSeconds(15),
        };
        if (!string.IsNullOrWhiteSpace(accessKey))
            http.DefaultRequestHeaders.TryAddWithoutValidation(ApiHeaders.AccessKey, accessKey.Trim());
        return http;
    }
}
