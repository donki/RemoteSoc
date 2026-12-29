using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Extensions.Hosting.WindowsServices;
using RemoteSoc.Protocol;

namespace RemoteSocServer;

/// <summary>
/// Recibe versiones nuevas ya firmadas (<see cref="PackageSignature"/>). Las de los clientes las deja en
/// <c>updates/</c>, de donde las bajan ellos; la del propio servidor la prueba, la pone en su sitio y
/// termina el proceso para que Windows arranque el servicio con ella. La configuración no se toca.
/// </summary>
public sealed class PackagePublisher(ILogger<PackagePublisher> log)
{
    public const string ServerPlatform = "server";
    public const string SignatureFile = "signature.txt";
    public const long MaxSize = 512L * 1024 * 1024;

    private readonly SemaphoreSlim _turn = new(1, 1);

    // Lo que cambian las pruebas: carpetas, clave, versión en marcha, si es un servicio y cómo acabar.
    internal string BaseDir { get; init; } = AppContext.BaseDirectory;
    internal string ExePath { get; init; } = Environment.ProcessPath ?? "";
    internal string PublicKey { get; init; } = PackageSignature.PublicKey;
    internal string CurrentVersion { get; init; } = AppVersion.Current;
    internal Func<bool> IsService { get; init; } = WindowsServiceHelpers.IsWindowsService;
    internal Func<string, Task<string?>> AskVersion { get; init; } = RunVersionAsync;
    // Kill y no Exit: con un final ordenado, Windows daría el servicio por parado y no lo levantaría.
    internal Action Restart { get; init; } = () => Process.GetCurrentProcess().Kill();

    public sealed record Result(int Status, string Message, bool Restarting = false);

    public async Task<Result> PublishAsync(string platform, string version, string? signature, Stream content, CancellationToken ct)
    {
        if (platform is not ("windows" or "android" or ServerPlatform)) return new(400, "Plataforma desconocida.");
        if (!Version.TryParse(version, out _)) return new(400, "Versión no válida.");
        if (!await _turn.WaitAsync(0, ct)) return new(409, "Ya se está publicando otro paquete.");
        var dir = Path.Combine(BaseDir, "updates", platform);
        var incoming = Path.Combine(dir, "incoming.tmp");
        try
        {
            if (platform == ServerPlatform)
            {
                if (!IsService()) return new(409, "El servidor no corre como servicio de Windows: nadie lo volvería a arrancar.");
                if (!AppVersion.IsNewer(version, CurrentVersion)) return new(409, $"El servidor ya está en la {CurrentVersion}.");
            }
            Directory.CreateDirectory(dir);
            string sha;
            await using (var file = File.Create(incoming)) await content.CopyToAsync(file, ct);
            await using (var file = File.OpenRead(incoming)) sha = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct));
            if (!PackageSignature.IsValid(platform, version, sha, signature, PublicKey))
            {
                log.LogWarning("Paquete {Platform} v{Version} RECHAZADO: la firma no es buena", platform, version);
                return new(403, "La firma del paquete no es válida.");
            }
            return platform == ServerPlatform ? await InstallAsync(incoming, version) : Host(incoming, dir, platform, version, signature!);
        }
        finally
        {
            try { File.Delete(incoming); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            _turn.Release();
        }
    }

    private Result Host(string incoming, string dir, string platform, string version, string signature)
    {
        var target = Path.Combine(dir, platform == "android" ? "RemoteSoc.apk" : "RemoteSocClient.zip");
        // La versión y la firma, primero: es la fecha del paquete la que hace que se vuelvan a leer.
        File.WriteAllText(Path.Combine(dir, SignatureFile), signature);
        File.WriteAllText(Path.Combine(dir, "version.txt"), version);
        File.Move(incoming, target, overwrite: true);
        log.LogInformation("Publicado el paquete {Platform} v{Version}", platform, version);
        return new(200, $"Publicada la {version} para {platform}.");
    }

    private async Task<Result> InstallAsync(string incoming, string version)
    {
        var folder = Path.GetDirectoryName(ExePath)!;
        var next = Path.Combine(folder, "RemoteSocServer.new.exe");
        var old = Path.Combine(folder, "RemoteSocServer.old.exe");
        File.Move(incoming, next, overwrite: true);
        // Antes de cambiar nada, el programa nuevo tiene que arrancar en este PC y decir su versión.
        var said = await AskVersion(next);
        if (said != version)
        {
            File.Delete(next);
            log.LogError("El servidor nuevo no arranca o no es la {Version} (dice '{Said}'): se queda el actual", version, said);
            return new(422, "El programa recibido no arranca en este equipo o no es de esa versión. Sigue el actual.");
        }
        File.Delete(old);
        File.Move(ExePath, old);   // un ejecutable en marcha no se puede sustituir, pero sí cambiar de nombre
        try { File.Move(next, ExePath); }
        catch { File.Move(old, ExePath); throw; }
        log.LogWarning("Servidor actualizado de la {Old} a la {New}; se reinicia el servicio", CurrentVersion, version);
        return new(200, $"Servidor actualizado a la {version}; se reinicia en unos segundos.", Restarting: true);
    }

    /// <summary>Termina el proceso cuando la respuesta ya ha salido.</summary>
    public void RestartSoon() => _ = Task.Run(async () => { await Task.Delay(TimeSpan.FromSeconds(1)); Restart(); });

    private static async Task<string?> RunVersionAsync(string exe)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, "--version") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!;
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            try
            {
                var text = await p.StandardOutput.ReadToEndAsync(limit.Token);
                await p.WaitForExitAsync(limit.Token);
                return p.ExitCode == 0 ? text.Trim() : null;
            }
            catch (OperationCanceledException) { p.Kill(entireProcessTree: true); return null; }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return null; }
    }
}
