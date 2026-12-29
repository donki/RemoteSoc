// =====================================================================================
//  RemoteSoc — Suite de tests: LoggingAndCertTests
// -------------------------------------------------------------------------------------
//  QUÉ SE PRUEBA (en carpetas temporales)
//    · RollingFileWriter: escritura, rotación por tamaño, archivado al arrancar (fichero de
//      otro día o lleno), purga por edad, límite mínimo, uso tras Dispose y concurrencia.
//    · RollingFileLoggerProvider (servidor): formato, niveles y excepciones.
//    · FileLog (cliente): inicialización idempotente y niveles.
//    · SelfSignedCert: creación, recarga, PFX corrupto y disco no escribible.
// =====================================================================================

using Microsoft.Extensions.Logging;
using RemoteSoc.Client;
using RemoteSoc.Protocol;
using RemoteSocServer;

namespace RemoteSoc.Tests;

public sealed class RollingFileWriterTests
{
    private static string ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return new StreamReader(fs).ReadToEnd();
    }

    private static string[] Archived(TempDir d, string stem = "app") =>
        Directory.GetFiles(d.Path, $"{stem}-*.log");

    [Fact]
    public void Writes_lines_and_creates_the_directory()
    {
        using var d = new TempDir();
        var path = Path.Combine(d.Path, "sub", "app.log");
        using (var w = new RollingFileWriter(path, 1024 * 1024, TimeSpan.FromDays(7)))
        {
            w.Write("uno");
            w.Write("dos");
        }
        Assert.Equal(["uno", "dos"], File.ReadAllLines(path));
    }

    [Fact]
    public void Rotates_by_size_with_a_64KB_floor()
    {
        using var d = new TempDir();
        var path = d.File("app.log");
        var line = new string('x', 1000);
        using (var w = new RollingFileWriter(path, maxBytes: 10, TimeSpan.FromDays(7))) // se sube a 64 KB
        {
            for (int i = 0; i < 100; i++) w.Write(line); // ~100 KB
        }

        var archived = Archived(d);
        Assert.NotEmpty(archived);
        Assert.All(archived, f => Assert.True(new FileInfo(f).Length <= 64 * 1024));
        Assert.True(new FileInfo(path).Length <= 64 * 1024);
        Assert.True(new FileInfo(path).Length > 0);
        int total = archived.Sum(f => File.ReadAllLines(f).Length) + File.ReadAllLines(path).Length;
        Assert.Equal(100, total); // no se pierde ninguna línea al rotar
    }

    [Fact]
    public void A_single_line_bigger_than_the_limit_is_still_written()
    {
        using var d = new TempDir();
        var path = d.File("app.log");
        using (var w = new RollingFileWriter(path, 64 * 1024, TimeSpan.FromDays(7)))
            w.Write(new string('y', 100_000));
        Assert.Empty(Archived(d)); // fichero vacío: no se rota antes de la primera línea
        Assert.True(new FileInfo(path).Length > 100_000);
    }

    [Fact]
    public void Rotations_within_the_same_millisecond_keep_every_archive()
    {
        using var d = new TempDir();
        var path = d.File("app.log");
        var line = new string('w', 70 * 1024); // cada línea llena el fichero: rota en cada escritura
        using (var w = new RollingFileWriter(path, 64 * 1024, TimeSpan.FromDays(7)))
            for (int i = 0; i < 6; i++) w.Write(line);

        Assert.Equal(5, Archived(d).Length);
        int total = Archived(d).Append(path).Sum(f => File.ReadAllLines(f).Length);
        Assert.Equal(6, total);
    }

    [Fact]
    public void Archives_a_file_from_a_previous_day_on_startup()
    {
        using var d = new TempDir();
        var path = d.File("app.log");
        File.WriteAllText(path, "ayer\n");
        File.SetLastWriteTime(path, DateTime.Now.AddDays(-1));

        using (var w = new RollingFileWriter(path, 1024 * 1024, TimeSpan.FromDays(7)))
            w.Write("hoy");

        Assert.Equal(["hoy"], File.ReadAllLines(path));
        var arch = Assert.Single(Archived(d));
        Assert.Equal("ayer\n", File.ReadAllText(arch));
    }

    [Fact]
    public void Archives_a_full_file_on_startup_and_keeps_an_empty_one()
    {
        using var d = new TempDir();
        var path = d.File("app.log");
        File.WriteAllBytes(path, new byte[70 * 1024]);
        using (new RollingFileWriter(path, 64 * 1024, TimeSpan.FromDays(7))) { }
        Assert.Single(Archived(d));
        Assert.Equal(0, new FileInfo(path).Length);

        // Un fichero de hoy y con sitio se sigue usando (se anexa).
        using var d2 = new TempDir();
        var p2 = d2.File("app.log");
        File.WriteAllText(p2, "antes" + Environment.NewLine);
        using (var w = new RollingFileWriter(p2, 64 * 1024, TimeSpan.FromDays(7))) w.Write("después");
        Assert.Equal(["antes", "después"], File.ReadAllLines(p2));
        Assert.Empty(Archived(d2));
    }

    [Fact]
    public void Purges_only_old_archives_of_its_own_stem()
    {
        using var d = new TempDir();
        var old = d.File("app-20260101-000000-000.log");
        var recent = d.File("app-20260928-000000-000.log");
        var other = d.File("otro-20260101-000000-000.log");
        foreach (var f in new[] { old, recent, other }) File.WriteAllText(f, "x");
        File.SetLastWriteTime(old, DateTime.Now.AddDays(-10));
        File.SetLastWriteTime(other, DateTime.Now.AddDays(-10));
        File.SetLastWriteTime(recent, DateTime.Now.AddDays(-2));

        using (new RollingFileWriter(d.File("app.log"), 1024 * 1024, TimeSpan.FromDays(7))) { }

        Assert.False(File.Exists(old));
        Assert.True(File.Exists(recent));
        Assert.True(File.Exists(other));
    }

    [Fact]
    public void Write_after_dispose_is_ignored()
    {
        using var d = new TempDir();
        var path = d.File("app.log");
        var w = new RollingFileWriter(path, 1024 * 1024, TimeSpan.FromDays(7));
        w.Write("a");
        w.Dispose();
        w.Write("b");
        w.Dispose();
        Assert.Equal(["a"], File.ReadAllLines(path));
    }

    [Fact]
    public async Task Concurrent_writers_lose_no_lines()
    {
        using var d = new TempDir();
        var path = d.File("app.log");
        using (var w = new RollingFileWriter(path, 64 * 1024, TimeSpan.FromDays(7)))
        {
            await Task.WhenAll(Enumerable.Range(0, 8).Select(t => Task.Run(() =>
            {
                for (int i = 0; i < 500; i++) w.Write($"hilo {t} línea {i} {new string('z', 40)}");
            })));
        }
        var all = Archived(d).Append(path).SelectMany(File.ReadAllLines).ToList();
        Assert.Equal(4000, all.Count);
        Assert.All(all, l => Assert.StartsWith("hilo ", l)); // ninguna línea mezclada
    }

    [Fact]
    public void Server_logger_formats_levels_and_exceptions()
    {
        using var d = new TempDir();
        var path = d.File("srv.log");
        using (var provider = new RollingFileLoggerProvider(path, 1024 * 1024, TimeSpan.FromDays(7), LogLevel.Information))
        {
            var log = provider.CreateLogger("Cat");
            Assert.False(log.IsEnabled(LogLevel.Debug));
            Assert.True(log.IsEnabled(LogLevel.Information));
            Assert.False(log.IsEnabled(LogLevel.None));
            Assert.Null(log.BeginScope("x"));

            log.LogDebug("no sale");
            log.LogInformation("info {N}", 1);
            log.LogWarning("aviso");
            log.LogError(new InvalidOperationException("boom"), "error");
            log.LogCritical("crítico");
            log.Log(LogLevel.None, "nada");
        }
        var text = ReadShared(path);
        Assert.DoesNotContain("no sale", text);
        Assert.Contains("[INF] Cat: info 1", text);
        Assert.Contains("[WRN] Cat: aviso", text);
        Assert.Contains("[ERR] Cat: error", text);
        Assert.Contains("InvalidOperationException: boom", text);
        Assert.Contains("[CRT] Cat: crítico", text);
        Assert.DoesNotContain("nada", text);

        using var d2 = new TempDir();
        using (var p2 = new RollingFileLoggerProvider(d2.File("t.log"), 1024 * 1024, TimeSpan.FromDays(7), LogLevel.Trace))
        {
            var l = p2.CreateLogger("C");
            l.LogTrace("t"); l.LogDebug("d");
        }
        var t2 = ReadShared(d2.File("t.log"));
        Assert.Contains("[TRC] C: t", t2);
        Assert.Contains("[DBG] C: d", t2);
    }
}

[Collection(FileLogCollection.Name)]
public sealed class FileLogTests
{
    [Fact]
    public void Init_is_idempotent_and_writes_every_level()
    {
        FileLog.Dispose();
        FileLog.Info("antes de iniciar: se descarta");
        using var d = new TempDir();
        using var d2 = new TempDir();
        try
        {
            FileLog.Init(d.Path);
            FileLog.Init(d2.Path); // ya iniciado: no cambia de carpeta
            FileLog.Info("hola");
            FileLog.Warn("cuidado");
            FileLog.Warn("con traza", new Exception("detalle"));
            FileLog.Error("mal", new InvalidOperationException("roto"));
        }
        finally { FileLog.Dispose(); }

        var text = File.ReadAllText(d.File("RemoteSocClient.log"));
        Assert.Contains("[INF] hola", text);
        Assert.Contains("[WRN] cuidado", text);
        Assert.Contains("detalle", text);
        Assert.Contains("[ERR] mal", text);
        Assert.Contains("roto", text);
        Assert.DoesNotContain("antes de iniciar", text);
        Assert.False(File.Exists(d2.File("RemoteSocClient.log")));
    }

    [Fact]
    public void Init_on_an_invalid_folder_leaves_logging_off()
    {
        FileLog.Dispose();
        using var d = new TempDir();
        var file = d.File("soy-un-fichero");
        File.WriteAllText(file, "");
        FileLog.Init(file); // no se puede crear una carpeta encima de un fichero
        FileLog.Info("no revienta");
        FileLog.Dispose();
    }
}

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class FileLogCollection { public const string Name = "FileLog estático"; }

public sealed class SelfSignedCertTests
{
    [Fact]
    public void Creates_a_server_certificate_with_private_key_and_persists_it()
    {
        using var d = new TempDir();
        var pfx = d.File("c.pfx");
        using var c1 = SelfSignedCert.LoadOrCreate(pfx, "RemoteSoc Test");

        Assert.True(c1.HasPrivateKey);
        Assert.Equal("CN=RemoteSoc Test", c1.Subject);
        Assert.True(c1.NotAfter > DateTime.Now.AddYears(19));
        Assert.True(c1.NotBefore < DateTime.Now);
        var eku = c1.Extensions.OfType<System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension>().Single();
        Assert.Contains(eku.EnhancedKeyUsages.Cast<System.Security.Cryptography.Oid>(), o => o.Value == "1.3.6.1.5.5.7.3.1");
        Assert.True(File.Exists(pfx));

        using var c2 = SelfSignedCert.LoadOrCreate(pfx, "Otro nombre");
        Assert.Equal(c1.Thumbprint, c2.Thumbprint); // se recarga, no se regenera
        Assert.True(c2.HasPrivateKey);
    }

    [Fact]
    public void Regenerates_when_the_pfx_is_corrupt()
    {
        using var d = new TempDir();
        var pfx = d.File("c.pfx");
        File.WriteAllBytes(pfx, [1, 2, 3]);
        using var c = SelfSignedCert.LoadOrCreate(pfx, "Nuevo");
        Assert.Equal("CN=Nuevo", c.Subject);
        Assert.True(new FileInfo(pfx).Length > 3);
    }

    [Fact]
    public void Works_in_memory_when_the_disk_is_not_writable()
    {
        using var d = new TempDir();
        var pfx = Path.Combine(d.Path, "no", "existe", "c.pfx");
        using var c = SelfSignedCert.LoadOrCreate(pfx, "Memoria");
        Assert.True(c.HasPrivateKey);
        Assert.False(File.Exists(pfx));
    }
}
