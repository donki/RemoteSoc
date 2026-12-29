using System.Security.Cryptography;
using RemoteSoc.Protocol;

namespace RemoteSocServer;

/// <summary>
/// Distribución y señalización de actualizaciones del cliente. El servidor hospeda en
/// <c>updates/&lt;plataforma&gt;/</c> el artefacto del cliente (zip de Windows o APK de Android) y un
/// <c>version.txt</c> con su versión. Al consultar, compara con la versión del cliente y, para no
/// saturarse, solo autoriza la descarga si hay una RANURA libre (rollout escalonado): así nunca
/// se actualizan todos a la vez. El hash SHA-256 permite al cliente verificar la descarga.
/// </summary>
public sealed class UpdateService
{
    private sealed record Artifact(string Version, string Path, string FileName, long Size, string Sha256, string Signature, DateTime Stamp);

    private readonly string _dir;
    private readonly SemaphoreSlim _slots;
    private readonly object _lock = new();
    private readonly Dictionary<string, Artifact> _cache = new();
    private readonly ILogger<UpdateService> _log;

    public bool Enabled { get; }
    public int MaxConcurrent { get; }
    public int AvailableSlots => _slots.CurrentCount;
    public int RetryAfterSeconds { get; }

    public UpdateService(IConfiguration config, ILogger<UpdateService> log)
        : this(config, log, Path.Combine(AppContext.BaseDirectory, "updates")) { }

    /// <summary>Con la carpeta de artefactos explícita (la usan las pruebas).</summary>
    internal UpdateService(IConfiguration config, ILogger<UpdateService> log, string dir)
    {
        _log = log;
        Enabled = config.GetValue("Update:Enabled", true);
        MaxConcurrent = Math.Max(1, config.GetValue("Update:MaxConcurrentDownloads", 3));
        RetryAfterSeconds = Math.Max(5, config.GetValue("Update:RetryAfterSeconds", 30));
        _slots = new SemaphoreSlim(MaxConcurrent, MaxConcurrent);
        _dir = dir;
    }

    // Solo hay dos plataformas: cualquier otro valor (mayúsculas, rutas, basura) cuenta como Windows,
    // para que el nombre que manda el cliente nunca forme parte de una ruta del disco.
    private static string Normalize(string? platform) =>
        string.Equals(platform, "android", StringComparison.OrdinalIgnoreCase) ? "android" : "windows";

    private static string FileFor(string platform) =>
        platform.Equals("android", StringComparison.OrdinalIgnoreCase) ? "RemoteSoc.apk" : "RemoteSocClient.zip";

    /// <summary>Construye el manifiesto para una plataforma y versión de cliente dadas.</summary>
    public UpdateManifest Check(string platform, string clientVersion)
    {
        platform = Normalize(platform);
        var art = GetArtifact(platform);
        if (art is null)
            return new UpdateManifest(platform, clientVersion, false, false, 0, "", FileFor(platform), RetryAfterSeconds);

        bool newer = AppVersion.IsNewer(art.Version, clientVersion);
        bool allowed = newer && _slots.CurrentCount > 0;
        return new UpdateManifest(platform, art.Version, newer, allowed, art.Size, art.Sha256,
            art.FileName, RetryAfterSeconds, art.Signature);
    }

    /// <summary>Ruta y nombre del artefacto a descargar, o null si no existe.</summary>
    public (string Path, string FileName)? GetFile(string platform)
    {
        var art = GetArtifact(Normalize(platform));
        return art is null ? null : (art.Path, art.FileName);
    }

    /// <summary>Intenta tomar una ranura de descarga (rollout). False si no hay libres.</summary>
    public bool TryBeginDownload() => _slots.Wait(0);

    /// <summary>Libera la ranura al terminar (o abortar) la descarga.</summary>
    public void EndDownload() => _slots.Release();

    // Localiza el artefacto y cachea su hash; recalcula si el fichero cambió (fecha/tamaño).
    private Artifact? GetArtifact(string platform)
    {
        var file = Path.Combine(_dir, platform, FileFor(platform));
        if (!File.Exists(file)) return null;

        var fi = new FileInfo(file);
        lock (_lock)
        {
            if (_cache.TryGetValue(platform, out var cached) &&
                cached.Stamp == fi.LastWriteTimeUtc && cached.Size == fi.Length)
                return cached;

            var verFile = Path.Combine(_dir, platform, "version.txt");
            var version = File.Exists(verFile) ? File.ReadAllText(verFile).Trim() : AppVersion.Current;
            string sha = ComputeSha256(file);
            var sigFile = Path.Combine(_dir, platform, PackagePublisher.SignatureFile);
            var signature = File.Exists(sigFile) ? File.ReadAllText(sigFile).Trim() : "";
            var art = new Artifact(version, file, FileFor(platform), fi.Length, sha, signature, fi.LastWriteTimeUtc);
            _cache[platform] = art;
            _log.LogInformation("Artefacto de actualización {Platform} v{Version} ({Size} bytes, sha256 {Sha8}…)",
                platform, version, fi.Length, sha.Length >= 8 ? sha[..8] : sha);
            return art;
        }
    }

    private static string ComputeSha256(string path)
    {
        using var s = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(s));
    }
}
