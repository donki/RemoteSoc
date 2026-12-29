using System.Net.Security;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using RemoteSoc.Protocol;

namespace RemoteSoc.Client;

/// <summary>
/// Lado servido (agente). Captura el escritorio con el núcleo nativo, comprime cada frame y
/// lo envía por el canal de sesión; en paralelo recibe del controlador eventos de input (que
/// inyecta), texto de portapapeles y ficheros. El stream ya debe estar emparejado en el relay.
/// </summary>
public sealed class SessionHost
{
    public int TargetFps { get; init; } = 30;
    public int Quality { get; init; } = 60;

    /// <summary>Clave de sesión del billete: el controlador tiene que presentarla lo primero.</summary>
    public string SessionKey { get; init; } = "";

    /// <summary>Agente del servicio: nadie delante. Espera a que haya imagen, mantiene encendida la pantalla y
    /// atiende Ctrl+Alt+Supr.</summary>
    public bool Unattended { get; init; }

    /// <summary>Dónde se dejan los archivos recibidos (por defecto, Descargas del usuario).</summary>
    public string? DownloadDir { get; init; }

    /// <summary>A partir de este ancho la imagen se manda a la mitad, salvo en calidad alta.</summary>
    public const int HalfSizeFrom = 2300;
    public const int FullSizeQuality = 80;
    private const int MaxRects = 24;

    /// <summary>Texto de portapapeles recibido del controlador.</summary>
    public event Action<string>? ClipboardReceived;
    /// <summary>Ruta de un fichero recibido del controlador.</summary>
    public event Action<string>? FileReceived;

    private SessionChannel? _channel;
    private FileTransfer? _files;

    // Multimonitor: pantalla capturada ahora y la solicitada por el controlador.
    private int _currentMonitor;
    private int _requestedMonitor;
    private int _monitorCount = 1;

    // Calidad de la retransmisión, ajustable en caliente por el controlador.
    // Empaquetada en un int para leer/escribir atómicamente: bits 0..15 calidad, bit 16 grises.
    private int _qualityPacked;
    private readonly FrameFlow _flow = new();

    public ValueTask SendClipboardAsync(string text, CancellationToken ct = default) =>
        _channel?.SendClipboardTextAsync(text, ct) ?? ValueTask.CompletedTask;

    public Task SendFileAsync(string path, CancellationToken ct = default, Action<long, long>? progress = null) =>
        _files?.SendFileAsync(path, ct, progress) ?? Task.CompletedTask;

    public async Task RunAsync(Stream stream, CancellationToken ct = default)
    {
        // Cifra el canal de sesión: este lado (agente) actúa de servidor TLS con cert autofirmado.
        // El relay solo ve bytes TLS opacos; el contenido va cifrado extremo a extremo entre clientes.
        await using var ssl = new SslStream(stream, leaveInnerStreamOpen: false);
        await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
        {
            ServerCertificate = AgentIdentity.Certificate,
            ClientCertificateRequired = false,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
        }, ct);

        var channel = new SessionChannel(ssl);
        await RequireAuthAsync(channel, ct);
        _channel = channel;
        using var files = _files = new FileTransfer(channel, DownloadDir);
        files.FileReceived += p => FileReceived?.Invoke(p);

        // Si el controlador se va, se para también la captura.
        using var session = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var receiving = Task.Run(async () =>
        {
            try { await ReceiveLoopAsync(channel, session.Token); }
            finally { await session.CancelAsync(); }
        }, CancellationToken.None);

        try { await CaptureLoopAsync(channel, session.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { /* se fue el controlador */ }
        finally
        {
            _channel = null;
            await session.CancelAsync();
            try { await receiving; }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
        }
    }

    // Lo primero que llega tiene que ser la clave del billete: conocer el token del relay no basta.
    private async Task RequireAuthAsync(SessionChannel channel, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        var first = await channel.ReadAsync(limit.Token);
        if (first is not { } m || !SessionChannel.IsAuth(m.Type, m.Payload, SessionKey))
            throw new UnauthorizedAccessException("El controlador no ha presentado la clave de sesión.");
    }

    private async Task CaptureLoopAsync(SessionChannel channel, CancellationToken ct)
    {
        if (Unattended) NativeCore.KeepDisplayOn(1);
        var capture = NativeCore.CaptureCreate(_currentMonitor);
        if (capture == IntPtr.Zero && !Unattended)
            throw new InvalidOperationException("No se pudo iniciar la captura DXGI (¿sin sesión de escritorio?).");
        _monitorCount = Math.Max(1, NativeCore.CaptureMonitorCount());
        var encoder = NativeCore.EncoderCreate(Quality);
        var differ = NativeCore.DifferCreate();
        // Calidad inicial, color; si el controlador ya pidió otra, se respeta.
        Interlocked.CompareExchange(ref _qualityPacked, Quality & 0xFFFF, 0);

        var frameTime = TimeSpan.FromMilliseconds(1000.0 / Math.Max(1, TargetFps));
        var rects = new NativeCore.Rect[MaxRects];
        var frame = new NativeCore.Frame();
        (int Width, int Height) announced = default;
        bool full = true, degraded = false;
        int appliedPack = -1, lostFor = 0;
        long lastWake = System.Diagnostics.Stopwatch.GetTimestamp();
        long lastSent = System.Diagnostics.Stopwatch.GetTimestamp();
        NativeCore.BeginPreciseTimer(1);

        try
        {
            while (!ct.IsCancellationRequested)
            {
                await _flow.WaitForRoomAsync(ct);
                if (Unattended && System.Diagnostics.Stopwatch.GetElapsedTime(lastWake) > TimeSpan.FromSeconds(20))
                {
                    lastWake = System.Diagnostics.Stopwatch.GetTimestamp();
                    NativeCore.KeepDisplayOn(0);
                }
                long started = System.Diagnostics.Stopwatch.GetTimestamp();

                // ¿El controlador pidió otra pantalla? Recrea el capturador para ese monitor.
                int want = Volatile.Read(ref _requestedMonitor);
                if (want != _currentMonitor && want >= 0 && want < _monitorCount)
                {
                    NativeCore.CaptureDestroy(capture);
                    capture = NativeCore.CaptureCreate(want);
                    if (capture != IntPtr.Zero) _currentMonitor = want;
                    else { Volatile.Write(ref _requestedMonitor, _currentMonitor); capture = NativeCore.CaptureCreate(_currentMonitor); }
                    announced = default;
                    _last = default;
                    full = true;
                }

                int pack = Volatile.Read(ref _qualityPacked);
                int requested = pack & 0xFFFF;
                if (pack != appliedPack)
                {
                    // Al pasar de media resolución a entera (o al revés) hace falta volver a capturar: un
                    // capturador nuevo entrega la pantalla completa aunque no se mueva nada.
                    if (appliedPack != -1 && (requested >= FullSizeQuality) != ((appliedPack & 0xFFFF) >= FullSizeQuality))
                    {
                        if (capture != IntPtr.Zero) NativeCore.CaptureDestroy(capture);
                        capture = NativeCore.CaptureCreate(_currentMonitor);
                        _last = default;
                    }
                    appliedPack = pack;
                    full = true;
                    NativeCore.EncoderSetGrayscale(encoder, (pack & 0x10000) != 0 ? 1 : 0);
                }

                int r = capture == IntPtr.Zero ? -1 : NativeCore.CaptureGrab(capture, ref frame, 100);
                if (r < 0)
                {
                    // Pantalla de bloqueo, aviso de permisos o cambio de resolución: se espera y se sigue.
                    if (capture != IntPtr.Zero) NativeCore.CaptureDestroy(capture);
                    if (lostFor++ > 0) await Task.Delay(250, ct);
                    if (lostFor == 20) FileLog.Warn("Llevo un rato sin imagen de la pantalla");
                    capture = NativeCore.CaptureCreate(_currentMonitor);
                    _monitorCount = Math.Max(1, NativeCore.CaptureMonitorCount());
                    full = true;
                    continue;
                }
                lostFor = 0;

                // Con la pantalla quieta tras bajar la calidad, se repasa entera a la calidad pedida.
                bool refine = degraded && _flow.InFlight == 0 && System.Diagnostics.Stopwatch.GetElapsedTime(lastSent) > TimeSpan.FromMilliseconds(400);
                if (r == 0 && !refine && !full) continue;

                IntPtr image;
                int width, height, count;
                if (r == 1)
                {
                    bool half = frame.Width >= HalfSizeFrom && requested < FullSizeQuality;
                    try
                    {
                        count = NativeCore.DifferProcess(differ, frame.Data, frame.Width, frame.Height, frame.Stride,
                            half ? 1 : 0, full || refine ? 1 : 0, rects, MaxRects, out image, out width, out height);
                    }
                    finally { NativeCore.CaptureReleaseFrame(capture); }
                    _last = (image, width, height);
                }
                else if (_last.Image != IntPtr.Zero)
                {
                    (image, width, height) = _last;       // nada nuevo que capturar: la última imagen
                    rects[0] = new NativeCore.Rect { Width = width, Height = height };
                    count = 1;
                }
                else continue;
                if (count < 0) throw new InvalidOperationException("No se pudo procesar la imagen de la pantalla.");
                if (count == 0) continue;                  // solo se movió el ratón

                bool whole = count == 1 && rects[0].Width == width && rects[0].Height == height;
                if (announced != (width, height))
                {
                    if (!whole) { full = true; continue; }
                    await channel.SendVideoConfigAsync(new VideoConfig(width, height), ct);
                    await channel.SendMonitorInfoAsync(_monitorCount, _currentMonitor, ct);
                    announced = (width, height);
                }

                int quality = refine ? requested : _flow.Quality(requested);
                NativeCore.EncoderSetQuality(encoder, quality);
                int sequence = _flow.Sending();
                for (int i = 0; i < count; i++)
                {
                    var z = rects[i];
                    if (Encode(encoder, image + (nint)(((long)z.Y * width + z.X) * 4), z.Width, z.Height, width * 4) is not { } jpeg)
                        throw new InvalidOperationException("No se pudo comprimir la imagen de la pantalla.");
                    if (whole) await channel.SendVideoFrameAsync(new VideoFrame(true, (long)frame.TimestampQpc, jpeg), ct);
                    else await channel.SendVideoPatchAsync(new VideoPatch(z.X, z.Y, z.Width, z.Height, jpeg), ct);
                }
                await channel.SendFrameEndAsync(sequence, ct);

                full = false;
                degraded = whole ? quality < requested : degraded || quality < requested;
                lastSent = System.Diagnostics.Stopwatch.GetTimestamp();
                var rest = frameTime - System.Diagnostics.Stopwatch.GetElapsedTime(started);
                if (rest > TimeSpan.Zero) await Task.Delay(rest, ct);
            }
        }
        finally
        {
            NativeCore.EndPreciseTimer(1);
            if (encoder != IntPtr.Zero) NativeCore.EncoderDestroy(encoder);
            if (differ != IntPtr.Zero) NativeCore.DifferDestroy(differ);
            if (capture != IntPtr.Zero) NativeCore.CaptureDestroy(capture);
        }
    }

    private (IntPtr Image, int Width, int Height) _last;

    private static byte[]? Encode(IntPtr encoder, IntPtr bgra, int width, int height, int stride)
    {
        if (NativeCore.EncoderEncode(encoder, bgra, width, height, stride, out var data, out var length) != 1 || length <= 0) return null;
        var jpeg = new byte[length];
        Marshal.Copy(data, jpeg, 0, length);
        return jpeg;
    }

    private int _clicks;

    // Tras un clic se le dice al controlador si ha caído en una casilla de texto: el móvil saca el teclado.
    // Se mira dos veces porque algunos programas tardan en mover el foco.
    private async Task ReportTextFocusAsync(SessionChannel channel, CancellationToken ct)
    {
        int click = Interlocked.Increment(ref _clicks);
        try
        {
            bool editable = false;
            foreach (int wait in (int[])[200, 400])
            {
                await Task.Delay(wait, ct);
                if (click != Volatile.Read(ref _clicks)) return;   // ha habido otro clic: contesta ese
                editable = await Task.Run(NativeCore.TextFocus, ct) == 1;
                if (editable) break;
            }
            if (click == Volatile.Read(ref _clicks)) await channel.SendTextFocusAsync(editable, ct);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
        catch (Exception ex) { FileLog.Warn("No se pudo saber si el clic cayó en una casilla de texto", ex); }
    }

    private readonly HashSet<int> _modifiers = [];

    /// <summary>¿Es Ctrl+Alt+Supr (o Fin, que no captura el equipo desde el que se controla)?</summary>
    internal bool IsSecureAttention(InputMessage m)
    {
        if (m.Kind != (int)NativeCore.InputKind.Key) return false;
        if (m.Code is 0x11 or 0x12 or >= 0xA2 and <= 0xA5)   // Control y Alt, genéricas o de un lado
        {
            if (m.Down != 0) _modifiers.Add(m.Code); else _modifiers.Remove(m.Code);
            return false;
        }
        return m is { Down: 1, Code: 0x2E or 0x23 }
            && _modifiers.Any(k => k is 0x11 or 0xA2 or 0xA3) && _modifiers.Any(k => k is 0x12 or 0xA4 or 0xA5);
    }

    private async Task ReceiveLoopAsync(SessionChannel channel, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var msg = await channel.ReadAsync(ct);
            if (msg is null) break;
            var (type, payload) = msg.Value;

            switch (type)
            {
                case SessionMessageType.Input:
                    var m = SessionChannel.ParseInput(payload);
                    var ev = new NativeCore.InputEvent
                    {
                        Kind = m.Kind, X = m.X, Y = m.Y, Code = m.Code, Down = m.Down, Wheel = m.Wheel,
                    };
                    if (Unattended && IsSecureAttention(m)) { WindowsApp.SecureAttention.Request(); break; }
                    NativeCore.InputInject(ref ev);
                    if (m is { Kind: (int)NativeCore.InputKind.MouseButton, Code: 0, Down: 0 }) _ = ReportTextFocusAsync(channel, ct);
                    break;

                case SessionMessageType.ClipboardText:
                    ClipboardReceived?.Invoke(SessionChannel.ParseClipboardText(payload));
                    break;

                case SessionMessageType.FileOffer:
                    var (oid, name, len) = SessionChannel.ParseFileOffer(payload);
                    _files!.OnOffer(oid, name, len);
                    break;

                case SessionMessageType.FileChunk:
                    var (cid, data) = SessionChannel.ParseFileChunk(payload);
                    _files!.OnChunk(cid, data);
                    break;

                case SessionMessageType.FileEnd:
                    _files!.OnEnd(SessionChannel.ParseFileEnd(payload));
                    break;

                case SessionMessageType.FileResult:
                    var (rid, ok) = SessionChannel.ParseFileResult(payload);
                    _files!.OnResult(rid, ok);
                    break;

                case SessionMessageType.FrameAck:
                    _flow.Acknowledged(SessionChannel.ParseSequence(payload));
                    break;

                case SessionMessageType.Ping:
                    await channel.SendPongAsync(payload, ct);
                    break;

                case SessionMessageType.Pong:
                    _files!.OnPong(SessionChannel.ParsePong(payload));
                    break;

                case SessionMessageType.SelectMonitor:
                    Volatile.Write(ref _requestedMonitor, SessionChannel.ParseSelectMonitor(payload));
                    break;

                case SessionMessageType.SetQuality:
                    var (q, gray) = SessionChannel.ParseSetQuality(payload);
                    q = Math.Clamp(q, 1, 100);
                    Volatile.Write(ref _qualityPacked, (q & 0xFFFF) | (gray ? 0x10000 : 0));
                    break;
            }
        }
    }
}
