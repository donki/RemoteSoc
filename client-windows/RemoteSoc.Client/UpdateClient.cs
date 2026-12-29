using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using RemoteSoc.Protocol;

namespace RemoteSoc.Client;

/// <summary>Un paquete de una release: nombre del fichero, tamaño, SHA-256 y firma (<see cref="PackageSignature"/>).</summary>
public sealed record ReleasePackage(string File, long Size, string Sha256, string Signature);

/// <summary>El <c>update.json</c> que acompaña a cada release de GitHub.</summary>
public sealed record ReleaseManifest(string Version, ReleasePackage? Windows = null, ReleasePackage? Android = null);

/// <summary>
/// Autoactualización, igual en Windows y en Android: se mira primero en el servidor propio, que reparte
/// las descargas para no saturarse, y si no tiene nada nuevo, en la última release de GitHub. Venga de
/// donde venga, un paquete solo vale si es más nuevo que este programa y lleva la firma de publicación;
/// ni el servidor ni GitHub pueden colar otro. Instalarlo es cosa de cada plataforma.
/// </summary>
public sealed class UpdateClient(RemoteSocApiClient api, string platform, HttpClient? releases = null)
{
    public const string ReleasesUrl = "https://github.com/donki/RemoteSoc/releases/";
    private const long MaxSize = 512L * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Lazy<HttpClient> GitHub = new(() => new HttpClient { Timeout = TimeSpan.FromMinutes(15) });

    /// <summary>Las pruebas firman con otra.</summary>
    internal string PublicKey { get; init; } = PackageSignature.PublicKey;

    public string CurrentVersion => AppVersion.Current;

    /// <summary>Manifiesto del servidor, o null si la función está deshabilitada.</summary>
    public Task<UpdateManifest?> CheckAsync(CancellationToken ct = default) =>
        api.CheckUpdateAsync(platform, AppVersion.Current, ct);

    /// <summary>
    /// Busca una versión nueva y la deja descargada y comprobada en <paramref name="destPath"/>. Devuelve su
    /// versión, o null si no la hay. <paramref name="found"/> avisa cuando empieza a descargar.
    /// </summary>
    public async Task<string?> FetchAsync(string destPath, int seed, Action<string>? found = null, CancellationToken ct = default)
    {
        try
        {
            if (await CheckAsync(ct) is { } m && IsGood(m.LatestVersion, m.Sha256, m.Signature))
            {
                found?.Invoke(m.LatestVersion);
                if (await DownloadWithRolloutAsync(m, destPath, seed, ct: ct)) return m.LatestVersion;
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested) { FileLog.Warn("El servidor no ha podido dar una actualización; se mira en GitHub", ex); }
        return await FetchReleaseAsync(destPath, found, ct);
    }

    private bool IsGood(string version, string sha256, string? signature)
    {
        if (!AppVersion.IsNewer(version, AppVersion.Current)) return false;
        if (PackageSignature.IsValid(platform, version, sha256, signature, PublicKey)) return true;
        FileLog.Warn($"Actualización {version} descartada: no lleva la firma de publicación");
        return false;
    }

    private async Task<string?> FetchReleaseAsync(string destPath, Action<string>? found, CancellationToken ct)
    {
        var http = releases ?? GitHub.Value;
        using var info = await http.GetAsync(ReleasesUrl + "latest/download/update.json", ct);
        if (info.StatusCode == System.Net.HttpStatusCode.NotFound) return null;   // una release sin paquetes de actualización
        info.EnsureSuccessStatusCode();
        if (await info.Content.ReadFromJsonAsync<ReleaseManifest>(Json, ct) is not { Version: { } version } m) return null;
        if ((platform == "android" ? m.Android : m.Windows) is not { File: { } file, Sha256: { } sha } p || !IsGood(version, sha, p.Signature)) return null;

        found?.Invoke(version);
        using var resp = await http.GetAsync($"{ReleasesUrl}download/v{version}/{Uri.EscapeDataString(file)}", HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        if (resp.Content.Headers.ContentLength > MaxSize) throw new InvalidDataException("El paquete de la release es demasiado grande.");
        await using (var dst = File.Create(destPath)) await resp.Content.CopyToAsync(dst, ct);
        await CheckDownloadAsync(destPath, sha, ct);
        return version;
    }

    /// <summary>
    /// Descarga a <paramref name="destPath"/> respetando el rollout: si el servidor no da ranura,
    /// espera RetryAfter + jitter (sembrado con <paramref name="seed"/> para repartir en el tiempo)
    /// y reintenta. Devuelve true si se descargó y el SHA-256 coincide.
    /// </summary>
    public async Task<bool> DownloadWithRolloutAsync(UpdateManifest m, string destPath, int seed,
        int maxAttempts = 240, CancellationToken ct = default)
    {
        var rnd = new Random(seed);
        for (int attempt = 0; attempt < maxAttempts && !ct.IsCancellationRequested; attempt++)
        {
            bool got = await api.DownloadUpdateAsync(platform, destPath, ct);
            if (got)
            {
                await CheckDownloadAsync(destPath, m.Sha256, ct);
                return true;
            }
            // 503: sin ranura de rollout. Espera Retry-After + jitter [0, RetryAfter).
            int baseSecs = Math.Max(5, m.RetryAfterSeconds);
            int wait = baseSecs + rnd.Next(0, baseSecs);
            await Task.Delay(TimeSpan.FromSeconds(wait), ct);
        }
        return false;
    }

    private static async Task CheckDownloadAsync(string path, string sha256, CancellationToken ct)
    {
        if (await VerifyAsync(path, sha256, ct)) return;
        try { File.Delete(path); } catch (IOException) { }
        throw new InvalidOperationException("La actualización descargada no supera la verificación SHA-256.");
    }

    /// <summary>Verifica el SHA-256 (hex) de un fichero.</summary>
    public static async Task<bool> VerifyAsync(string path, string expectedSha, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(expectedSha)) return false;
        await using var s = File.OpenRead(path);
        var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(s, ct));
        return string.Equals(hash, expectedSha, StringComparison.OrdinalIgnoreCase);
    }
}
