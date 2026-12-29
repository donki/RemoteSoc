using System.Net.Security;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using RemoteSoc.Protocol;

namespace RemoteSoc.Client;

/// <summary>
/// Lado controlador. Recibe los frames comprimidos, los descomprime a BGRA y los expone vía
/// <see cref="FrameReceived"/> para que la UI los pinte; envía al agente input, texto de
/// portapapeles y ficheros, y recibe del agente portapapeles y ficheros.
/// </summary>
public sealed class SessionViewer
{
    /// <summary>Aceptar el certificado autofirmado del agente en el TLS de la sesión.</summary>
    public bool AcceptSelfSigned { get; init; } = true;

    /// <summary>Clave de sesión del billete, que se presenta al agente.</summary>
    public string SessionKey { get; init; } = "";
    /// <summary>Huella del certificado del agente (la del billete): solo se acepta ese.</summary>
    public string PeerCertSha256 { get; init; } = "";

    public event Action<int, int>? ConfigReceived;
    /// <summary>Pantalla entera: ancho, alto, stride y BGRA.</summary>
    public event Action<int, int, int, byte[]>? FrameReceived;
    /// <summary>Zona que ha cambiado: posición, tamaño, stride y BGRA.</summary>
    public event Action<Rectangle, int, byte[]>? PatchReceived;
    /// <summary>Fotograma completo: ya se puede pintar.</summary>
    public event Action? FrameCompleted;
    /// <summary>Pantallas disponibles en el agente: (count, currentIndex).</summary>
    public event Action<int, int>? MonitorInfoReceived;
    /// <summary>Texto de portapapeles recibido del agente.</summary>
    public event Action<string>? ClipboardReceived;
    /// <summary>Ruta de un fichero recibido del agente.</summary>
    public event Action<string>? FileReceived;

    private SessionChannel? _channel;
    private FileTransfer? _files;

    // Estadísticas de red (las lee la UI por sondeo para mostrar KB/s y fps).
    private long _totalEncodedBytes;
    private int _totalFrames;
    /// <summary>Bytes comprimidos de vídeo recibidos en total (acumulado).</summary>
    public long TotalEncodedBytes => Interlocked.Read(ref _totalEncodedBytes);
    /// <summary>Frames de vídeo recibidos en total (acumulado).</summary>
    public int TotalFrames => Volatile.Read(ref _totalFrames);
    /// <summary>Milisegundos de ida y vuelta hasta el equipo remoto (-1 = aún no medido).</summary>
    public int LatencyMs { get; private set; } = -1;

    public ValueTask SendPingAsync(CancellationToken ct = default) =>
        _channel?.SendPingAsync(System.Diagnostics.Stopwatch.GetTimestamp(), ct) ?? ValueTask.CompletedTask;

    public ValueTask SendInputAsync(InputMessage m, CancellationToken ct = default) =>
        _channel?.SendInputAsync(m, ct) ?? ValueTask.CompletedTask;

    public ValueTask SendClipboardAsync(string text, CancellationToken ct = default) =>
        _channel?.SendClipboardTextAsync(text, ct) ?? ValueTask.CompletedTask;

    /// <summary>Pide al agente capturar otra pantalla (índice 0..count-1).</summary>
    public ValueTask SendSelectMonitorAsync(int index, CancellationToken ct = default) =>
        _channel?.SendSelectMonitorAsync(index, ct) ?? ValueTask.CompletedTask;

    /// <summary>Pide al agente cambiar la calidad (1..100) y el modo blanco y negro.</summary>
    public ValueTask SendSetQualityAsync(int quality, bool grayscale, CancellationToken ct = default) =>
        _channel?.SendSetQualityAsync(quality, grayscale, ct) ?? ValueTask.CompletedTask;

    public Task SendFileAsync(string path, CancellationToken ct = default, Action<long, long>? progress = null) =>
        _files?.SendFileAsync(path, ct, progress) ?? Task.CompletedTask;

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
        using var files = _files = new FileTransfer(channel);
        _files.FileReceived += p => FileReceived?.Invoke(p);

        var decoder = NativeCore.DecoderCreate();
        if (decoder == IntPtr.Zero)
            throw new InvalidOperationException("No se pudo crear el descodificador.");

        try
        {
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
                        if (NativeCore.DecoderDecode(decoder, vf.Encoded, vf.Encoded.Length,
                                out var ptr, out var w, out var h, out var stride) == 1)
                        {
                            var buf = new byte[stride * h];
                            Marshal.Copy(ptr, buf, 0, buf.Length);
                            FrameReceived?.Invoke(w, h, stride, buf);
                        }
                        break;

                    case SessionMessageType.VideoPatch:
                        var patch = SessionChannel.ParseVideoPatch(payload);
                        Interlocked.Add(ref _totalEncodedBytes, patch.Encoded.Length);
                        if (NativeCore.DecoderDecode(decoder, patch.Encoded, patch.Encoded.Length,
                                out var pp, out var pw, out var ph, out var pstride) == 1)
                        {
                            var pbuf = new byte[pstride * ph];
                            Marshal.Copy(pp, pbuf, 0, pbuf.Length);
                            PatchReceived?.Invoke(new Rectangle(patch.X, patch.Y, pw, ph), pstride, pbuf);
                        }
                        break;

                    case SessionMessageType.FrameEnd:
                        Interlocked.Increment(ref _totalFrames);
                        FrameCompleted?.Invoke();
                        await channel.SendFrameAckAsync(SessionChannel.ParseSequence(payload), ct);
                        break;

                    case SessionMessageType.Pong:
                        var stamp = SessionChannel.ParsePong(payload);
                        if (!_files.OnPong(stamp)) LatencyMs = (int)System.Diagnostics.Stopwatch.GetElapsedTime(stamp).TotalMilliseconds;
                        break;

                    case SessionMessageType.Ping:
                        await channel.SendPongAsync(payload, ct);
                        break;

                    case SessionMessageType.MonitorInfo:
                        var mi = SessionChannel.ParseMonitorInfo(payload);
                        MonitorInfoReceived?.Invoke(mi.Count, mi.Current);
                        break;

                    case SessionMessageType.ClipboardText:
                        ClipboardReceived?.Invoke(SessionChannel.ParseClipboardText(payload));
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

                    case SessionMessageType.FileResult:
                        var (rid, ok) = SessionChannel.ParseFileResult(payload);
                        _files.OnResult(rid, ok);
                        break;
                }
            }
        }
        finally
        {
            _channel = null;
            if (decoder != IntPtr.Zero) NativeCore.DecoderDestroy(decoder);
        }
    }
}
