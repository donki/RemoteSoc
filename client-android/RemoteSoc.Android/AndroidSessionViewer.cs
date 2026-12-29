using System.Net.Security;
using System.Security.Authentication;
using Android.Graphics;
using RemoteSoc.Client;
using RemoteSoc.Protocol;

namespace RemoteSoc.Android;

/// <summary>
/// Visor de sesión para Android (lado controlador). Descodifica los frames MJPEG con
/// BitmapFactory (pantalla entera o solo las zonas que cambian), envía input táctil y soporta transferencia de ficheros en ambos sentidos.
/// </summary>
public sealed class AndroidSessionViewer
{
    /// <summary>Aceptar el certificado autofirmado del agente en el TLS de la sesión.</summary>
    public bool AcceptSelfSigned { get; init; } = true;

    /// <summary>Clave de sesión del billete, que se presenta al agente.</summary>
    public string SessionKey { get; init; } = "";
    /// <summary>Huella del certificado del agente (la del billete): solo se acepta ese.</summary>
    public string PeerCertSha256 { get; init; } = "";

    /// <summary>Imagen entera nueva.</summary>
    public event Action<Bitmap>? FrameReady;
    /// <summary>Una zona que ha cambiado y dónde va.</summary>
    public event Action<Bitmap, int, int>? PatchReady;
    /// <summary>Fotograma completo: ya se puede pintar.</summary>
    public event Action? FrameCompleted;
    public event Action<int, int>? ConfigReceived;
    /// <summary>Pantallas disponibles en el agente: (count, currentIndex).</summary>
    public event Action<int, int>? MonitorInfoReceived;
    /// <summary>Tras un clic: si ha caído en una casilla en la que se puede escribir.</summary>
    public event Action<bool>? TextFocusChanged;
    /// <summary>Ruta de un fichero recibido del equipo remoto.</summary>
    public event Action<string>? FileReceived;

    /// <summary>Carpeta donde guardar ficheros recibidos (la fija la actividad).</summary>
    public string? DownloadDir { get; set; }

    private SessionChannel? _channel;
    private FileTransfer? _files;

    private long _totalEncodedBytes;
    private int _totalFrames;
    /// <summary>Bytes comprimidos de vídeo recibidos en total (para el indicador de velocidad).</summary>
    public long TotalEncodedBytes => Interlocked.Read(ref _totalEncodedBytes);
    public int TotalFrames => Volatile.Read(ref _totalFrames);
    /// <summary>Milisegundos de ida y vuelta hasta el equipo remoto (-1 = aún no medido).</summary>
    public int LatencyMs { get; private set; } = -1;

    public ValueTask SendPingAsync(CancellationToken ct = default) =>
        _channel?.SendPingAsync(System.Diagnostics.Stopwatch.GetTimestamp(), ct) ?? ValueTask.CompletedTask;

    public ValueTask SendInputAsync(InputMessage m, CancellationToken ct = default) =>
        _channel?.SendInputAsync(m, ct) ?? ValueTask.CompletedTask;

    /// <summary>Pide al agente capturar otra pantalla (índice 0..count-1).</summary>
    public ValueTask SendSelectMonitorAsync(int index, CancellationToken ct = default) =>
        _channel?.SendSelectMonitorAsync(index, ct) ?? ValueTask.CompletedTask;

    /// <summary>Pide al agente cambiar la calidad (1..100) y el modo blanco y negro.</summary>
    public ValueTask SendSetQualityAsync(int quality, bool grayscale, CancellationToken ct = default) =>
        _channel?.SendSetQualityAsync(quality, grayscale, ct) ?? ValueTask.CompletedTask;

    public Task SendFileAsync(string path, CancellationToken ct = default) =>
        _files?.SendFileAsync(path, ct) ?? Task.CompletedTask;

    public async Task RunAsync(Stream stream, CancellationToken ct = default)
    {
        // Cliente TLS sobre el relay: solo vale el certificado cuya huella trae el billete.
        await using var ssl = new SslStream(stream, leaveInnerStreamOpen: false, (_, cert, _, errors) =>
            SelfSignedCert.IsTrusted(cert, PeerCertSha256, AcceptSelfSigned, errors == SslPolicyErrors.None));
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = "RemoteSoc",
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
        }, ct);

        var channel = new SessionChannel(ssl);
        await channel.SendAuthAsync(SessionKey, ct);
        _channel = channel;
        using var files = _files = new FileTransfer(channel, DownloadDir);
        _files.FileReceived += p => FileReceived?.Invoke(p);

        while (!ct.IsCancellationRequested)
        {
            var msg = await channel.ReadAsync(ct);
            if (msg is null) break;
            var (type, payload) = msg.Value;

            switch (type)
            {
                case SessionMessageType.VideoConfig:
                    var cfg = SessionChannel.ParseVideoConfig(payload);
                    ConfigReceived?.Invoke(cfg.Width, cfg.Height);
                    break;

                case SessionMessageType.VideoFrame:
                    var vf = SessionChannel.ParseVideoFrame(payload);
                    Interlocked.Add(ref _totalEncodedBytes, vf.Encoded.Length);
                    // Modificable: encima se irán dibujando las zonas que cambien.
                    var bmp = BitmapFactory.DecodeByteArray(vf.Encoded, 0, vf.Encoded.Length, new BitmapFactory.Options { InMutable = true });
                    if (bmp is not null) FrameReady?.Invoke(bmp);
                    break;

                case SessionMessageType.VideoPatch:
                    var patch = SessionChannel.ParseVideoPatch(payload);
                    Interlocked.Add(ref _totalEncodedBytes, patch.Encoded.Length);
                    using (var zone = BitmapFactory.DecodeByteArray(patch.Encoded, 0, patch.Encoded.Length))
                        if (zone is not null) { PatchReady?.Invoke(zone, patch.X, patch.Y); zone.Recycle(); }
                    break;

                case SessionMessageType.FrameEnd:
                    Interlocked.Increment(ref _totalFrames);
                    FrameCompleted?.Invoke();
                    await channel.SendFrameAckAsync(SessionChannel.ParseSequence(payload), ct);
                    break;

                case SessionMessageType.Ping:
                    await channel.SendPongAsync(payload, ct);
                    break;

                case SessionMessageType.Pong:
                    var stamp = SessionChannel.ParsePong(payload);
                    if (!_files.OnPong(stamp)) LatencyMs = (int)System.Diagnostics.Stopwatch.GetElapsedTime(stamp).TotalMilliseconds;
                    break;

                case SessionMessageType.FileResult:
                    var (rid, ok) = SessionChannel.ParseFileResult(payload);
                    _files.OnResult(rid, ok);
                    break;

                case SessionMessageType.MonitorInfo:
                    var mi = SessionChannel.ParseMonitorInfo(payload);
                    MonitorInfoReceived?.Invoke(mi.Count, mi.Current);
                    break;

                case SessionMessageType.TextFocus:
                    TextFocusChanged?.Invoke(SessionChannel.ParseTextFocus(payload));
                    break;

                case SessionMessageType.FileOffer:
                    var (oid, name, len) = SessionChannel.ParseFileOffer(payload);
                    _files.OnOffer(oid, name, len);
                    break;

                case SessionMessageType.FileChunk:
                    var (cid, data) = SessionChannel.ParseFileChunk(payload);
                    _files.OnChunk(cid, data);
                    break;

                case SessionMessageType.FileEnd:
                    _files.OnEnd(SessionChannel.ParseFileEnd(payload));
                    break;
            }
        }
    }
}
