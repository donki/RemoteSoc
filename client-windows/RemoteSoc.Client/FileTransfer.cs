using System.Collections.Concurrent;
using RemoteSoc.Protocol;

namespace RemoteSoc.Client;

/// <summary>
/// Transferencia de ficheros sobre el canal de sesión. Envía un fichero troceado
/// (offer → chunks → end) y, en recepción, ensambla los trozos en una carpeta de descargas.
/// Lo usan por igual el agente y el controlador (transferencia en ambos sentidos).
/// </summary>
public sealed class FileTransfer : IDisposable
{
    private readonly SessionChannel _channel;
    private readonly string _downloadDir;
    private int _nextId;
    private readonly ConcurrentDictionary<int, FileStream> _incoming = new();
    private readonly ConcurrentDictionary<int, (string Path, long Length)> _incomingPaths = new();
    private readonly ConcurrentDictionary<int, TaskCompletionSource<bool>> _unconfirmed = new();

    // Ritmo del envío: cada Step bytes se manda una marca y no se dejan más de MaxMarks sin contestar.
    // Sin esto, el fichero llena la línea y el teclado, el ratón y la imagen esperan detrás.
    private const int Step = 128 * 1024, MaxMarks = 3;
    private readonly ConcurrentDictionary<long, TaskCompletionSource> _marks = new();
    private long _nextMark;

    /// <summary>Se dispara con la ruta completa cuando se recibe un fichero entero.</summary>
    public event Action<string>? FileReceived;

    public FileTransfer(SessionChannel channel, string? downloadDir = null)
    {
        _channel = channel;
        _downloadDir = downloadDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "RemoteSoc");
        Directory.CreateDirectory(_downloadDir);
    }

    /// <summary>Un fichero que no llegó entero (se borra lo recibido).</summary>
    public event Action<string>? FileFailed;

    /// <summary>Envía el fichero y espera a que el otro lado confirme que lo tiene entero; si no lo
    /// confirma (se cortó, no cabe en su disco…), lanza <see cref="IOException"/>.</summary>
    /// <param name="progress">Bytes enviados y total, según avanza.</param>
    public async Task SendFileAsync(string path, CancellationToken ct = default, Action<long, long>? progress = null)
    {
        var info = new FileInfo(path);
        int id = Interlocked.Increment(ref _nextId);
        var confirmed = _unconfirmed[id] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await _channel.SendFileOfferAsync(id, info.Name, info.Length, ct);

        var buf = new byte[64 * 1024];
        await using var fs = File.OpenRead(path);
        int r;
        long sent = 0, unmarked = 0;
        var waiting = new Queue<Task>();
        while ((r = await fs.ReadAsync(buf, ct)) > 0)
        {
            await _channel.SendFileChunkAsync(id, buf, r, ct);
            progress?.Invoke(sent += r, info.Length);
            if ((unmarked += r) < Step) continue;
            unmarked = 0;
            waiting.Enqueue(await MarkAsync(ct));
            if (waiting.Count >= MaxMarks) await waiting.Dequeue().WaitAsync(ct);
        }

        await _channel.SendFileEndAsync(id, ct);
        if (!await confirmed.Task.WaitAsync(ct)) throw new IOException($"El otro equipo no ha podido guardar {info.Name}.");
    }

    // Enrutado desde el bucle de lectura de la sesión.

    public void OnOffer(int id, string name, long length)
    {
        if (_incoming.TryRemove(id, out var previous)) previous.Dispose(); // oferta repetida con el mismo id
        _incomingPaths.TryRemove(id, out _);
        // Si no se puede crear, se rechaza este fichero al llegar su final (OnEnd), no se corta la sesión.
        if (CreateUnique(Path.Combine(_downloadDir, SafeFileName(name))) is not { } file) return;
        _incoming[id] = file;
        _incomingPaths[id] = (file.Name, length);
    }

    public void OnChunk(int id, byte[] data)
    {
        if (!_incoming.TryGetValue(id, out var fs)) return;
        try { fs.Write(data, 0, data.Length); }
        catch (IOException)   // disco lleno: se descarta este fichero, no la sesión
        {
            _incoming.TryRemove(id, out _);
            try { fs.Dispose(); } catch (IOException) { }
            if (_incomingPaths.TryRemove(id, out var file)) Discard(file.Path);
        }
    }

    public void OnEnd(int id)
    {
        if (!_incoming.TryRemove(id, out var fs)) { Confirm(id, false); return; }
        var received = fs.Length;
        fs.Dispose();
        if (!_incomingPaths.TryRemove(id, out var file)) return;
        bool ok = received == file.Length;
        Confirm(id, ok);
        if (ok) FileReceived?.Invoke(file.Path);
        else Discard(file.Path);
    }

    private async Task<Task> MarkAsync(CancellationToken ct)
    {
        long mark = Interlocked.Decrement(ref _nextMark);   // negativas: las positivas miden la respuesta
        var passed = _marks[mark] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await _channel.SendPingAsync(mark, ct);
        return passed.Task;
    }

    /// <summary>Llegó una respuesta a una marca; false si no era de un fichero.</summary>
    public bool OnPong(long stamp)
    {
        if (stamp >= 0) return false;
        if (_marks.TryRemove(stamp, out var passed)) passed.TrySetResult();
        return true;
    }

    /// <summary>El otro lado dice cómo le llegó un fichero nuestro.</summary>
    public void OnResult(int id, bool ok)
    {
        if (_unconfirmed.TryRemove(id, out var waiting)) waiting.TrySetResult(ok);
    }

    private async void Confirm(int id, bool ok)
    {
        try { await _channel.SendFileResultAsync(id, ok); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { /* la sesión se está cerrando */ }
    }

    /// <summary>Se acabó la sesión: lo que quedó a medias se borra, no se deja un fichero cortado.</summary>
    public void Dispose()
    {
        foreach (var id in _unconfirmed.Keys) OnResult(id, false);
        foreach (var mark in _marks.Keys) OnPong(mark);
        foreach (var id in _incoming.Keys)
        {
            if (_incoming.TryRemove(id, out var fs)) fs.Dispose();
            if (_incomingPaths.TryRemove(id, out var file)) Discard(file.Path);
        }
    }

    private void Discard(string path)
    {
        try { File.Delete(path); } catch (IOException) { }
        FileFailed?.Invoke(path);
    }

    /// <summary>
    /// Nombre de fichero seguro para la carpeta de descargas a partir del que manda el otro extremo:
    /// sin carpetas, sin caracteres no válidos (tampoco «:», que en Windows abriría un flujo alternativo
    /// de otro fichero) y nunca vacío, «.» ni «..» (que apuntarían a la carpeta o a su padre).
    /// </summary>
    internal static string SafeFileName(string? name)
    {
        var n = (name ?? "").Replace('\\', '/');
        n = n[(n.LastIndexOf('/') + 1)..];
        var invalid = Path.GetInvalidFileNameChars();
        var chars = n.Select(c => c == ':' || char.IsControl(c) || Array.IndexOf(invalid, c) >= 0 ? '_' : c).ToArray();
        n = new string(chars).Trim().TrimEnd('.', ' ');
        return n.Length == 0 ? "archivo" : n;
    }

    /// <summary>Crea el fichero con el primer nombre libre; null si la carpeta no deja escribir. Se crea con
    /// CreateNew, y no mirando antes si existe: otra sesión puede estar recibiendo el mismo nombre a la vez.</summary>
    private static FileStream? CreateUnique(string path)
    {
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (int i = 0; ; i++)
        {
            var candidate = i == 0 ? path : Path.Combine(dir, $"{name} ({i}){ext}");
            try { return new FileStream(candidate, FileMode.CreateNew, FileAccess.Write); }
            catch (IOException) when (File.Exists(candidate)) { /* ocupado: el siguiente */ }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }
    }
}
