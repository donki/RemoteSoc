// =====================================================================================
//  RemoteSoc — utilidades comunes de las pruebas: servidor en proceso, reloj manual, carpetas
//  temporales, puertos efímeros en 127.0.0.1 y un HttpMessageHandler de mentira.
// =====================================================================================

using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RemoteSocServer;

namespace RemoteSoc.Tests;

/// <summary>Reloj que solo avanza cuando la prueba lo mueve.</summary>
internal sealed class ManualClock(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;
    public override DateTimeOffset GetUtcNow() => Now;
    public void Advance(TimeSpan by) => Now += by;
}

/// <summary>Carpeta temporal propia de cada prueba; se borra al terminar.</summary>
internal sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(
        System.IO.Path.GetTempPath(), "remotesoc-tests", Guid.NewGuid().ToString("N"));

    public TempDir() => Directory.CreateDirectory(Path);

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); } catch { /* ficheros en uso: los limpia el SO */ }
    }
}

internal static class Net
{
    public static TcpListener Listen()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return l;
    }

    public static int Port(this TcpListener l) => ((IPEndPoint)l.LocalEndpoint).Port;
}

/// <summary>Arranca RemoteSocServer en proceso (TestServer, sin puertos) con la configuración dada.</summary>
internal static class ServerHost
{
    public const string User = "admin";
    public const string Pass = "secreto";

    public static WebApplicationFactory<Program> Create(
        IDictionary<string, string?>? settings = null, string? updatesDir = null)
    {
        var cfg = new Dictionary<string, string?>
        {
            ["Api:User"] = User,
            ["Api:Password"] = Pass,
            ["Relay:Host"] = "127.0.0.1",
            ["Relay:Port"] = "21117",
        };
        if (settings is not null)
            foreach (var kv in settings) cfg[kv.Key] = kv.Value;

        return new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(cfg));
            if (updatesDir is not null)
                b.ConfigureTestServices(s => s.AddSingleton(sp => new UpdateService(
                    sp.GetRequiredService<IConfiguration>(),
                    sp.GetRequiredService<ILogger<UpdateService>>(),
                    updatesDir)));
        });
    }
}

/// <summary>Handler HTTP programable: cada petición pasa por <see cref="Respond"/>.</summary>
internal sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<string> Calls { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        lock (Calls) Calls.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
        return Task.FromResult(respond(request));
    }

    public static HttpClient Client(Func<HttpRequestMessage, HttpResponseMessage> respond, out StubHandler handler)
    {
        handler = new StubHandler(respond);
        return new HttpClient(handler) { BaseAddress = new Uri("http://remotesoc.test") };
    }
}

/// <summary>Stream que entrega los datos de uno en uno (como una red lenta).</summary>
internal sealed class TrickleStream(byte[] data) : Stream
{
    private int _pos;
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => data.Length;
    public override long Position { get => _pos; set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count)
    {
        if (_pos >= data.Length || count == 0) return 0;
        buffer[offset] = data[_pos++];
        return 1;
    }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
