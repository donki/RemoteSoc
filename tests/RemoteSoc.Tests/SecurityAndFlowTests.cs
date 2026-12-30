// =====================================================================================
//  RemoteSoc — clave de acceso, freno por IP, caducidad de las sesiones de gestión, huellas de
//  certificado, control de flujo de la imagen, varias direcciones de servidor, zonas de pantalla,
//  textos en dos idiomas y ajustes.
// =====================================================================================

using System.Net;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using RemoteSoc.Client;
using RemoteSoc.Protocol;
using RemoteSoc.WindowsApp;
using RemoteSocServer;

namespace RemoteSoc.Tests;

public sealed class SecurityTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 29, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Sin_la_clave_de_acceso_el_API_no_contesta_y_acaba_frenando()
    {
        using var server = ServerHost.Create(new Dictionary<string, string?> { ["Server:AccessKey"] = "llave" });
        using var http = server.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/")).StatusCode);
        for (var i = 0; i < AttemptLimiter.MaxFailures; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/update/check")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await http.GetAsync("/api/update/check")).StatusCode);

        http.DefaultRequestHeaders.Add(ApiHeaders.AccessKey, "llave");
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/api/update/check")).StatusCode);   // con la clave se sigue
    }

    [Fact]
    public async Task Diez_contraseñas_de_gestion_malas_bloquean_tambien_la_buena()
    {
        using var server = ServerHost.Create();
        using var http = server.CreateClient();
        for (var i = 0; i < AttemptLimiter.MaxFailures; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsJsonAsync("/api/login", new LoginRequest(ServerHost.User, "no"))).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await http.PostAsJsonAsync("/api/login", new LoginRequest(ServerHost.User, ServerHost.Pass))).StatusCode);
    }

    [Fact]
    public void El_freno_se_levanta_con_el_tiempo_o_con_un_acierto()
    {
        var clock = new ManualClock(T0);
        var limiter = new AttemptLimiter(clock);
        for (var i = 0; i < AttemptLimiter.MaxFailures; i++) { Assert.False(limiter.IsBlocked("1.2.3.4")); limiter.Failed("1.2.3.4"); }
        Assert.True(limiter.IsBlocked("1.2.3.4"));
        Assert.False(limiter.IsBlocked("4.3.2.1"));
        clock.Advance(AttemptLimiter.Window);
        Assert.False(limiter.IsBlocked("1.2.3.4"));
        limiter.Failed("1.2.3.4");
        Assert.False(limiter.IsBlocked("1.2.3.4"));   // empieza a contar de nuevo
        for (var i = 0; i < AttemptLimiter.MaxFailures; i++) limiter.Failed(null);
        Assert.True(limiter.IsBlocked(null));
        limiter.Succeeded(null);
        Assert.False(limiter.IsBlocked(null));
    }

    [Fact]
    public void La_sesion_de_gestion_caduca_sin_uso_y_se_renueva_al_usarla()
    {
        var clock = new ManualClock(T0);
        var sessions = new SessionTable(clock);
        bool Valid(string t) => sessions.UserOf(t, _ => "") is not null;
        var token = sessions.Open("u", "");
        clock.Advance(SessionTable.Idle - TimeSpan.FromMinutes(1));
        Assert.True(Valid(token));
        clock.Advance(SessionTable.Idle - TimeSpan.FromMinutes(1));
        Assert.True(Valid(token));
        clock.Advance(SessionTable.Idle + TimeSpan.FromMinutes(1));
        Assert.False(Valid(token));
        Assert.False(Valid(token));

        // Con fichero, el dispositivo se recuerda: no caduca y sobrevive al reinicio, pero en el fichero no está la sesión.
        using var dir = new TempDir();
        var file = dir.File("devices.json");
        var trusted = new SessionTable(clock, file);
        string? stamp = "s";
        string? Who(SessionTable t, string s) => t.UserOf(s, _ => stamp);
        var phone = trusted.Open("ana", "s", " Mi\nmóvil ", "10.0.0.1");
        var shared = trusted.Open("", "s");
        Assert.DoesNotContain(phone, File.ReadAllText(file));
        clock.Advance(TimeSpan.FromDays(400));
        Assert.Equal("ana", Who(trusted, phone));
        Assert.Null(Who(trusted, shared));   // la cuenta compartida no es un dispositivo
        var restarted = new SessionTable(clock, file);
        Assert.Equal("ana", Who(restarted, phone));
        var d = Assert.Single(restarted.Devices(_ => stamp));
        Assert.Equal(("ana", "Mimóvil", "10.0.0.1", clock.GetUtcNow()), (d.User, d.Device, d.Address, d.Used));
        stamp = null;   // no se ha podido leer la cuenta: no entra, pero no se olvida
        Assert.Null(Who(restarted, phone));
        stamp = "s";
        Assert.Equal("ana", Who(restarted, phone));
        Assert.False(restarted.Forget(d.Id, "otra"));
        Assert.True(restarted.Forget(d.Id, "Ana"));
        Assert.False(restarted.Forget(d.Id));
        Assert.Null(Who(new SessionTable(clock, file), phone));
        phone = restarted.Open("ana", "s");
        stamp = "otra contraseña";
        Assert.Null(Who(restarted, phone));
        stamp = "s";
        Assert.Null(Who(restarted, phone));
        phone = restarted.Open("ana", "s");
        restarted.Close(phone);
        Assert.Null(Who(new SessionTable(clock, file), phone));
        File.WriteAllText(file, "roto");
        Assert.Empty(new SessionTable(clock, file).Devices(_ => stamp));

        // Aunque no se deje de usar, a los siete días hay que volver a entrar.
        token = sessions.Open("u", "");
        for (int h = 0; h < 7 * 24; h++) { clock.Advance(TimeSpan.FromHours(1)); Assert.True(Valid(token)); }
        clock.Advance(TimeSpan.FromHours(1));
        Assert.False(Valid(token));
    }

    [Fact]
    public void Con_huella_solo_vale_ese_certificado()
    {
        using var dir = new TempDir();
        using var good = SelfSignedCert.LoadOrCreate(dir.File("a.pfx"), "a");
        using var other = SelfSignedCert.LoadOrCreate(dir.File("b.pfx"), "b");
        var print = SelfSignedCert.Fingerprint(good);
        Assert.Equal(64, print.Length);
        Assert.True(SelfSignedCert.IsTrusted(good, string.Join(':', print.ToUpperInvariant().Chunk(2).Select(c => new string(c))), false, false));
        Assert.False(SelfSignedCert.IsTrusted(other, print, true, true));
        Assert.False(SelfSignedCert.IsTrusted(null, print, true, true));
        Assert.True(SelfSignedCert.IsTrusted(other, "", true, false));
        Assert.True(SelfSignedCert.IsTrusted(other, null, false, true));
        Assert.False(SelfSignedCert.IsTrusted(other, null, false, false));
    }

    [Fact]
    public void Las_claves_guardadas_van_cifradas_y_las_viejas_en_claro_se_leen()
    {
        var stored = SecretText.Seal("clave");
        Assert.DoesNotContain("clave", stored);
        Assert.Equal("clave", SecretText.Open(stored));
        Assert.Equal("en claro", SecretText.Open("en claro"));
        Assert.Equal("", SecretText.Open(null));
        Assert.Equal("", SecretText.Seal(""));
        Assert.Equal("", SecretText.Open("dpapi:esto no vale"));
    }

    [Fact]
    public async Task La_clave_de_sesion_y_los_mensajes_nuevos_van_y_vuelven()
    {
        var ms = new MemoryStream();
        var w = new SessionChannel(ms);
        await w.SendAuthAsync("abc");
        await w.SendVideoPatchAsync(new VideoPatch(64, 128, 192, 64, [1, 2, 3]));
        await w.SendFrameEndAsync(41);
        await w.SendFrameAckAsync(42);
        await w.SendPingAsync(77);
        await w.SendPongAsync([0, 0, 0, 0, 0, 0, 0, 9]);
        ms.Position = 0;
        var r = new SessionChannel(ms);
        var auth = (await r.ReadAsync())!.Value;
        Assert.True(SessionChannel.IsAuth(auth.Type, auth.Payload, "abc"));
        Assert.False(SessionChannel.IsAuth(auth.Type, auth.Payload, "otra"));
        Assert.False(SessionChannel.IsAuth(SessionMessageType.Input, auth.Payload, "abc"));
        var patch = SessionChannel.ParseVideoPatch((await r.ReadAsync())!.Value.Payload);
        Assert.Equal((64, 128, 192, 64), (patch.X, patch.Y, patch.Width, patch.Height));
        Assert.Equal([1, 2, 3], patch.Encoded);
        Assert.Equal(41, SessionChannel.ParseSequence((await r.ReadAsync())!.Value.Payload));
        Assert.Equal(42, SessionChannel.ParseSequence((await r.ReadAsync())!.Value.Payload));
        Assert.Equal(77, SessionChannel.ParsePong((await r.ReadAsync())!.Value.Payload));
        Assert.Equal(9, SessionChannel.ParsePong((await r.ReadAsync())!.Value.Payload));
    }

    [Fact]
    public async Task Un_fichero_cortado_no_se_da_por_bueno()
    {
        using var dir = new TempDir();
        var received = new List<string>();
        var failed = new List<string>();
        using (var files = new FileTransfer(new SessionChannel(new MemoryStream()), dir.Path))
        {
            files.FileReceived += received.Add;
            files.FileFailed += failed.Add;
            files.OnOffer(1, "corto.bin", 10);
            files.OnChunk(1, [1, 2, 3]);
            files.OnEnd(1);
            files.OnOffer(2, "bueno.bin", 3);
            files.OnChunk(2, [1, 2, 3]);
            files.OnEnd(2);
            files.OnOffer(3, "a medias.bin", 100);
            files.OnChunk(3, [1]);
        }
        Assert.Equal(["bueno.bin"], received.Select(Path.GetFileName));
        Assert.Equal(["corto.bin", "a medias.bin"], failed.Select(Path.GetFileName));
        Assert.Equal(["bueno.bin"], Directory.GetFiles(dir.Path).Select(Path.GetFileName));

        var source = dir.File("origen.bin");
        await File.WriteAllBytesAsync(source, new byte[150_000]);
        var steps = new List<(long, long)>();
        using var sender = new FileTransfer(new SessionChannel(new MemoryStream()), dir.Path);
        var sending = sender.SendFileAsync(source, default, (sent, total) => steps.Add((sent, total)));
        sender.OnResult(1, ok: true);
        await sending;
        Assert.Equal((150_000L, 150_000L), steps[^1]);
        Assert.Equal(3, steps.Count);

        // Sin confirmación buena, enviar es un error: el otro lado no lo tiene.
        var refused = sender.SendFileAsync(source);
        sender.OnResult(2, ok: false);
        await Assert.ThrowsAsync<IOException>(() => refused);
        var cut = sender.SendFileAsync(source);
        sender.Dispose();   // se cierra la sesión
        await Assert.ThrowsAsync<IOException>(() => cut);
    }
}

public sealed class FlowTests
{
    [Fact]
    public async Task No_deja_mas_de_tres_fotogramas_sin_acusar()
    {
        var flow = new FrameFlow();
        for (var i = 0; i < FrameFlow.MaxInFlight; i++) flow.Sending();
        var wait = flow.WaitForRoomAsync(default);
        Assert.False(wait.IsCompleted);
        flow.Acknowledged(99);   // uno que no existe todavía acusa todos los anteriores
        await wait.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, flow.InFlight);
        flow.Acknowledged(1);    // repetido: nada
    }

    [Fact]
    public void Con_la_linea_lenta_baja_la_calidad_y_luego_la_recupera()
    {
        var now = TimeSpan.Zero;
        var flow = new FrameFlow(() => now);
        void Frame(int ms) { var s = flow.Sending(); now += TimeSpan.FromMilliseconds(ms); flow.Acknowledged(s); }
        Assert.Equal(60, flow.Quality(60));
        Frame(500);
        Assert.Equal(50, flow.Quality(60));
        for (var i = 0; i < 20; i++) Frame(500);
        Assert.Equal(FrameFlow.MinQuality, flow.Quality(60));
        Assert.Equal(15, flow.Quality(15));   // la que pidió el usuario no se sube
        Frame(200);                            // ni bien ni mal: se queda
        Assert.Equal(FrameFlow.MinQuality, flow.Quality(60));
        for (var i = 0; i < 20; i++) Frame(30);
        Assert.Equal(60, flow.Quality(60));
    }

    [Fact]
    public void Direcciones_solo_https_y_sin_repetir()
    {
        Assert.Equal(["https://10.0.0.1:1/", "https://srv/"], ServerAddresses.Parse(" https://10.0.0.1:1; http://no ,https://srv https://srv basura").Select(u => u.ToString()));
        Assert.Empty(ServerAddresses.Parse(null));
    }

    private sealed class Reachable(params string[] hosts) : HttpMessageHandler
    {
        public HashSet<string> Up { get; } = [.. hosts];
        public List<string> Tried { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Tried.Add(request.RequestUri!.Host);
            return Up.Contains(request.RequestUri.Host)
                ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request })
                : throw new HttpRequestException(HttpRequestError.ConnectionError);
        }
    }

    [Fact]
    public async Task Pasa_de_una_direccion_a_otra_y_se_queda_con_la_que_contesta()
    {
        var net = new Reachable("b");
        using var http = new HttpClient(new FailoverHandler([new Uri("https://a:1"), new Uri("https://b:2")], net)) { BaseAddress = new Uri("https://a:1") };
        Assert.Equal("https://b:2/api/x?y=1", (await http.GetAsync("/api/x?y=1")).RequestMessage!.RequestUri!.ToString());
        await http.GetAsync("/api/x");
        Assert.Equal(["a", "b", "b"], net.Tried);
        net.Up.Clear();
        await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync("/"));
        net.Up.Add("a");
        await http.GetAsync("/");
        Assert.Equal("a", net.Tried[^1]);
    }

    [Fact]
    public async Task Vuelve_a_la_direccion_preferida_cuando_contesta()
    {
        var net = new Reachable("b");
        var probed = new List<string>();
        using var http = new HttpClient(new FailoverHandler([new Uri("https://a:1"), new Uri("https://b:2")], net)
        {
            ProbeInterval = TimeSpan.Zero,
            Probe = u => { lock (probed) probed.Add(u.Host); return Task.FromResult(net.Up.Contains(u.Host)); },
        }) { BaseAddress = new Uri("https://a:1") };
        await http.GetAsync("/");
        await http.GetAsync("/");
        await Until(() => probed.Count == 1);
        await http.GetAsync("/");
        Assert.Equal(["a", "b", "b", "b"], net.Tried);   // sigue caída: nadie espera por ella
        await Until(() => probed.Count == 2);
        net.Up.Add("a");
        await http.GetAsync("/");
        for (int i = 0; i < 100 && net.Tried[^1] != "a"; i++) { await Task.Delay(20); await http.GetAsync("/"); }
        Assert.Equal("a", net.Tried[^1]);

        async Task Until(Func<bool> done)
        {
            for (int i = 0; i < 200 && !Locked(); i++) await Task.Delay(10);
            Assert.True(Locked());
            bool Locked() { lock (probed) return done(); }
        }
    }

    [DllImport("kernel32")] private static extern IntPtr VirtualAlloc(IntPtr address, nint size, uint type, uint protect);
    [DllImport("kernel32")] private static extern bool VirtualProtect(IntPtr address, nint size, uint protect, out uint old);
    [DllImport("kernel32")] private static extern bool VirtualFree(IntPtr address, nint size, uint type);

    /// <summary>La imagen acaba justo donde empieza una página sin permiso: comprimir la última zona no
    /// puede leer ni un byte de más (cerraba el cliente del equipo controlado).</summary>
    [Fact]
    public void Comprimir_la_ultima_zona_no_lee_fuera_de_la_imagen()
    {
        const int w = 1920, h = 1080, stride = w * 4;
        nint size = (nint)stride * h, pages = (size + 4095) / 4096 * 4096;
        var memory = VirtualAlloc(IntPtr.Zero, pages + 4096, 0x3000, 4);
        Assert.True(VirtualProtect(memory + pages, 4096, 1, out _));
        var encoder = NativeCore.EncoderCreate(60);
        try
        {
            var image = memory + pages - size;
            foreach (var (x, y, zw, zh) in new[] { (0, 0, w, h), (64, 1024, 128, 56), (1664, 1000, 256, 80) })
                foreach (var gray in new[] { 0, 1 })
                {
                    NativeCore.EncoderSetGrayscale(encoder, gray);
                    Assert.Equal(1, NativeCore.EncoderEncode(encoder, image + (nint)y * stride + x * 4, zw, zh, stride, out _, out var length));
                    Assert.True(length > 0);
                }
            Assert.Equal(0, NativeCore.EncoderEncode(encoder, image, 0, 10, stride, out _, out _));
        }
        finally { NativeCore.EncoderDestroy(encoder); VirtualFree(memory, 0, 0x8000); }
    }

    [Fact]
    public void Solo_se_mandan_las_zonas_que_cambian()
    {
        const int w = 640, h = 400;
        var image = new byte[w * h * 4];
        var pin = GCHandle.Alloc(image, GCHandleType.Pinned);
        var differ = NativeCore.DifferCreate();
        try
        {
            var rects = new NativeCore.Rect[24];
            int Process(int full = 0, int half = 0) => NativeCore.DifferProcess(differ, pin.AddrOfPinnedObject(), w, h, w * 4, half, full, rects, rects.Length, out _, out _, out _);
            Assert.Equal(1, Process());
            Assert.Equal((0, 0, w, h), (rects[0].X, rects[0].Y, rects[0].Width, rects[0].Height));   // la primera, entera
            Assert.Equal(0, Process());
            image[(100 * w + 200) * 4] = 255;
            Assert.Equal(1, Process());
            var z = rects[0];
            Assert.InRange(200, z.X, z.X + z.Width - 1);
            Assert.InRange(100, z.Y, z.Y + z.Height - 1);
            Assert.True(z.Width <= 128 && z.Height <= 128, $"{z.Width}x{z.Height}");
            Assert.Equal(1, Process(full: 1));
            Assert.Equal(w, rects[0].Width);
            Assert.Equal(1, Process(half: 1));                                                      // cambia el tamaño: entera
            Assert.Equal((w / 2, h / 2), (rects[0].Width, rects[0].Height));
        }
        finally { NativeCore.DifferDestroy(differ); pin.Free(); }
    }
}

[Collection("UiHooks")]
public sealed class TextTests
{
    private static string Source => Path.Combine(EndToEndRelayTests.FindRepoRoot(AppContext.BaseDirectory), "client-windows", "RemoteSoc.WindowsApp");

    [Fact]
    public void Todos_los_textos_tienen_su_ingles()
    {
        var used = Directory.GetFiles(Source, "*.cs").SelectMany(f => Regex.Matches(File.ReadAllText(f), "L\\.T\\(\"((?:[^\"\\\\]|\\\\.)*)\"")).Select(m => Regex.Unescape(m.Groups[1].Value)).Distinct().ToList();
        Assert.True(used.Count > 60, $"solo {used.Count} textos encontrados");
        Assert.Empty(used.Where(t => !L.English.ContainsKey(t)));
        string[] quality = ["Alta", "Media", "Baja", "Mínima"];
        Assert.Empty(L.English.Keys.Except(used).Except(quality));   // ni traducciones de textos que ya no están
        foreach (var (es, en) in L.English)
            Assert.Equal(Regex.Matches(es, "\\{\\d\\}").Count, Regex.Matches(en, "\\{\\d\\}").Count);
    }

    [Fact]
    public void Idioma_elegido_o_el_de_Windows()
    {
        try
        {
            L.Use("en");
            Assert.Equal("Sent: x", L.T("Enviado: {0}", "x"));
            Assert.Equal("sin traducir", L.T("sin traducir"));
            L.Use("es");
            Assert.Equal("Enviado: x", L.T("Enviado: {0}", "x"));
            L.Use("");
            Assert.Contains(L.Language, new[] { "es", "en" });
        }
        finally { L.Use("es"); }
    }

    [Fact]
    public void Novedades_en_los_dos_idiomas_con_las_mismas_versiones_y_la_actual_primero()
    {
        var es = AppTexts.News("es");
        var en = AppTexts.News("en");
        Assert.Equal(AppTexts.NewsVersions, es.Count);
        Assert.Equal(es.Select(v => v.Title), en.Select(v => v.Title));
        Assert.Equal(es.Select(v => v.Lines.Count), en.Select(v => v.Lines.Count));
        Assert.Equal(AppVersion.Current, es[0].Title);
    }

    [Fact]
    public void Ajustes_se_guardan_y_no_admiten_una_direccion_mala()
    {
        var messages = new List<string>();
        var (message, shown) = (UiHooks.Message, UiHooks.DialogShown);
        UiHooks.Message = (t, _, _) => messages.Add(t);
        try
        {
            L.Use("es");
            Sta.Run(() =>
            {
                var cfg = new ClientConfig { Server = "https://a", User = "u", Session = "s", Alias = "Equipo" };
                UiHooks.DialogShown = f =>
                {
                    var boxes = Sta.All<TextBox>(f).ToDictionary(b => b.AccessibleName!);
                    var save = Sta.All<Button>(f).Single(b => b.Text == "Guardar");
                    var server = boxes.Single(b => b.Key.StartsWith("Servidor", StringComparison.Ordinal)).Value;
                    server.Text = "http://sin-cifrar";
                    save.PerformClick();
                    var later = new System.Windows.Forms.Timer { Interval = 100, Enabled = true };   // cuando el diálogo ya ha rechazado el cierre
                    later.Tick += (_, _) =>
                    {
                        later.Dispose();
                        Assert.True(f.Visible);
                        server.Text = "https://a:1;https://b:2";
                        boxes["Clave de acceso del servidor"].Text = "llave";
                        boxes["Grupo"].Text = " Casa ";
                        Sta.All<Button>(f).Single(b => b.Text == "English").PerformClick();
                        save.PerformClick();
                    };
                };
                Assert.True(SettingsDialog.Edit(cfg));
                Assert.Equal(("https://a:1;https://b:2", "llave", "Casa", "en", "u", "", "Equipo"), (cfg.Server, cfg.AccessKey, cfg.Group, cfg.Language, cfg.User, cfg.Session, cfg.Alias));
                Assert.StartsWith("La dirección del servidor", Assert.Single(messages));
                UiHooks.DialogShown = f => Sta.All<Button>(f).Single(b => b.Text == "Cancelar").PerformClick();
                Assert.False(SettingsDialog.Edit(cfg));
                UiHooks.DialogShown = f => Sta.All<Button>(f).Single(b => b.Text == "Aceptar").PerformClick();
                NewsDialog.ShowIfNew(cfg);
                Assert.Equal(AppVersion.Current, cfg.LastSeenVersion);
                UiHooks.DialogShown = _ => Assert.Fail("ya vistas");
                NewsDialog.ShowIfNew(cfg);

                // «Acerca de»: el aviso legal está, y cambiar de idioma se guarda.
                cfg.Language = "";
                UiHooks.DialogShown = f =>
                {
                    Assert.Contains(Sta.All<Label>(f), l => l.Text.Contains("tal como está", StringComparison.Ordinal));
                    Assert.Contains(Sta.All<Label>(f), l => l.Text.Contains(AppVersion.Current, StringComparison.Ordinal));
                    Sta.All<Button>(f).Single(b => b.Text == "English").PerformClick();
                };
                Assert.True(AboutDialog.Open(cfg));
                Assert.Equal("en", cfg.Language);
                UiHooks.DialogShown = f => Sta.All<Button>(f).Single(b => b.AccessibleName == "Cerrar").PerformClick();
                Assert.False(AboutDialog.Open(cfg));

                // La guía: el botón del paso lo hace y su estado cambia; al final se cierra.
                bool done = false;
                GuideStep Step(string title, bool optional) => new(title, "Texto", optional, () => done, Glyphs.Ok, "Hacerlo", () => done = true);
                UiHooks.DialogShown = f =>
                {
                    bool Shows(string text) => Sta.All<Label>(f).Any(l => l.Text == text);
                    Button Named(string text) => Sta.All<Button>(f).Single(b => b.Text == text);
                    Assert.True(Shows("1/2 · Uno") && Shows("Pendiente"));
                    Named("Siguiente").PerformClick();
                    Assert.True(Shows("2/2 · Dos") && Shows("Opcional"));
                    Named("Hacerlo").PerformClick();
                    Assert.True(Shows("Hecho"));
                    Named("Anterior").PerformClick();
                    Assert.True(Shows("1/2 · Uno"));
                    Named("Siguiente").PerformClick();
                    Named("Cerrar").PerformClick();
                };
                GuideDialog.Open(cfg, [Step("Uno", false), Step("Dos", true)]);
                Assert.True(cfg.GuideSeen);
            });
        }
        finally { (UiHooks.Message, UiHooks.DialogShown) = (message, shown); File.Delete(Path.Combine(ClientConfig.AppDir, "remotesoc-client-conf.json")); }
    }
}
