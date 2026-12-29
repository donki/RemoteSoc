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

    /// <param name="progress">Bytes enviados y total, según avanza.</param>
    public async Task SendFileAsync(string path, CancellationToken ct = default, Action<long, long>? progress = null)
    {
        var info = new FileInfo(path);
        int id = Interlocked.Increment(ref _nextId);
        await _channel.SendFileOfferAsync(id, info.Name, info.Length, ct);

        var buf = new byte[64 * 1024];
        await using var fs = File.OpenRead(path);
        int r;
        long sent = 0;
        while ((r = await fs.ReadAsync(buf, ct)) > 0)
        {
            await _channel.SendFileChunkAsync(id, buf, r, ct);
            progress?.Invoke(sent += r, info.Length);
        }

        await _channel.SendFileEndAsync(id, ct);
    }

    // Enrutado desde el bucle de lectura de la sesión.

    public void OnOffer(int id, string name, long length)
    {
        var dest = Unique(Path.Combine(_downloadDir, SafeFileName(name)));
        if (_incoming.TryRemove(id, out var previous)) previous.Dispose(); // oferta repetida con el mismo id
        _incoming[id] = new FileStream(dest, FileMode.Create, FileAccess.Write);
        _incomingPaths[id] = (dest, length);
    }

    public void OnChunk(int id, byte[] data)
    {
        if (_incoming.TryGetValue(id, out var fs)) fs.Write(data, 0, data.Length);
    }

    public void OnEnd(int id)
    {
        if (!_incoming.TryRemove(id, out var fs)) return;
        var received = fs.Length;
        fs.Dispose();
        if (!_incomingPaths.TryRemove(id, out var file)) return;
        if (received == file.Length) FileReceived?.Invoke(file.Path);
        else Discard(file.Path);
    }

    /// <summary>Se acabó la sesión: lo que quedó a medias se borra, no se deja un fichero cortado.</summary>
    public void Dispose()
    {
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

    private static string Unique(string path)
    {
        if (!File.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (int i = 1; ; i++)
        {
            var candidate = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
    }
}
