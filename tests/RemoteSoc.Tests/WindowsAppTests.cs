// =====================================================================================
//  RemoteSoc — el cliente de Windows de verdad (WinForms) en un hilo STA: la ventana del gestor contra
//  el servidor en proceso, los dialogos propios, el cromo, el arranque con Windows, el aviso de
//  errores, el portapapeles y el actualizador. Lo que va a Windows o a la red pasa por UiHooks.
// =====================================================================================

using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using Microsoft.Win32;
using RemoteSoc.Protocol;
using RemoteSoc.WindowsApp;

namespace RemoteSoc.Tests;

/// <summary>Un hilo STA para cada prueba de ventanas, con su bucle de mensajes a mano.</summary>
internal static class Sta
{
    public static void Run(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "La prueba de ventanas no acabo");
        if (error is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }

    public static void WaitFor(Func<bool> condition, int timeoutMs = 15_000)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.ElapsedMilliseconds < timeoutMs, "La ventana no llego al estado esperado");
            Application.DoEvents();
            Thread.Sleep(10);
        }
    }

    public static T Field<T>(object target, string name) =>
        (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;

    public static object? Call(object target, string name, params object?[] args)
    {
        var method = target.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            .Single(m => m.Name == name && m.GetParameters().Length == args.Length);
        try { return method.Invoke(target, args); }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    /// <summary>Pulsa un botón de la cabecera (no cogen el foco y PerformClick no les vale).</summary>
    public static void Press(this Button button) => typeof(Button).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(button, [EventArgs.Empty]);

    public static IEnumerable<T> All<T>(Control root) where T : Control
    {
        foreach (Control c in root.Controls)
        {
            if (c is T t) yield return t;
            foreach (var d in All<T>(c)) yield return d;
        }
    }
}

[Collection("UiHooks")]
public sealed class WindowsAppTests : IDisposable
{
    private const string Branch = @"Software\RemoteSoc.Tests.WindowsApp";
    private readonly List<(string Text, string Caption)> _messages = [];
    private readonly List<ProcessStartInfo> _started = [];
    private readonly Queue<Action<Form>> _dialogs = new();
    private string? _clipboard;
    private Exception? _dialogError;

    public WindowsAppTests()
    {
        L.Use("es");
        Registry.CurrentUser.DeleteSubKeyTree(Branch, throwOnMissingSubKey: false);
        Registry.CurrentUser.CreateSubKey(Branch).Dispose();
        UiHooks.Message = (t, c, _) => { lock (_messages) _messages.Add((t, c)); };
        UiHooks.Start = psi => _started.Add(psi);
        UiHooks.CurrentUser = () => Registry.CurrentUser.OpenSubKey(Branch, writable: true)!;
        UiHooks.ExePath = () => @"C:\Programas\RemoteSocGestor.exe";
        UiHooks.ServiceInstalled = () => false;
        UiHooks.ReadClipboard = () => _clipboard;
        UiHooks.WriteClipboard = t => _clipboard = t;
        UiHooks.DialogShown = f =>
        {
            // Un fallo aquí dentro abriría la ventana de error de Windows y la prueba se quedaría esperando.
            try
            {
                Assert.True(_dialogs.Count > 0, $"Dialogo inesperado: {f.Text}");
                _dialogs.Dequeue()(f);
            }
            catch (Exception ex) { _dialogError ??= ex; f.DialogResult = DialogResult.Cancel; }
        };
    }

    public void Dispose()
    {
        UiHooks.Message = SocDialog.Notice;
        UiHooks.Start = psi => Process.Start(psi)?.Dispose();
        UiHooks.CurrentUser = () => Registry.CurrentUser;
        UiHooks.ExePath = () => Environment.ProcessPath;
        UiHooks.ServiceInstalled = AgentService.IsInstalled;
        UiHooks.ReadClipboard = () => Clipboard.ContainsText() ? Clipboard.GetText() : null;
        UiHooks.WriteClipboard = Clipboard.SetText;
        UiHooks.DialogShown = null;
        UiHooks.CreateHttp = cfg => RemoteSoc.Client.RemoteSocHttp.Create(cfg.Server, cfg.AcceptSelfSignedCerts, accessKey: cfg.AccessKey, certSha256: cfg.ServerCertSha256);
        Registry.CurrentUser.DeleteSubKeyTree(Branch, throwOnMissingSubKey: false);
        if (_dialogError is not null) throw new InvalidOperationException("Ha fallado lo que hacía la prueba en un diálogo", _dialogError);
    }

    /// <summary>La proxima ventana propia: escribe en su casilla y pulsa el boton con ese texto.</summary>
    private void Answer(string? text, string button) => _dialogs.Enqueue(f =>
    {
        if (text is not null)
            Sta.All<TextBox>(f).First().Text = text;
        Sta.All<Button>(f).Single(b => b.Text == button).PerformClick();
    });

    // ------------------------------------------------------------------ dialogos propios

    /// <summary>La cabecera se superponía al lienzo y tapaba la parte alta del escritorio remoto.</summary>
    [Fact]
    public void La_cabecera_del_visor_no_tapa_el_escritorio_remoto()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var ticket = new RemoteSoc.Protocol.SessionTicket("s", "127.0.0.1", ((System.Net.IPEndPoint)listener.LocalEndpoint).Port, new string('0', 32), "Controller");
            Sta.Run(() =>
            {
                using var f = new ViewerForm(RemoteSoc.Client.RelayConnection.OpenAsync(ticket).GetAwaiter().GetResult(), "Equipo", ticket);
                f.CreateControl();
                _ = f.Handle;
                f.PerformLayout();
                var canvas = f.Controls.OfType<Panel>().Single(p => p.Dock == DockStyle.Fill);
                var header = f.Controls.OfType<Panel>().Single(p => p.Dock == DockStyle.Top);
                Assert.Equal(header.Bottom, canvas.Top);
                Assert.Equal(f.ClientSize.Height, canvas.Bottom);
            });
        }
        finally { listener.Stop(); }
    }

    [Fact]
    public void Dialogos_PedirContraseñaYTexto_AceptarYCancelar()
    {
        Sta.Run(() =>
        {
            _dialogs.Enqueue(f =>
            {
                var box = Sta.All<TextBox>(f).Single();
                Assert.True(box.UseSystemPasswordChar);
                Sta.All<Button>(f).Single(b => b.Name == "Eye").PerformClick();   // ver contraseña
                Assert.False(box.UseSystemPasswordChar);
                box.Text = "clave";
                Sta.All<Button>(f).Single(b => b.Text == "Aceptar").PerformClick();
            });
            Assert.Equal("clave", InputBox.Show("t", "p", "x"));
            Answer(null, "Cancelar");
            Assert.Null(InputBox.Show("t", "p"));
            Answer("equipo-1", "Aceptar");
            Assert.Equal("equipo-1", InputBox.ShowText("t", "p", "x"));
            Answer(null, "Cancelar");
            Assert.Null(InputBox.ShowText("t", "p"));
        });
    }

    // ------------------------------------------------------------------ cromo

    private sealed class Chrome : ChromeForm
    {
        public Chrome()
        {
            SetTitle("prueba", "prueba");
            AddCaptionStatus().Text = "estado";
            AddCaptionButton(Glyphs.News, "botón", (_, _) => Clicked++);
            EnableFullscreenButton();
        }

        public int Clicked { get; private set; }

        public void Toggle() => ToggleFullscreen();

        public Panel Caption => CaptionBar;
    }

    [Fact]
    public void Cromo_BotonesDeLaBarra_YPantallaCompletaIdaYVuelta()
    {
        Sta.Run(() =>
        {
            using var f = new Chrome { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000), ShowInTaskbar = false };
            f.Show();
            Assert.Equal("prueba", f.Text);
            Sta.All<Button>(f.Caption).Single(b => b.AccessibleName == "botón").Press();
            Assert.Equal(1, f.Clicked);
            var bounds = f.Bounds;
            f.Toggle();
            Assert.False(f.Caption.Visible);
            Assert.Equal(FormBorderStyle.None, f.FormBorderStyle);
            var exit = Sta.All<Button>(f).Single(b => b.Name == "ExitFullScreen");
            Assert.True(exit.Visible);
            f.Width -= 10;   // se recoloca al cambiar de tamaño
            exit.PerformClick();
            Assert.True(f.Caption.Visible);
            Assert.Equal(bounds, f.Bounds);
            Sta.All<Button>(f.Caption).Single(b => b.Name == "FullScreen").Press();
            Assert.False(f.Caption.Visible);
            f.Toggle();
            f.WindowState = FormWindowState.Maximized;
            f.Toggle();
            f.Toggle();
            Assert.Equal(FormWindowState.Maximized, f.WindowState);
            _ = f.IsDark;
            f.Close();
        });
    }

    // ------------------------------------------------------------------ arranque, errores, portapapeles, actualizar

    [Fact]
    public void ArranqueConWindows_PoneYQuitaLaEntrada()
    {
        AutoStart.Apply(true);
        using (var run = Registry.CurrentUser.OpenSubKey(Branch + @"\Software\Microsoft\Windows\CurrentVersion\Run")!)
            Assert.Equal("\"C:\\Programas\\RemoteSocGestor.exe\"", run.GetValue("RemoteSoc-RemoteSocGestor"));
        AutoStart.Apply(false);
        using (var run = Registry.CurrentUser.OpenSubKey(Branch + @"\Software\Microsoft\Windows\CurrentVersion\Run")!)
            Assert.Null(run.GetValue("RemoteSoc-RemoteSocGestor"));
        UiHooks.ExePath = () => null;
        AutoStart.Apply(true);   // sin exe: nada
        UiHooks.CurrentUser = () => throw new UnauthorizedAccessException();
        AutoStart.Apply(true);   // sin permiso: se ignora
    }

    [Fact]
    public void ErrorEnLaInterfaz_SeAvisaUnaVez_EnElIdiomaDeWindows()
    {
        CrashGuard.OnUiException(new InvalidOperationException("prueba"));
        var (text, caption) = Assert.Single(_messages);
        Assert.StartsWith("RemoteSoc", caption);
        Assert.Contains("logs", text);
        UiHooks.Message = (_, _, _) => throw new InvalidOperationException("sin pantalla");
        CrashGuard.OnUiException(new InvalidOperationException("otra"));   // el aviso falla: solo al log
    }

    [Fact]
    public void Portapapeles_LoCopiadoAquiSaleYLoQueLlegaSePone()
    {
        Sta.Run(() =>
        {
            using var owner = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000) };
            using var bridge = new ClipboardBridge(owner);   // aun sin ventana: espera a que se cree
            var copied = new List<string>();
            bridge.LocalTextCopied += copied.Add;
            bridge.ApplyRemoteText("antes de tener ventana");   // sin ventana: nada
            owner.Show();
            _clipboard = "copiado aqui";
            var m = Message.Create(owner.Handle, 0x031D, IntPtr.Zero, IntPtr.Zero);
            Sta.Call(bridge, "WndProc", m);
            Assert.Equal(["copiado aqui"], copied);
            bridge.ApplyRemoteText("llegado del remoto");
            Sta.WaitFor(() => _clipboard == "llegado del remoto");
            Sta.Call(bridge, "WndProc", m);   // el aviso de ese cambio no se devuelve
            Assert.Single(copied);
            owner.ShowInTaskbar = true;       // recrea la ventana: hay que seguir escuchando
            Assert.Equal(owner.Handle, bridge.Handle);
            _clipboard = null;
            Sta.Call(bridge, "WndProc", m);   // sin texto: nada
            Assert.Single(copied);
            UiHooks.WriteClipboard = _ => throw new System.Runtime.InteropServices.ExternalException("ocupado");
            bridge.ApplyRemoteText("otra");
            Application.DoEvents();
            owner.Close();
        });
    }

    [Fact]
    public void ActualizarElServicio_CambiaElProgramaEnSuSitioSinGuiones()
    {
        using var dir = new TempDir();
        var exe = dir.File("RemoteSocServicio.exe");
        File.WriteAllText(exe, "viejo");
        UiHooks.ExePath = () => exe;
        var zip = dir.File("update.zip");
        using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
        using (var w = new StreamWriter(z.CreateEntry("RemoteSocClient.exe").Open()))
            w.Write("nuevo");
        WindowsUpdater.ReplaceInPlace(zip);
        Assert.Equal("nuevo", File.ReadAllText(exe));
        Assert.Equal("viejo", File.ReadAllText(exe + ".old"));
        Assert.Empty(_started);
        WindowsUpdater.CleanUp();
        Assert.Equal([exe], Directory.GetFileSystemEntries(dir.Path));

        // Un paquete sin el programa dentro no puede dejar el equipo sin servicio.
        using (var z = ZipFile.Open(zip, ZipArchiveMode.Create)) z.CreateEntry("otra.txt");
        Assert.ThrowsAny<IOException>(() => WindowsUpdater.ReplaceInPlace(zip));
        Assert.Equal("nuevo", File.ReadAllText(exe));
    }

    [Fact]
    public void Servicio_SuConfiguracionYSusCarpetasSoloLasTocaUnAdministrador()
    {
        var own = new ClientConfig { Server = "https://a:1", ConnectionPassword = "c", Role = ClientRole.Manager, CloudTokens = "t", CloudProvider = "p", AutoStart = true, AllowTunnels = true, ImportKey = "k" };
        var copy = own.ForService();
        Assert.Equal(("https://a:1", "c", ClientRole.Remote, "", "", false, true),
            (copy.Server, copy.ConnectionPassword, copy.Role, copy.CloudTokens, copy.CloudProvider, copy.AutoStart, copy.AllowTunnels));
        Assert.Equal(("t", "k", ""), (own.CloudTokens, own.ImportKey, copy.ImportKey));

        var acl = AgentServiceSetup.Private();
        Assert.True(acl.AreAccessRulesProtected);
        Assert.Equal(["S-1-5-18", "S-1-5-32-544"], acl.GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier))
            .Cast<System.Security.AccessControl.AuthorizationRule>().Select(r => r.IdentityReference.Value).Order());

        Assert.Equal("\"C:\\a b\\x.exe\" --service", AgentServiceSetup.CommandLine(@"C:\a b\x.exe"));
        Assert.All(AgentServiceSetup.Variables(@"C:\p"), v => Assert.Contains(@"=C:\p\", v));   // nada en la carpeta temporal común
    }

    [Fact]
    public void Servicio_SinPermisoDeAdministradorLoPide()
    {
        if (Environment.IsPrivilegedProcess) return;
        Assert.Equal(1, AgentServiceSetup.Run(AgentServiceSetup.InstallArg, quiet: false));
        var start = Assert.Single(_started);
        Assert.Equal((AgentServiceSetup.InstallArg, "runas"), (start.Arguments, start.Verb));
        Assert.Equal(1, AgentServiceSetup.Run(AgentServiceSetup.UninstallArg, quiet: true));
        Assert.Single(_started);
    }

    [Fact]
    public void Actualizar_DescomprimeAlLadoYDejaElGuionQueReinicia()
    {
        using var dir = new TempDir();
        var exe = dir.File("RemoteSocGestor.exe");
        File.WriteAllText(exe, "viejo");
        UiHooks.ExePath = () => exe;
        var zip = dir.File("update.zip");
        using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
        using (var w = new StreamWriter(z.CreateEntry("RemoteSocClient.exe").Open()))
            w.Write("nuevo");
        Directory.CreateDirectory(Path.Combine(dir.Path, ".update_staging"));   // uno viejo se borra
        WindowsUpdater.InstallAndRestart(zip);
        Assert.Equal("nuevo", File.ReadAllText(Path.Combine(dir.Path, ".update_staging", "RemoteSocClient.exe")));
        var start = Assert.Single(_started);
        Assert.Equal("cmd.exe", start.FileName);
        var script = start.Arguments.Split('"')[1];
        var text = File.ReadAllText(script);
        Assert.Contains($"PID eq {Environment.ProcessId}", text);
        Assert.Contains(exe, text);
        File.Delete(script);
    }

    // ------------------------------------------------------------------ ventana del gestor

    private sealed record Gestor(MainForm Form, ClientConfig Cfg);

    private static ClientConfig Config(string id = "GESTOR-PRUEBAS") => new()
    {
        Server = "http://localhost",
        User = ServerHost.User,
        DeviceId = id,
        Alias = "Gestor de pruebas",
        ConnectionPassword = "conexion",
        AutoStart = false,
    };

    [Fact]
    public void Gestor_SeConecta_ListaLosEquiposPorGrupo_YLosMueve()
    {
        using var server = ServerHost.Create();
        var api = new RemoteSoc.Client.RemoteSocApiClient(server.CreateClient());
        api.RegisterAsync("PC-1", "Oficina", "x", "k", "Trabajo").GetAwaiter().GetResult();
        api.RegisterAsync("PC-2", "Casa", "x", "k").GetAwaiter().GetResult();
        api.RegisterAsync("PC-3", "Portatil", "x", "k", "Trabajo").GetAwaiter().GetResult();
        api.SignInAsync(ServerHost.User, ServerHost.Pass).GetAwaiter().GetResult();
        UiHooks.CreateHttp = _ => server.CreateClient();
        Sta.Run(() =>
        {
            var cfg = Config();
            cfg.Session = api.Token;   // la de la vez anterior
            using var f = new MainForm(cfg) { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000), ShowInTaskbar = false };
            f.Show();
            var list = Sta.Field<ListBox>(f, "_list");
            Sta.WaitFor(() => list.Items.Count == 5);   // 2 grupos + 3 equipos (el propio gestor no sale)
            Sta.Field<System.Windows.Forms.Timer>(f, "_timer").Stop();   // sin refrescos a destiempo durante la prueba
            void SelectDevice()
            {
                for (var i = 0; i < list.Items.Count; i++)
                {
                    list.SelectedIndex = i;
                    if (Sta.Call(f, "SelectedDevice") is not null) return;
                }
                Assert.Fail($"Sin equipos en la lista: {list.Items.Count} filas, {((System.Collections.ICollection)typeof(MainForm).GetField("_rows", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(f)!).Count} en _rows");
            }
            Assert.False(f.Visible);   // arranca en la bandeja
            Assert.Equal("● Conectado", Sta.Field<Label>(f, "_statusPill").Text);

            // clic derecho en una cabecera: nada; en un equipo: lo elige
            Sta.Call(f, "OnListMouseDown", list, new MouseEventArgs(MouseButtons.Left, 1, 5, 5, 0));
            Assert.Equal(-1, list.SelectedIndex);
            list.SelectedIndex = 1;   // el primero de «Trabajo»
            Answer("Casa", "Aceptar");
            var move = (Task)Sta.Call(f, "MoveSelectedToGroupAsync")!;
            Sta.WaitFor(() => move.IsCompleted);
            Sta.WaitFor(() => api.ListDevicesAsync().GetAwaiter().GetResult().Any(d => d.DeviceId == "PC-1" && d.Group == "Casa")
                || api.ListDevicesAsync().GetAwaiter().GetResult().Any(d => d.DeviceId == "PC-3" && d.Group == "Casa"));
            Sta.WaitFor(() => list.SelectedIndex >= 0);   // la seleccion se conserva al refrescar

            // RDP con el equipo elegido
            SelectDevice();
            Answer("192.168.1.20", "Aceptar");
            Sta.Call(f, "ConnectRdpSelected");
            Assert.Equal("mstsc.exe", _started.Single().FileName);
            Assert.Equal("/v:192.168.1.20", _started.Single().ArgumentList.Single());
            Answer(null, "Cancelar");
            Sta.Call(f, "ConnectRdpSelected");
            UiHooks.Start = _ => throw new InvalidOperationException("sin mstsc");
            SelectDevice();
            Answer("x", "Aceptar");
            Sta.Call(f, "ConnectRdpSelected");
            Assert.Contains(_messages, m => m.Text.StartsWith("No se pudo abrir Escritorio remoto", StringComparison.Ordinal));
            list.SelectedIndex = -1;
            Sta.Call(f, "ConnectRdpSelected");
            Assert.Contains(_messages, m => m.Text.StartsWith("Selecciona primero", StringComparison.Ordinal));

            // conectar (RemoteSoc): la contraseña, y si el equipo no esta conectado, el error se dice
            SelectDevice();
            Answer("mala", "Aceptar");
            var connect = (Task)Sta.Call(f, "ConnectSelectedAsync")!;
            Sta.WaitFor(() => connect.IsCompleted);
            Assert.Contains(_messages, m => m.Text.StartsWith("No se pudo conectar", StringComparison.Ordinal));
            Answer(null, "Cancelar");
            connect = (Task)Sta.Call(f, "ConnectSelectedAsync")!;
            Sta.WaitFor(() => connect.IsCompleted);
            Assert.Empty(cfg.DevicePasswords);   // solo se recuerda la que ha valido

            // una recordada que ya no vale se vuelve a pedir, con la vieja puesta y sin aviso de error
            foreach (var id in (string[])["PC-1", "PC-2", "PC-3"]) cfg.DevicePasswords[id] = "vieja";
            int notices = _messages.Count;
            _dialogs.Enqueue(d =>
            {
                Assert.Contains("vieja", Sta.All<TextBox>(d).Select(t => t.Text));
                d.DialogResult = DialogResult.Cancel;
            });
            connect = (Task)Sta.Call(f, "ConnectSelectedAsync")!;
            Sta.WaitFor(() => connect.IsCompleted);
            Assert.Empty(_dialogs);
            Assert.Equal(notices, _messages.Count);

            // se enseña desde la bandeja y se pinta la lista (grupos y equipos)
            Sta.Call(f, "ShowFromTray");
            list.Refresh();
            Application.DoEvents();

            // confirmar el control y el menu de la bandeja
            Sta.Field<CheckBox>(f, "_confirmCheck").Checked = true;
            Assert.True(cfg.ConfirmAccess);
            Sta.Field<ToolStripMenuItem>(f, "_confirmMenuItem").PerformClick();
            Assert.False(cfg.ConfirmAccess);
            var tray = Sta.Field<NotifyIcon>(f, "_tray");
            tray.ContextMenuStrip!.Items[2].PerformClick();   // iniciar con Windows
            Assert.True(cfg.AutoStart);
            tray.ContextMenuStrip.Items[0].PerformClick();    // abrir
            Assert.True(f.Visible);
            // Un clic izquierdo en el icono abre la ventana; el derecho no (saca el menú).
            var click = typeof(NotifyIcon).GetMethod("OnMouseClick", BindingFlags.Instance | BindingFlags.NonPublic)!;
            f.Hide();
            click.Invoke(tray, [new MouseEventArgs(MouseButtons.Right, 1, 0, 0, 0)]);
            Assert.False(f.Visible);
            click.Invoke(tray, [new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0)]);
            Assert.True(f.Visible);

            // pedir permiso cuando alguien quiere controlar este equipo
            Answer(null, "Permitir");
            Assert.True((bool)Sta.Call(f, "AskAllow", "PC-9")!);
            Answer(null, "Denegar");
            Assert.False((bool)Sta.Call(f, "AskAllow", "")!);

            // sin sesiones no hay a quien mandar ficheros
            var send = (Task)Sta.Call(f, "SendFileToRemotesAsync")!;
            Sta.WaitFor(() => send.IsCompleted);
            Assert.Equal("Nadie está controlando este equipo", Sta.Field<Label>(f, "_sessionLabel").Text);

            // cerrar con la X esconde; «Salir» cierra de verdad
            typeof(MainForm).GetField("_reallyExit", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(f, true);
            f.Close();
        });
    }

    [Fact]
    public void Gestor_PideUsuarioContrasenaYCodigo_YCierraLaSesion()
    {
        using var dir = new TempDir();
        var users = new RemoteSocServer.UserStore(dir.File("admin.json"));
        var password = users.NewAdminPassword();
        using var server = ServerHost.Create(new Dictionary<string, string?> { ["Web:AdminFile"] = dir.File("admin.json") });
        new RemoteSoc.Client.RemoteSocApiClient(server.CreateClient()).RegisterAsync("PC-1", "Oficina", "x", "k").GetAwaiter().GetResult();
        UiHooks.CreateHttp = _ => server.CreateClient();
        Sta.Run(() =>
        {
            var cfg = Config();
            cfg.Session = "caducada";
            cfg.Server = "https://localhost";
            using var f = new MainForm(cfg) { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000), ShowInTaskbar = false };
            f.Show();
            var list = Sta.Field<ListBox>(f, "_list");
            Sta.WaitFor(() => cfg.Session.Length == 0);
            Assert.Equal("● Sin entrar", Sta.Field<Label>(f, "_statusPill").Text);
            Assert.Equal("Entra con tu usuario para ver los equipos.", Sta.Field<Label>(f, "_empty").Text);
            Assert.Empty(list.Items);

            string? copied = null;
            UiHooks.WriteClipboard = t => copied = t;
            _dialogs.Enqueue(d =>
            {
                TextBox Box(string name) => Sta.All<TextBox>(d).Single(b => b.AccessibleName == name);
                Button Named(string text) => Sta.All<Button>(d).Single(b => b.Text == text);
                Label Error() => Sta.All<Label>(d).Single(l => l.AccessibleRole == AccessibleRole.Alert);
                Assert.Equal(ServerHost.User, Box("Usuario").Text);
                Named("Entrar").PerformClick();
                Assert.Equal("Escribe el usuario y la contraseña.", Error().Text);
                Box("Contraseña").Text = "mala";
                Named("Entrar").PerformClick();
                Sta.WaitFor(() => Error().Text.StartsWith("El usuario, la contraseña", StringComparison.Ordinal));
                Sta.WaitFor(() => Named("Entrar").Enabled);
                Box("Contraseña").Text = password;
                Named("Entrar").PerformClick();
                Sta.WaitFor(() => Box("Código de 6 cifras").Visible && Named("Entrar").Enabled);
                Assert.False(Box("Contraseña").Visible);
                Assert.NotNull(Sta.All<PictureBox>(d).Single().Image);
                Named("Copiar la clave").PerformClick();
                Assert.Equal(Box("Clave").Text.Replace(" ", ""), copied);
                Named("Entrar").PerformClick();
                Assert.Equal("Escribe el código.", Error().Text);
                Box("Código de 6 cifras").Text = RemoteSocServer.Totp.Code(WebTests.FromBase32(copied!), RemoteSocServer.Totp.Step(DateTimeOffset.UtcNow));
                Named("Entrar").PerformClick();
            });
            var enter = (Task)Sta.Call(f, "SignInAsync")!;
            Sta.WaitFor(() => enter.IsCompleted);
            enter.GetAwaiter().GetResult();
            Sta.WaitFor(() => list.Items.Count == 2);   // el grupo y el equipo
            Assert.Equal((ServerHost.User, 48), (cfg.User, cfg.Session.Length));

            Answer(null, "Cerrar sesión");
            Sta.Call(f, "OpenAccount");
            Sta.WaitFor(() => list.Items.Count == 0 && cfg.Session.Length == 0);
            Answer(null, "Cancelar");   // ya sin sesión, el mismo botón pide entrar
            Sta.Call(f, "OpenAccount");
            Assert.Empty(_dialogs);
            typeof(MainForm).GetField("_reallyExit", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(f, true);
            f.Close();
        });
    }

    [Theory]
    [InlineData("RemoteSocGestor", ClientRole.Remote, ClientRole.Manager)]
    [InlineData("RemoteSocRemoto", ClientRole.Manager, ClientRole.Remote)]
    [InlineData("RemoteSocClient", ClientRole.Manager, ClientRole.Manager)]   // sin rol en el nombre, manda la configuración
    [InlineData("RemoteSoc.WindowsApp", ClientRole.Remote, ClientRole.Remote)]
    public void ElRolSaleDelNombreDelPrograma(string exe, string configured, string expected) =>
        Assert.Equal(expected, RemoteSoc.WindowsApp.Program.ResolveRole(new ClientConfig { Role = configured }, exe));

    [Fact]
    public void Tuneles_SeAbrenSeGuardanSeCierranYSeBorran()
    {
        Sta.Run(() =>
        {
            var cfg = Config();
            var device = new RemoteSoc.Protocol.DeviceInfo("PC-1", "Oficina", true, default);
            using var tunnels = new RemoteSoc.Client.TunnelManager((_, _) => throw new IOException("sin sesión"));
            bool reach = true;
            using var d = new TunnelsDialog(cfg, device, tunnels, _ => Task.FromResult(reach)) { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000) };
            d.Show();
            var boxes = Sta.All<TextBox>(d).OrderBy(b => b.AccessibleName!.StartsWith("Destino", StringComparison.Ordinal) ? 0 : 1).ToList();
            void Add(string target, string port) { boxes[0].Text = target; boxes[1].Text = port; Sta.All<Button>(d).Single(b => b.Name == "AddTunnel").PerformClick(); Application.DoEvents(); }
            Button Named(string name) => Sta.All<Button>(d).Single(b => b.Name == name);

            Add("sin puerto", ""); Add("nas:443", "70000");
            Assert.Equal(2, _messages.Count);
            Assert.Empty(cfg.Tunnels);

            reach = false; Add("nas:443", "");      // no se llega al equipo: no queda nada
            Assert.Empty(tunnels.Open);

            reach = true; Add("nas:443", "");
            var rule = Assert.Single(cfg.Tunnels);
            Assert.True(rule.LocalPort > 0);        // el puerto que tocó, para que la próxima vez sea el mismo
            Assert.Equal(rule, Assert.Single(tunnels.Open).Rule);
            Named("Use").PerformClick();
            Assert.Equal($"127.0.0.1:{rule.LocalPort}", _clipboard);

            Add("otro:80", rule.LocalPort.ToString());
            Assert.Contains(_messages, m => m.Text.Contains("ya está en uso", StringComparison.Ordinal));

            Named("Toggle").PerformClick(); Application.DoEvents();
            Assert.Empty(tunnels.Open);
            Assert.False(Named("Use").Enabled);
            Named("Toggle").PerformClick(); Application.DoEvents();
            Assert.Equal(rule, Assert.Single(tunnels.Open).Rule);
            Named("Delete").PerformClick(); Application.DoEvents();
            Assert.Empty(cfg.Tunnels);
            Assert.Empty(tunnels.Open);

            Add("pc:3389", "");
            Named("Use").PerformClick();
            Assert.Equal("mstsc.exe", _started.Single().FileName);
        });
    }

    [Fact]
    public void Gestor_ImportaLoExportadoParaEl_YPreguntaSiNoConoceAlServidor()
    {
        using var dir = new TempDir();
        using var cert = RemoteSoc.Protocol.SelfSignedCert.LoadOrCreate(dir.File("s.pfx"), "s");
        var finger = RemoteSoc.Protocol.SelfSignedCert.Fingerprint(cert);
        UiHooks.CreateHttp = _ => new HttpClient(new StubHandler(_ => new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError))) { BaseAddress = new Uri("http://remotesoc.test") };
        var (pick, write) = (UiHooks.PickFiles, UiHooks.WriteClipboard);
        var code = "";
        UiHooks.WriteClipboard = t => code = t;
        UiHooks.PickFiles = (_, _) => [dir.File("e.socconf")];
        try
        {
            Sta.Run(() =>
            {
                var cfg = Config();
                using var f = new MainForm(cfg) { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000), ShowInTaskbar = false };
                f.Show();
                void Import() { var t = f.ImportFileAsync(); Sta.WaitFor(() => t.IsCompleted); t.GetAwaiter().GetResult(); }
                f.CopyImportCode();
                Assert.Equal(cfg.ImportCode(), code);   // el mismo par de claves siempre

                File.WriteAllText(dir.File("e.socconf"), new RemoteSoc.Client.ConfigExport { DevicePasswords = { ["PC-9"] = "nueve" } }.EncryptFor(code, cert));
                Answer(null, "Cancelar");
                Import();
                Assert.Empty(cfg.DevicePasswords);
                Answer(null, "Importar");
                Import();
                Assert.Equal("nueve", cfg.DevicePasswords["PC-9"]);

                cfg.DevicePasswords.Clear();
                cfg.ServerCertSha256 = finger;   // servidor conocido: sin preguntar
                Import();
                Assert.Equal("nueve", cfg.DevicePasswords["PC-9"]);
                Assert.Empty(_dialogs);

                cfg.ImportKey = RemoteSoc.Client.ConfigSeal.NewPrivateKey();   // era para otro
                Import();
                Assert.StartsWith("Ese archivo se exportó para otro dispositivo", _messages[^1].Text, StringComparison.Ordinal);
                Sta.Field<NotifyIcon>(f, "_tray").ContextMenuStrip!.Items[^1].PerformClick();
            });
        }
        finally { (UiHooks.PickFiles, UiHooks.WriteClipboard) = (pick, write); }
    }

    [Fact]
    public void Gestor_SinServidor_DiceQueReconecta()
    {
        UiHooks.CreateHttp = _ => new HttpClient(new StubHandler(_ => new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError))) { BaseAddress = new Uri("http://remotesoc.test") };
        Sta.Run(() =>
        {
            var cfg = Config();
            cfg.Session = "abierta";   // un servidor que falla no cierra la sesión
            using var f = new MainForm(cfg) { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000), ShowInTaskbar = false };
            f.Show();
            Sta.WaitFor(() => Sta.Field<Label>(f, "_hint").Text.StartsWith("No se llega al servidor", StringComparison.Ordinal));
            Assert.Equal(("● Reconectando…", "abierta"), (Sta.Field<Label>(f, "_statusPill").Text, cfg.Session));
            var tick = (Task)Sta.Call(f, "TickAsync")!;
            Sta.WaitFor(() => tick.IsCompleted);
            Assert.Empty(Sta.Field<ListBox>(f, "_list").Items);
            Sta.Call(f, "ShowHint", "pista");
            Application.DoEvents();
            Sta.Field<NotifyIcon>(f, "_tray").ContextMenuStrip!.Items[^1].PerformClick();   // Salir
        });
    }
}

/// <summary>Menús con el aspecto común de las apps sOC (General 6.14), sin abrir ninguna ventana.</summary>
[Collection("UiHooks")]
public sealed class SocMenuTests
{
    [Fact]
    public void Cuadro_de_texto_lleva_cortar_copiar_pegar_y_seleccionar_todo()
    {
        L.Use("es");
        var (read, write) = (UiHooks.ReadClipboard, UiHooks.WriteClipboard);
        string? clipboard = null;
        UiHooks.ReadClipboard = () => clipboard;
        UiHooks.WriteClipboard = t => clipboard = t;
        try
        {
            Sta.Run(() =>
            {
                using var box = new TextBox { Text = "hola mundo" };
                using var menu = SocMenu.ForText(box);
                var opening = typeof(ToolStripDropDown).GetMethod("OnOpening", BindingFlags.Instance | BindingFlags.NonPublic)!;
                void Open() => opening.Invoke(menu, [new System.ComponentModel.CancelEventArgs()]);
                var items = menu.Items.OfType<ToolStripMenuItem>().ToList();
                Assert.Equal(["Cortar", "Copiar", "Pegar", "Seleccionar todo"], items.Select(i => i.Text));
                Assert.Equal([SocMenu.GlyphCut, SocMenu.GlyphCopy, SocMenu.GlyphPaste, SocMenu.GlyphSelectAll], items.Cast<SocMenuItem>().Select(i => i.Glyph));

                Open();   // sin seleccion ni portapapeles: solo seleccionar todo
                Assert.Equal([false, false, false, true], items.Select(i => i.Enabled));
                items[3].PerformClick();
                Assert.Equal(10, box.SelectionLength);
                Open();
                Assert.Equal([true, true, false, true], items.Select(i => i.Enabled));
                items[1].PerformClick();
                Assert.Equal("hola mundo", clipboard);
                box.Select(0, 5);
                items[0].PerformClick();
                Assert.Equal(("hola ", "mundo"), (clipboard, box.Text));
                box.Select(box.TextLength, 0);
                Open();
                Assert.True(items[2].Enabled);
                items[2].PerformClick();
                Assert.Equal("mundohola ", box.Text);

                // Contraseña oculta: ni cortar ni copiar.
                using var secret = new TextBox { Text = "clave", UseSystemPasswordChar = true };
                using var secretMenu = SocMenu.ForText(secret);
                secret.SelectAll();
                opening.Invoke(secretMenu, [new System.ComponentModel.CancelEventArgs()]);
                Assert.False(secretMenu.Items[0].Enabled);
                Assert.False(secretMenu.Items[1].Enabled);

                // Capturas en claro y oscuro, dibujadas sin enseñar el menú (solo con SOC_MENU_SHOTS=carpeta).
                if (Environment.GetEnvironmentVariable("SOC_MENU_SHOTS") is { Length: > 0 } folder)
                {
                    Directory.CreateDirectory(folder);
                    clipboard = "algo";
                    foreach (var (name, palette) in new[] { ("claro", SocMenuPalette.Light), ("oscuro", SocMenuPalette.Dark) })
                    {
                        using var sample = new TextBox { Text = "Texto de ejemplo" };
                        sample.SelectAll();
                        using var shot = SocMenu.ForText(sample);
                        shot.Renderer = new SocMenuRenderer(palette);
                        shot.BackColor = palette.Card;
                        shot.ForeColor = palette.Text;
                        opening.Invoke(shot, [new System.ComponentModel.CancelEventArgs()]);
                        _ = shot.Handle;
                        SocMenu.Measure(shot, 240);
                        typeof(ToolStripDropDown).GetMethod("AdjustSize", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(shot, null);
                        shot.PerformLayout();
                        using var bmp = new System.Drawing.Bitmap(shot.Width, shot.Height);
                        shot.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, shot.Width, shot.Height));
                        bmp.Save(Path.Combine(folder, $"RemoteSoc-{name}.png"));
                    }
                }
            });
        }
        finally
        {
            (UiHooks.ReadClipboard, UiHooks.WriteClipboard) = (read, write);
        }
    }

    [Fact]
    public void Menu_TieneElAspectoComun_YSePintaSinErrores()
    {
        Sta.Run(() =>
        {
            using var menu = SocMenu.Create();
            var open = SocMenu.Item("Abrir RemoteSoc", SocMenu.GlyphOpen);
            var check = SocMenu.Item("Confirmar cuando me controlen", SocMenu.GlyphShield);
            check.Checked = true;
            var off = SocMenu.Item("Desactivado", SocMenu.GlyphMove, danger: true);
            off.Enabled = false;
            var sub = SocMenu.Item("Submenú", SocMenu.GlyphQuality);
            sub.DropDownItems.Add(SocMenu.Item("Dentro", SocMenu.GlyphMonitor));
            menu.Items.AddRange(new ToolStripItem[] { open, check, SocMenu.Separator(), off, sub });

            Assert.Same(SocMenu.Renderer, menu.Renderer);
            Assert.False(menu.DropShadowEnabled);
            Assert.False(menu.ShowImageMargin);
            Assert.Same(SocMenu.Renderer, sub.DropDown.Renderer);

            // Lo que hace el menú al abrirse, pero sin enseñarlo: ventana creada, medida y tamaño.
            _ = menu.Handle;
            SocMenu.Measure(menu, 240);
            typeof(ToolStripDropDown).GetMethod("AdjustSize", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(menu, null);
            menu.PerformLayout();
            Assert.Equal(new Padding(5), menu.Padding);
            Assert.True(menu.Width >= 240, $"ancho {menu.Width}");
            Assert.All(menu.Items.OfType<ToolStripMenuItem>(), i => Assert.Equal(32, i.Height));
            Assert.Equal(9, menu.Items[2].Height);
            var row = SocMenuRenderer.Row(check);
            Assert.Equal(menu.Width - 10, row.Width);
            Assert.Equal(5, check.Bounds.X + row.X);
            Assert.All(menu.Items.OfType<ToolStripMenuItem>(), i => Assert.True(i.Bounds.Right >= menu.Width - 5, $"{i.Text}: {i.Bounds} en {menu.Width}"));

            // Pinta el menú (contenedor, elementos, marca, flecha, separador) en un mapa de bits.
            open.Select();
            using var bmp = new Bitmap(menu.Width, menu.Height);
            menu.DrawToBitmap(bmp, new Rectangle(Point.Empty, bmp.Size));
            Assert.Equal(SocMenu.Renderer.Palette.Card.ToArgb(), bmp.GetPixel(menu.Width / 2, menu.Height - 3).ToArgb());
            if (Environment.GetEnvironmentVariable("REMOTESOC_MENU_PNG") is { Length: > 0 } png)
                bmp.Save(png);
        });
    }

    [Fact]
    public void Paleta_ClaraYOscura_ComoScreenShare()
    {
        Assert.Equal(Color.FromArgb(0xFF, 0xFF, 0xFF).ToArgb(), SocMenuPalette.Light.Card.ToArgb());
        Assert.Equal(Color.FromArgb(0xE4, 0xE1, 0xFF).ToArgb(), SocMenuPalette.Light.Selection.ToArgb());
        Assert.Equal(Color.FromArgb(0x20, 0x1F, 0x27).ToArgb(), SocMenuPalette.Dark.Card.ToArgb());
        Assert.Equal(Color.FromArgb(0xA9, 0xA3, 0xFF).ToArgb(), SocMenuPalette.Dark.Accent.ToArgb());
        Assert.Equal(SocMenuPalette.Light.Danger, SocMenuPalette.Dark.Danger);
    }
}

[CollectionDefinition("UiHooks", DisableParallelization = true)]
public sealed class UiHooksCollection;
