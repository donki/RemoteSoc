using System.Runtime.InteropServices;
using RemoteSoc.Client;
using RemoteSoc.Protocol;

namespace RemoteSoc.WindowsApp;

/// <summary>
/// Cliente RemoteSoc en modo REMOTO: este equipo solo se ofrece para ser controlado. Se registra en
/// el servidor y acepta el control entrante, pero —a diferencia del gestor (<see cref="MainForm"/>)—
/// NO hace login del API ni recibe la lista de los demás equipos conectados. La ventana muestra su
/// propia identidad (ID + contraseña de conexión) y el estado, y vive en la bandeja del sistema.
/// </summary>
public sealed class RemoteForm : ChromeForm
{
    private readonly ClientConfig _cfg;
    private readonly CancellationTokenSource _cts = new();
    private readonly Label _statusPill;
    private ClipboardBridge? _clip;

    private Label _sessionLabel = null!;
    private readonly Label _hint = new();
    private CheckBox _confirmCheck = null!;
    private ToolStripMenuItem _confirmMenuItem = null!;
    private bool _confirmAccess;

    private readonly List<SessionHost> _hosts = [];

    private NotifyIcon _tray = null!;
    private bool _reallyExit;
    private bool _hiddenOnce;

    // Como agente del servicio (cuenta del sistema): sin ventana ni menú, solo el icono que avisa.
    private readonly bool _service;

    /// <summary>Se cierra porque ha puesto una versión nueva.</summary>
    internal bool Updated { get; private set; }

    public RemoteForm(ClientConfig cfg) : this(cfg, service: false) { }

    internal RemoteForm(ClientConfig cfg, bool service)
    {
        _cfg = cfg;
        _service = service;
        SetTitle(L.T("RemoteSoc remoto: {0}", _cfg.Alias), "RemoteSoc");
        ClientSize = new Size(460, 440);
        MinimumSize = new Size(420, 420);
        _confirmAccess = _cfg.ConfirmAccess;
        _statusPill = AddCaptionStatus();
        AddCaptionButton(Glyphs.Settings, L.T("Ajustes"), (_, _) => OpenSettings(), "Settings");
        AddCaptionButton(Glyphs.Cloud, L.T("Configuración en la nube"), (_, _) => OpenCloud(), "Cloud");
        AddCaptionButton(Glyphs.News, L.T("Novedades"), (_, _) => NewsDialog.Open(), "News");
        SetPill(false);

        BuildContent();
        BuildTray();

        Load += async (_, _) => await StartAsync();
        Shown += (_, _) => { if (!_hiddenOnce) { _hiddenOnce = true; HideToTray(); } };
        FormClosing += OnFormClosing;
    }

    protected override void SetVisibleCore(bool value)
    {
        if (!_service) { base.SetVisibleCore(value); return; }
        if (!IsHandleCreated) { CreateHandle(); _ = StartAsync(); }
        base.SetVisibleCore(false);
    }

    private void BuildContent()
    {
        var content = new Panel { Dock = DockStyle.Fill, BackColor = Colors.PageBackground, Padding = new Padding(16, 6, 16, 10) };

        // Identidad de este equipo: nombre, grupo, ID y si tiene contraseña de conexión.
        var card = new Card { Dock = DockStyle.Top, Height = 176 };
        card.Controls.Add(Row(L.T("Contraseña de conexión"), L.T("Se ve en Ajustes")));
        card.Controls.Add(Row(L.T("ID de este equipo"), _cfg.DeviceId));
        card.Controls.Add(Row(L.T("Grupo"), string.IsNullOrWhiteSpace(_cfg.Group) ? L.T("Sin grupo") : _cfg.Group));
        card.Controls.Add(new Label { Dock = DockStyle.Top, Height = 32, Text = _cfg.Alias, Font = Theme.Title, ForeColor = Colors.PrimaryText,
            BackColor = Color.Transparent, AutoEllipsis = true, UseMnemonic = false });

        _confirmCheck = new CheckBox { Dock = DockStyle.Top, Height = 40, Text = L.T("Pedir confirmación cuando alguien controle este equipo"),
            ForeColor = Colors.TextPrimary, Checked = _confirmAccess };
        _confirmCheck.CheckedChanged += (_, _) => SetConfirmAccess(_confirmCheck.Checked);
        _sessionLabel = new Label { Dock = DockStyle.Top, Height = 32, TextAlign = ContentAlignment.MiddleLeft };

        content.Controls.Add(_sessionLabel);
        content.Controls.Add(_confirmCheck);
        content.Controls.Add(card);
        content.Controls.Add(SectionLabel(L.T("Este equipo se puede controlar en remoto")));
        content.Controls.Add(Footer(_hint));
        Controls.Add(content);
        content.BringToFront();

        UpdateSessionsUi();
    }

    private static Panel Row(string caption, string value)
    {
        var p = new Panel { Dock = DockStyle.Top, Height = 38, BackColor = Color.Transparent };
        p.Controls.Add(new Label { Dock = DockStyle.Fill, Text = value, Font = Theme.Strong, ForeColor = Colors.TextPrimary,
            TextAlign = ContentAlignment.MiddleRight, AutoEllipsis = true, UseMnemonic = false });
        p.Controls.Add(new Label { Dock = DockStyle.Left, Width = 170, Text = caption, ForeColor = Colors.TextSecondary, TextAlign = ContentAlignment.MiddleLeft });
        return p;
    }

    private async Task StartAsync()
    {
        FileLog.Info("Remoto iniciando: solo agente (sin lista de dispositivos)");
        if (!_service) AutoStart.Apply(_cfg.AutoStart);

        var http = UiHooks.CreateHttp(_cfg);
        var api = new RemoteSocApiClient(http);

        _clip = new ClipboardBridge(this);
        _clip.LocalTextCopied += t => { lock (_hosts) foreach (var h in _hosts) _ = h.SendClipboardAsync(t, _cts.Token); };

        var agent = new DeviceAgent(api, _cfg.DeviceId, _cfg.Alias, _cfg.ConnectionPassword, AgentIdentity.Fingerprint)
        {
            Group = _cfg.Group,
            Kind = ClientKind.Remote,
            RelayHostOverride = string.IsNullOrWhiteSpace(_cfg.RelayHost) ? null : _cfg.RelayHost,
            RelayPortOverride = _cfg.RelayPort,
        };
        agent.SessionAccepted += OnSessionAcceptedAsync;
        agent.ConnectivityChanged += connected => { if (IsHandleCreated) BeginInvoke(() => SetPill(connected)); };
        _ = Task.Run(() => agent.RunAsync(_cts.Token));

        _ = Task.Run(() => UpdateLoopAsync(api, _cts.Token));
        await Task.CompletedTask;
    }

    private void SetPill(bool connected) => ShowConnected(_statusPill, connected);

    private async Task OnSessionAcceptedAsync(RelayConnection relay, SessionTicket ticket)
    {
        if (ticket.Mode == SessionMode.Tunnel) { await ServeTunnelAsync(_cfg, relay, ticket, UpdateSessionsUi, _cts.Token); return; }
        if (_confirmAccess)
        {
            bool allow = (bool)Invoke(new Func<bool>(() => AskAllow(ticket.Peer)))!;
            if (!allow) { FileLog.Info($"Control entrante DENEGADO por el usuario ('{ticket.Peer}', sesión {ticket.SessionId})"); relay.Dispose(); return; }
        }

        var host = _service
            ? new SessionHost { SessionKey = ticket.SessionKey, Unattended = true, DownloadDir = Path.Combine(ClientConfig.AppDir, "Recibidos") }
            : new SessionHost { SessionKey = ticket.SessionKey };
        if (_service) BeginInvoke(() => _tray.ShowBalloonTip(3000, "RemoteSoc Connection", L.T("«{0}» está controlando este equipo.", ticket.Peer), ToolTipIcon.Info));
        host.ClipboardReceived += t => _clip?.ApplyRemoteText(t);
        host.FileReceived += p => { if (IsHandleCreated) BeginInvoke(() => _hint.Text = L.T("Archivo recibido: {0}", p)); };
        lock (_hosts) _hosts.Add(host);
        UpdateSessionsUi();
        FileLog.Info($"Control entrante ACEPTADO de '{ticket.Peer}' (sesión {ticket.SessionId})");
        try { await host.RunAsync(relay.Stream, _cts.Token); }
        catch (Exception ex) { FileLog.Warn($"Sesión con '{ticket.Peer}' terminó con error", ex); }
        finally { lock (_hosts) _hosts.Remove(host); UpdateSessionsUi(); relay.Dispose(); FileLog.Info($"Control entrante de '{ticket.Peer}' finalizado (sesión {ticket.SessionId})"); }
    }

    private void UpdateSessionsUi()
    {
        void Apply()
        {
            int n;
            lock (_hosts) n = _hosts.Count;
            if (n == 0)
            {
                _sessionLabel.Text = TunnelText() ?? L.T("Nadie está controlando este equipo");
                _sessionLabel.ForeColor = TunnelText() is null ? Colors.TextSecondary : Theme.Success;
            }
            else
            {
                _sessionLabel.Text = n == 1 ? L.T("Te están controlando (1 sesión)") : L.T("Te están controlando ({0} sesiones)", n);
                _sessionLabel.ForeColor = Theme.Success;
            }
        }
        if (IsHandleCreated) BeginInvoke(Apply); else Apply();
    }

    // --- Autoactualización (igual que el gestor: el remoto también se actualiza solo) ---
    private async Task UpdateLoopAsync(RemoteSocApiClient api, CancellationToken ct)
    {
        int seed = _cfg.DeviceId.GetHashCode();
        var rnd = new Random(seed);
        try { await Task.Delay(TimeSpan.FromSeconds(15 + rnd.Next(0, 90)), ct); } catch { return; }

        while (!ct.IsCancellationRequested)
        {
            TimeSpan nextWait = TimeSpan.FromHours(6);
            try
            {
                var upd = new UpdateClient(api, "windows");
                var m = await upd.CheckAsync(ct);
                if (m is { UpdateAvailable: true } && !string.IsNullOrEmpty(m.Sha256))
                {
                    FileLog.Info($"Actualización disponible v{m.LatestVersion}; descargando…");
                    var dir = Path.Combine(Path.GetTempPath(), "remotesoc_update");
                    Directory.CreateDirectory(dir);
                    var dest = Path.Combine(dir, m.FileName);
                    if (await upd.DownloadWithRolloutAsync(m, dest, seed, ct: ct))
                    {
                        FileLog.Info($"Instalando actualización v{m.LatestVersion} y reiniciando");
                        if (_service) { WindowsUpdater.ReplaceInPlace(dest); Updated = true; }
                        else WindowsUpdater.InstallAndRestart(dest);
                        if (IsHandleCreated) BeginInvoke(() => { _reallyExit = true; Close(); });
                        return;
                    }
                }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { nextWait = TimeSpan.FromMinutes(30); FileLog.Warn("Fallo en la comprobación/descarga de actualización", ex); }

            try { await Task.Delay(nextWait, ct); } catch { return; }
        }
    }

    // --- Bandeja, confirmación y cierre (idénticos en espíritu al gestor) ---

    private void BuildTray()
    {
        if (_service)
        {
            // Este icono es de un proceso del sistema: avisa de que el equipo se puede controlar, y nada más.
            AllowTaskbarCreated();
            _tray = new NotifyIcon { Icon = Icon ?? System.Drawing.SystemIcons.Application, Text = "RemoteSoc Connection" + L.T(" (servicio)"), Visible = true };
            _confirmMenuItem = new ToolStripMenuItem();
            return;
        }

        // Menú de la bandeja con el aspecto común de las apps sOC (General 6.14).
        var menu = SocMenu.Create();
        menu.Items.Add(SocMenu.Item(L.T("Abrir RemoteSoc"), SocMenu.GlyphOpen, (_, _) => ShowFromTray()));

        _confirmMenuItem = SocMenu.Item(L.T("Confirmar cuando me controlen"), SocMenu.GlyphShield,
            (_, _) => SetConfirmAccess(!_confirmAccess));
        _confirmMenuItem.Checked = _confirmAccess;
        menu.Items.Add(_confirmMenuItem);

        var autoItem = SocMenu.Item(L.T("Iniciar con Windows"), SocMenu.GlyphStartup);
        autoItem.Checked = _cfg.AutoStart;
        autoItem.Click += (_, _) => { autoItem.Checked = !autoItem.Checked; SetAutoStart(autoItem.Checked); };
        menu.Items.Add(autoItem);

        menu.Items.Add(SocMenu.Item(L.T("Funcionar también sin sesión iniciada"), Glyphs.Remote, (_, _) => AgentServiceSetup.Elevate(AgentServiceSetup.InstallArg)));

        menu.Items.Add(SocMenu.Separator());
        menu.Items.Add(SocMenu.Item(L.T("Ajustes"), Glyphs.Settings, (_, _) => OpenSettings()));
        menu.Items.Add(SocMenu.Item(L.T("Configuración en la nube"), Glyphs.Cloud, (_, _) => OpenCloud()));
        menu.Items.Add(SocMenu.Item(L.T("Novedades"), Glyphs.News, (_, _) => NewsDialog.Open()));
        menu.Items.Add(SocMenu.Separator());
        menu.Items.Add(SocMenu.Item(L.T("Salir"), SocMenu.GlyphExit, (_, _) => { _reallyExit = true; Close(); }));

        _tray = new NotifyIcon
        {
            Icon = Icon ?? System.Drawing.SystemIcons.Application,
            Text = "RemoteSoc Connection" + L.T(" (remoto)"),
            Visible = true,
            ContextMenuStrip = menu,
        };
        // Clic izquierdo = abrir (General 6.14); el derecho saca el menú.
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowFromTray(); };
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll")] private static extern bool ChangeWindowMessageFilter(uint message, uint action);

    // El agente arranca antes que el escritorio del usuario: cuando este aparece avisa con un mensaje y el
    // icono se vuelve a poner. Windows no deja pasar ese mensaje a un proceso del sistema si no se pide.
    private static void AllowTaskbarCreated() => ChangeWindowMessageFilter(RegisterWindowMessageW("TaskbarCreated"), 1);

    private void ShowFromTray()
    {
        Show();
        ShowInTaskbar = true;
        WindowState = FormWindowState.Normal;
        Activate();
        BringToFront();
        if (UiHooks.DialogShown is null) NewsDialog.ShowIfNew(_cfg);
    }

    private void OpenSettings() => EditSettings(_cfg, () => { _reallyExit = true; Close(); });
    private void OpenCloud() => EditCloud(_cfg, () => { _reallyExit = true; Close(); });

    private void HideToTray()
    {
        Hide();
        ShowInTaskbar = false;
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (!_reallyExit && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            HideToTray();
            _tray.ShowBalloonTip(1500, "RemoteSoc Connection", L.T("Sigue activo en la bandeja del sistema."), ToolTipIcon.Info);
            return;
        }
        _cts.Cancel();
        _clip?.Dispose();
        if (_tray is not null) { _tray.Visible = false; _tray.Dispose(); }
    }

    private void SetConfirmAccess(bool value)
    {
        _confirmAccess = value;
        _cfg.ConfirmAccess = value;
        _cfg.Save();
        if (_confirmCheck.Checked != value) _confirmCheck.Checked = value;
        _confirmMenuItem.Checked = value;
    }

    private void SetAutoStart(bool value)
    {
        _cfg.AutoStart = value;
        _cfg.Save();
        AutoStart.Apply(value);
    }
}
