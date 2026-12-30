using System.Runtime.InteropServices;
using RemoteSoc.Client;
using RemoteSoc.Protocol;

namespace RemoteSoc.WindowsApp;

/// <summary>
/// Ventana principal del cliente RemoteSoc. El mismo binario hace de agente (control desatendido)
/// y de controlador (lista de equipos + abrir <see cref="ViewerForm"/>). Conexión al servidor
/// automática y resiliente (sin botones, con reconexión). Cromo y tema vía <see cref="ChromeForm"/>.
/// </summary>
public sealed class MainForm : ChromeForm
{
    private readonly ClientConfig _cfg;
    private readonly CancellationTokenSource _cts = new();
    private readonly Label _statusPill;
    private readonly ListBox _list = new();
    private readonly Label _hint = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 3000 };

    private HttpClient? _http;
    private RemoteSocApiClient? _api;
    private List<DeviceInfo> _devices = [];
    private bool _needsSignIn;   // no hay sesión o ha caducado: hasta entrar no se pregunta nada al servidor
    private ClipboardBridge? _clip;
    private readonly TunnelManager _tunnels;

    private static readonly string NoGroup = L.T("Sin grupo");
    // Filas visibles en la lista: cabeceras de grupo intercaladas con dispositivos.
    private abstract record Row;
    private sealed record GroupRow(string Name, int Count) : Row;
    private sealed record DeviceRow(DeviceInfo Device) : Row;
    private List<Row> _rows = [];
    private string? _selectedDeviceId; // se conserva la selección entre refrescos
    private ContextMenuStrip _deviceMenu = null!;
    private ToolStripItem _controlItem = null!, _rdpItem = null!;

    private sealed record ActiveSession(SessionHost Host, string Peer);
    private readonly List<ActiveSession> _hosts = [];
    private Label _sessionLabel = null!;
    private SocButton _sendFileBtn = null!;
    private SocButton _connectBtn = null!, _rdpBtn = null!, _moveBtn = null!, _tunnelBtn = null!;
    private readonly Label _empty = new();
    private SocButton _signInBtn = null!;
    private ToolStripMenuItem _signOutItem = null!;

    private NotifyIcon _tray = null!;
    private CheckBox _confirmCheck = null!;
    private ToolStripMenuItem _confirmMenuItem = null!;
    private bool _confirmAccess;
    private bool _reallyExit;
    private bool _hiddenOnce;

    public MainForm(ClientConfig cfg)
    {
        _cfg = cfg;
        _tunnels = new TunnelManager(ConnectTunnelAsync);
        _tunnels.Failed += (f, _) => ShowHint(L.T("Túnel: no se ha podido llegar a {0}:{1}.", f.Rule.Host, f.Rule.Port));
        SetTitle(L.T("RemoteSoc gestor: {0}", _cfg.Alias), "RemoteSoc");
        ClientSize = new Size(460, 640);
        MinimumSize = new Size(420, 480);
        _confirmAccess = _cfg.ConfirmAccess;
        _statusPill = AddCaptionStatus();
        AddCaptionButton(Glyphs.Settings, L.T("Ajustes"), (_, _) => OpenSettings(), "Settings");
        AddCaptionButton(Glyphs.Cloud, L.T("Configuración en la nube"), (_, _) => OpenCloud(), "Cloud");
        AddCaptionButton(SocMenu.GlyphUser, L.T("Mi usuario"), (_, _) => OpenAccount(), "Account");
        AddCaptionButton(Glyphs.Info, L.T("Acerca de RemoteSoc"), (_, _) => OpenAbout(), "About");
        SetPill(false);

        BuildContent();
        BuildTray();

        _list.DoubleClick += async (_, _) => { if (SelectedDevice()?.Kind == ClientKind.Gateway) OpenTunnels(); else await ConnectSelectedAsync(); };
        _timer.Tick += async (_, _) => await TickAsync();
        Load += async (_, _) => await StartAsync();
        // Arranca minimizado al área de notificaciones.
        Shown += (_, _) => { if (!_hiddenOnce) { _hiddenOnce = true; HideToTray(); } };
        FormClosing += OnFormClosing;
    }

    private static string DefaultHint => L.T("Doble clic: controlar. Clic derecho: más opciones.");

    private void BuildContent()
    {
        var content = new Panel { Dock = DockStyle.Fill, BackColor = Colors.PageBackground, Padding = new Padding(16, 6, 16, 10) };

        _list.Dock = DockStyle.Fill;
        _list.BorderStyle = BorderStyle.None;
        _list.BackColor = Colors.CardBackground;
        _list.ForeColor = Colors.TextPrimary;
        _list.IntegralHeight = false;
        _list.DrawMode = DrawMode.OwnerDrawVariable; // cabeceras de grupo + dispositivos, alturas distintas
        _list.DrawItem += DrawRowItem;
        _list.MeasureItem += MeasureRowItem;
        _list.MouseDown += OnListMouseDown;
        _list.SelectedIndexChanged += (_, _) => UpdateActions();
        _empty.Text = L.T("No hay ningún equipo conectado.");
        _empty.Dock = DockStyle.Top;
        _empty.Height = 48;
        _empty.TextAlign = ContentAlignment.MiddleCenter;
        _empty.ForeColor = Colors.TextSecondary;
        _empty.BackColor = Colors.CardBackground;
        var listCard = new Card { Dock = DockStyle.Fill, Padding = new Padding(8) };
        _signInBtn = new SocButton(SocMenu.GlyphUser, L.T("Entrar")) { Name = "SignIn", Visible = false };
        _signInBtn.Click += async (_, _) => await SignInAsync();
        var signIn = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, BackColor = Colors.CardBackground };
        signIn.Controls.Add(_signInBtn);
        signIn.SizeChanged += (_, _) => _signInBtn.Margin = new Padding(Math.Max(0, (signIn.Width - _signInBtn.Width) / 2), 0, 0, 0);
        listCard.Controls.Add(_list);
        listCard.Controls.Add(signIn);
        listCard.Controls.Add(_empty);

        BuildDeviceMenu();

        // Acciones del equipo elegido.
        var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 52, Padding = new Padding(0, 8, 0, 8), WrapContents = false };
        _connectBtn = new SocButton(Glyphs.Remote, L.T("Controlar")) { Name = "Connect" };
        _connectBtn.Click += async (_, _) => await ConnectSelectedAsync();
        _rdpBtn = new SocButton(SocMenu.GlyphRdp, kind: ButtonKind.Outline, tip: L.T("Escritorio remoto (RDP)")) { Name = "Rdp", Margin = new Padding(8, 0, 0, 0) };
        _rdpBtn.Click += (_, _) => ConnectRdpSelected();
        _moveBtn = new SocButton(SocMenu.GlyphMove, kind: ButtonKind.Outline, tip: L.T("Mover a grupo…")) { Name = "Move", Margin = new Padding(8, 0, 0, 0) };
        _moveBtn.Click += async (_, _) => await MoveSelectedToGroupAsync();
        _connectBtn.Margin = Padding.Empty;
        _tunnelBtn = new SocButton(SocMenu.GlyphTunnel, kind: ButtonKind.Outline, tip: L.T("Túneles…")) { Name = "Tunnels", Margin = new Padding(8, 0, 0, 0) };
        _tunnelBtn.Click += (_, _) => OpenTunnels();
        var keysBtn = new SocButton(SocMenu.GlyphKey, kind: ButtonKind.Outline, tip: L.T("Contraseñas de los equipos…")) { Name = "Passwords", Margin = new Padding(8, 0, 0, 0) };
        keysBtn.Click += (_, _) =>
        {
            var menu = SocMenu.Create();
            menu.Items.Add(SocMenu.Item(L.T("Traer las del servidor"), Glyphs.Download, async (_, _) => await FetchPasswordsAsync()));
            menu.Items.Add(SocMenu.Item(L.T("Importar un archivo…"), SocMenu.GlyphOpen, async (_, _) => await ImportFileAsync()));
            menu.Items.Add(SocMenu.Item(L.T("Copiar el código de este dispositivo"), SocMenu.GlyphCopy, (_, _) => CopyImportCode()));
            menu.Show(keysBtn, new Point(0, keysBtn.Height));
        };
        actions.Controls.AddRange([_connectBtn, _rdpBtn, _tunnelBtn, _moveBtn, keysBtn]);

        // Este equipo: quién lo controla, enviarle un archivo y pedir confirmación.
        var mine = new Card { Dock = DockStyle.Bottom, Height = 92, Padding = new Padding(14, 8, 10, 8) };
        _sessionLabel = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, BackColor = Color.Transparent, AutoEllipsis = true, UseMnemonic = false };
        _sendFileBtn = new SocButton(Glyphs.SendFile, kind: ButtonKind.Ghost, tip: L.T("Enviar archivo a los equipos remotos conectados")) { Name = "SendFile", Dock = DockStyle.Right, Enabled = false };
        _sendFileBtn.Click += async (_, _) => await SendFileToRemotesAsync();
        _confirmCheck = new CheckBox { Dock = DockStyle.Bottom, Height = 32, Text = L.T("Pedir confirmación cuando alguien controle este equipo"),
            ForeColor = Colors.TextPrimary, BackColor = Color.Transparent, Checked = _confirmAccess };
        _confirmCheck.CheckedChanged += (_, _) => SetConfirmAccess(_confirmCheck.Checked);
        mine.Controls.Add(_sessionLabel);
        mine.Controls.Add(_sendFileBtn);
        mine.Controls.Add(_confirmCheck);

        var mineTitle = SectionLabel(L.T("Este equipo"));
        mineTitle.Dock = DockStyle.Bottom;
        _hint.Text = DefaultHint;

        // Orden de acople: el que llena va primero (al fondo) y ocupa el hueco que dejan los demás.
        content.Controls.Add(listCard);
        content.Controls.Add(SectionLabel(L.T("Equipos por grupo")));
        content.Controls.Add(actions);
        content.Controls.Add(mineTitle);
        content.Controls.Add(mine);
        content.Controls.Add(Footer(_hint));
        Controls.Add(content);
        content.BringToFront();   // la cabecera se acopla antes

        UpdateSessionsUi();
        UpdateActions();
    }

    private void UpdateActions()
    {
        var d = SelectedDevice();
        _tunnelBtn.Enabled = _moveBtn.Enabled = d is not null;
        // El propio servidor solo presta su red: no hay pantalla que controlar.
        _connectBtn.Enabled = _rdpBtn.Enabled = _controlItem.Enabled = _rdpItem.Enabled = d is not null && d.Kind != ClientKind.Gateway;
    }

    private void MeasureRowItem(object? sender, MeasureItemEventArgs e) =>
        e.ItemHeight = LogicalToDeviceUnits(e.Index >= 0 && e.Index < _rows.Count && _rows[e.Index] is GroupRow ? 30 : 56);

    private void DrawRowItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _rows.Count) return;
        var g = e.Graphics;
        var r = e.Bounds;
        int U(int px) => LogicalToDeviceUnits(px);
        const TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
        using (var bg = new SolidBrush(Colors.CardBackground)) g.FillRectangle(bg, r);

        if (_rows[e.Index] is GroupRow grp)
        {
            TextRenderer.DrawText(g, $"{grp.Name}  ·  {grp.Count}", Theme.Section,
                Rectangle.FromLTRB(r.Left + U(10), r.Top, r.Right - U(10), r.Bottom), Colors.PrimaryText, Colors.CardBackground, flags);
            return;
        }

        var d = ((DeviceRow)_rows[e.Index]).Device;
        var back = (e.State & DrawItemState.Selected) != 0 ? Colors.SelectionSurface : Colors.CardBackground;
        if (back != Colors.CardBackground)
            Theme.FillRound(g, new RectangleF(r.Left + 2, r.Top + 2, r.Width - 4, r.Height - 4), U(8), back);
        TextRenderer.DrawText(g, d.Kind switch { ClientKind.Manager => Glyphs.Remote, ClientKind.Gateway => SocMenu.GlyphTunnel, _ => Glyphs.Computer }, Theme.Icons,
            new Rectangle(r.Left + U(14), r.Top, U(20), r.Height), Colors.PrimaryText, back, flags);
        int left = r.Left + U(46), right = r.Right - U(30);
        TextRenderer.DrawText(g, d.Kind switch { ClientKind.Manager => L.T("{0} (gestor)", d.Alias), ClientKind.Gateway => L.T("{0} (red del servidor)", d.Alias), _ => d.Alias }, Theme.Strong,
            Rectangle.FromLTRB(left, r.Top + U(8), right, r.Top + U(29)), Colors.TextPrimary, back, flags);
        TextRenderer.DrawText(g, d.Address.Length > 0 ? $"{d.DeviceId}  ·  {d.Address}" : d.DeviceId, Theme.Hint,
            Rectangle.FromLTRB(left, r.Top + U(29), right, r.Top + U(48)), Colors.TextSecondary, back, flags);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var dot = new SolidBrush(d.Online ? Theme.Success : Theme.Neutral);
        g.FillEllipse(dot, r.Right - U(24), r.Top + r.Height / 2 - U(4), U(8), U(8));
    }

    // --- Errores en palabras del usuario (lo técnico va al log) ---

    internal static string LoginError(Exception ex) => (ex as HttpRequestException)?.StatusCode switch
    {
        System.Net.HttpStatusCode.Unauthorized => L.T("Tu sesión se ha cerrado. Entra otra vez."),
        System.Net.HttpStatusCode.TooManyRequests => L.T("Demasiados intentos con claves erróneas. Espera cinco minutos."),
        _ => L.T("No se llega al servidor. Comprueba la red y la dirección en Ajustes."),
    };

    internal static string ConnectError(Exception ex) => (ex as HttpRequestException)?.StatusCode switch
    {
        System.Net.HttpStatusCode.Unauthorized => L.T("Tu sesión se ha cerrado. Entra otra vez."),
        System.Net.HttpStatusCode.Forbidden => L.T("No se pudo conectar: la contraseña de conexión no es correcta o el equipo se ha desconectado."),
        System.Net.HttpStatusCode.TooManyRequests => L.T("Demasiados intentos con claves erróneas. Espera cinco minutos."),
        _ => L.T("No se pudo conectar: no se llega al servidor. Comprueba la red e inténtalo otra vez."),
    };

    private void BuildDeviceMenu()
    {
        // Menú con el aspecto común de las apps sOC (General 6.14).
        _deviceMenu = SocMenu.Create();
        _controlItem = SocMenu.Item(L.T("Controlar"), SocMenu.GlyphConnect, async (_, _) => await ConnectSelectedAsync());
        _rdpItem = SocMenu.Item(L.T("Escritorio remoto (RDP)"), SocMenu.GlyphRdp, (_, _) => ConnectRdpSelected());
        _deviceMenu.Items.AddRange([_controlItem, _rdpItem]);
        _deviceMenu.Items.Add(SocMenu.Item(L.T("Túneles…"), SocMenu.GlyphTunnel, (_, _) => OpenTunnels()));
        _deviceMenu.Items.Add(SocMenu.Separator());
        _deviceMenu.Items.Add(SocMenu.Item(L.T("Mover a grupo…"), SocMenu.GlyphMove, async (_, _) => await MoveSelectedToGroupAsync()));
    }

    // Abre el cliente de Escritorio remoto de Windows (mstsc.exe) contra el equipo seleccionado.
    // La dirección por defecto es el ID (nombre de máquina); el usuario puede corregirla (IP/host).
    private void ConnectRdpSelected()
    {
        var d = SelectedDevice();
        if (d is null)
        {
            UiHooks.Message(L.T("Selecciona primero un equipo de la lista."), "RemoteSoc", MessageBoxIcon.Information);
            return;
        }
        var addr = InputBox.ShowText(L.T("Escritorio remoto (RDP)"),
            L.T("Dirección o nombre del equipo «{0}»:", d.Alias),
            string.IsNullOrWhiteSpace(d.Address) ? d.DeviceId : d.Address);
        if (string.IsNullOrWhiteSpace(addr)) return;
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("mstsc.exe") { UseShellExecute = true };
            psi.ArgumentList.Add($"/v:{addr.Trim()}");
            UiHooks.Start(psi);
            FileLog.Info($"Escritorio remoto (RDP) lanzado contra '{addr.Trim()}' (equipo '{d.Alias}')");
        }
        catch (Exception ex)
        {
            FileLog.Error($"No se pudo abrir Escritorio remoto contra '{addr.Trim()}'", ex);
            UiHooks.Message(L.T("No se pudo abrir Escritorio remoto. Comprueba que está instalado en este equipo."), "RemoteSoc", MessageBoxIcon.Warning);
        }
    }

    // Selecciona la fila bajo el cursor; con el botón derecho, sobre un dispositivo, abre el menú.
    private void OnListMouseDown(object? sender, MouseEventArgs e)
    {
        int i = _list.IndexFromPoint(e.Location);
        if (i < 0 || i >= _rows.Count) return;
        if (_rows[i] is not DeviceRow) return; // las cabeceras de grupo no se seleccionan
        _list.SelectedIndex = i;
        if (e.Button == MouseButtons.Right)
            _deviceMenu.Show(_list, e.Location);
    }

    private DeviceInfo? SelectedDevice()
    {
        int i = _list.SelectedIndex;
        return i >= 0 && i < _rows.Count && _rows[i] is DeviceRow dr ? dr.Device : null;
    }

    // Reconstruye las filas (grupos ordenados alfabéticamente, "Sin grupo" al final; dispositivos
    // por alias) conservando la selección por DeviceId.
    private void RebuildRows()
    {
        var groups = _devices
            .GroupBy(d => string.IsNullOrWhiteSpace(d.Group) ? NoGroup : d.Group.Trim())
            .OrderBy(g => g.Key == NoGroup ? 1 : 0)
            .ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase);

        var rows = new List<Row>();
        foreach (var grp in groups)
        {
            var devs = grp.OrderBy(d => d.Alias, StringComparer.CurrentCultureIgnoreCase).ToList();
            rows.Add(new GroupRow(grp.Key, devs.Count));
            foreach (var d in devs) rows.Add(new DeviceRow(d));
        }
        // Sin cambios no se rehace la lista: parpadeaba y perdía el desplazamiento cada tres segundos.
        // LastSeen cambia siempre y no se enseña.
        static object Shown(Row r) => r is DeviceRow d ? d.Device with { LastSeen = default } : r;
        if (rows.Select(Shown).SequenceEqual(_rows.Select(Shown))) return;
        _rows = rows;

        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var _ in _rows) _list.Items.Add(string.Empty);
        // Restaura la selección sobre el mismo dispositivo si sigue presente.
        int sel = _selectedDeviceId is null ? -1
            : _rows.FindIndex(r => r is DeviceRow dr && dr.Device.DeviceId == _selectedDeviceId);
        _list.SelectedIndex = sel;
        _list.EndUpdate();
        _empty.Visible = _rows.Count == 0;
        UpdateActions();
    }

    private async Task MoveSelectedToGroupAsync()
    {
        if (_api is null) return;
        var d = SelectedDevice();
        if (d is null) return;
        var current = string.IsNullOrWhiteSpace(d.Group) ? "" : d.Group;
        var group = InputBox.ShowText(L.T("Mover a grupo"),
            L.T("Grupo para «{0}» (vacío = sin grupo):", d.Alias), current);
        if (group is null) return;
        try
        {
            await _api.AssignGroupAsync(d.DeviceId, group.Trim(), _cts.Token);
            FileLog.Info($"'{d.Alias}' ({d.DeviceId}) movido al grupo '{group.Trim()}'");
            await TickAsync(); // refresca ya con el nuevo grupo
        }
        catch (Exception ex)
        {
            FileLog.Error($"No se pudo mover '{d.Alias}' al grupo '{group.Trim()}'", ex);
            UiHooks.Message(L.T("No se pudo mover de grupo. Comprueba la conexión con el servidor e inténtalo otra vez."), "RemoteSoc", MessageBoxIcon.Warning);
        }
    }

    private async Task StartAsync()
    {
        FileLog.Info("Gestor iniciando: agente + consola de dispositivos");
        AutoStart.Apply(_cfg.AutoStart); // arranque con Windows (activo por defecto)

        _http = UiHooks.CreateHttp(_cfg); // HTTPS
        _api = new RemoteSocApiClient(_http) { DeviceName = _cfg.Alias };
        _api.Resume(_cfg.Session);

        _clip = new ClipboardBridge(this);
        _clip.LocalTextCopied += t => { lock (_hosts) foreach (var h in _hosts) _ = h.Host.SendClipboardAsync(t, _cts.Token); };

        var agent = new DeviceAgent(_api, _cfg.DeviceId, _cfg.Alias, _cfg.ConnectionPassword, AgentIdentity.Fingerprint)
        {
            Group = _cfg.Group,
            Kind = ClientKind.Manager,
            SharePassword = _cfg.ChecksServer,
            RelayHostOverride = string.IsNullOrWhiteSpace(_cfg.RelayHost) ? null : _cfg.RelayHost,
            RelayPortOverride = _cfg.RelayPort,
        };
        agent.SessionAccepted += OnSessionAcceptedAsync;
        if (!UiHooks.ServiceInstalled()) _ = Task.Run(() => agent.RunAsync(_cts.Token));   // si está el servicio, ya lo ofrece él

        _ = Task.Run(() => UpdateLoopAsync(_api, _cfg.DeviceId, v => ShowHint(L.T("Actualización disponible (v{0}). Descargando…", v)), package =>
        {
            WindowsUpdater.InstallAndRestart(package);
            if (IsHandleCreated) BeginInvoke(() => { _reallyExit = true; Close(); });
        }, _cts.Token));

        _timer.Start();
        await TickAsync();
    }

    private async Task TickAsync()
    {
        if (_api is null || _needsSignIn) return;
        var session = _api.Token;
        if (session.Length == 0) { AskSignIn(); return; }
        try
        {
            var all = await _api.ListDevicesAsync(_cts.Token);
            _devices = all.Where(d => d.DeviceId != _cfg.DeviceId).ToList();
            _selectedDeviceId = SelectedDevice()?.DeviceId; // recuerda qué había seleccionado
            RebuildRows();
            SetPill(true);
            if (!_online) { _online = true; ShowHint(DefaultHint); }
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            if (_api.Token == session) AskSignIn();   // si no, ya se ha vuelto a entrar mientras contestaba
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested) { }
        catch (Exception ex) { _online = false; SetPill(false); ShowHint(LoginError(ex)); FileLog.Warn("Fallo al listar dispositivos; se reintentará", ex); }
    }

    private bool _online = true;

    // --- Entrar y salir ---

    /// <summary>Sin sesión: se vacía la lista y se ofrece entrar. No sale solo ningún cuadro, porque el programa suele estar en la bandeja.</summary>
    private void AskSignIn()
    {
        bool expired = _cfg.Session.Length > 0;
        _needsSignIn = true;
        _api!.Resume("");
        if (expired) { _cfg.Session = ""; _cfg.Save(); FileLog.Info("El servidor ya no acepta la sesión: hay que volver a entrar"); }
        _devices = [];
        ShowSignedIn();
        SetPill(false);
        _statusPill.Text = L.T("● Sin entrar");
        ShowHint(expired ? L.T("Tu sesión se ha cerrado. Entra otra vez.") : L.T("Entra con tu usuario para ver los equipos."));
    }

    private void ShowSignedIn()
    {
        _empty.Text = _needsSignIn ? L.T("Entra con tu usuario para ver los equipos.") : L.T("No hay ningún equipo conectado.");
        _signInBtn.Visible = _needsSignIn;
        _signOutItem.Enabled = !_needsSignIn;
        RebuildRows();
    }

    private bool _signingIn;
    private async Task SignInAsync()
    {
        if (_api is null || _signingIn) return;
        if (ServerAddresses.Parse(_cfg.Server).Count == 0) { OpenSettings(); return; }
        _signingIn = true;
        try
        {
            using var d = new LoginDialog(_api, _cfg.User);
            if (UiHooks.ShowDialog(d) != DialogResult.OK) return;
            (_cfg.User, _cfg.Session) = (d.User, _api.Token);
            _cfg.Save();
            FileLog.Info($"Dentro como '{_cfg.User}'");
        }
        finally { _signingIn = false; }
        _needsSignIn = false;
        ShowSignedIn();
        ShowHint(DefaultHint);
        await TickAsync();
    }

    private async Task SignOutAsync()
    {
        if (_api is null || _needsSignIn) return;
        FileLog.Info($"'{_cfg.User}' cierra la sesión");
        _cfg.Session = "";
        _cfg.Save();
        var api = _api;
        _needsSignIn = true;   // que no pregunte nadie mientras se cierra
        await api.SignOutAsync(_cts.Token);
        AskSignIn();
    }

    private void OpenAccount()
    {
        if (_needsSignIn) { _ = SignInAsync(); return; }
        if (SocDialog.Confirm(L.T("Mi usuario"), L.T("Has entrado como «{0}». Si cierras la sesión, para volver a ver los equipos harán falta la contraseña y el código.", _cfg.User), L.T("Cerrar sesión"), SocMenu.GlyphUser)) _ = SignOutAsync();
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

        var host = new SessionHost { SessionKey = ticket.SessionKey };
        host.ClipboardReceived += t => _clip?.ApplyRemoteText(t);
        host.FileReceived += p => ShowHint(L.T("Archivo recibido: {0}", p));
        var session = new ActiveSession(host, ticket.Peer);
        lock (_hosts) _hosts.Add(session);
        UpdateSessionsUi();
        FileLog.Info($"Control entrante ACEPTADO de '{ticket.Peer}' (sesión {ticket.SessionId})");
        try { await host.RunAsync(relay.Stream, _cts.Token); }
        catch (Exception ex) { FileLog.Warn($"Sesión con '{ticket.Peer}' terminó con error", ex); }
        finally { lock (_hosts) _hosts.Remove(session); UpdateSessionsUi(); relay.Dispose(); FileLog.Info($"Control entrante de '{ticket.Peer}' finalizado (sesión {ticket.SessionId})"); }
    }

    private void UpdateSessionsUi()
    {
        void Apply()
        {
            List<string> peers;
            lock (_hosts) peers = _hosts.Select(s => string.IsNullOrWhiteSpace(s.Peer) ? L.T("Un equipo remoto") : s.Peer).ToList();
            if (peers.Count == 0)
            {
                _sessionLabel.Text = TunnelText() ?? L.T("Nadie está controlando este equipo");
                _sessionLabel.ForeColor = TunnelText() is null ? Colors.TextSecondary : Theme.Success;
                _sendFileBtn.Enabled = false;
            }
            else
            {
                _sessionLabel.Text = L.T("Controlado por: {0}", string.Join(", ", peers));
                _sessionLabel.ForeColor = Theme.Success;
                _sendFileBtn.Enabled = true;
            }
        }
        if (IsHandleCreated) BeginInvoke(Apply); else Apply();
    }

    private async Task SendFileToRemotesAsync()
    {
        List<SessionHost> targets;
        lock (_hosts) targets = _hosts.Select(s => s.Host).ToList();
        if (targets.Count == 0) return;

        if (UiHooks.PickFiles(this, L.T("Enviar archivo a los equipos remotos conectados")) is not { } files) return;

        foreach (var f in files)
            foreach (var h in targets)
            {
                try { await h.SendFileAsync(f, _cts.Token); }
                catch (Exception ex)
                {
                    FileLog.Error($"No se pudo enviar '{f}'", ex);
                    UiHooks.Message(L.T("No se pudo enviar {0}. Comprueba que el archivo existe y que la sesión sigue abierta.", Path.GetFileName(f)), "RemoteSoc", MessageBoxIcon.Warning);
                    return;
                }
            }
        ShowHint(L.T("Enviado: {0}", string.Join(", ", files.Select(Path.GetFileName))));
    }

    private void ShowHint(string text)
    {
        if (IsHandleCreated) BeginInvoke(() => _hint.Text = text);
    }

    // --- Bandeja del sistema, confirmación de acceso y arranque con Windows ---

    private void BuildTray()
    {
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

        menu.Items.Add(SocMenu.Separator());
        menu.Items.Add(SocMenu.Item(L.T("Ajustes"), Glyphs.Settings, (_, _) => OpenSettings()));
        menu.Items.Add(SocMenu.Item(L.T("Configuración en la nube"), Glyphs.Cloud, (_, _) => OpenCloud()));
        menu.Items.Add(_signOutItem = SocMenu.Item(L.T("Cerrar sesión"), SocMenu.GlyphUser, async (_, _) => await SignOutAsync()));
        menu.Items.Add(SocMenu.Item(L.T("Novedades"), Glyphs.News, (_, _) => NewsDialog.Open()));
        menu.Items.Add(SocMenu.Item(L.T("Guía"), Glyphs.Guide, (_, _) => OpenGuide()));
        menu.Items.Add(SocMenu.Item(L.T("Acerca de RemoteSoc"), Glyphs.Info, (_, _) => OpenAbout()));
        menu.Items.Add(SocMenu.Separator());
        menu.Items.Add(SocMenu.Item(L.T("Salir"), SocMenu.GlyphExit, (_, _) => { _reallyExit = true; Close(); }));

        _tray = new NotifyIcon
        {
            Icon = Icon ?? System.Drawing.SystemIcons.Application,
            Text = "RemoteSoc Connection",
            Visible = true,
            ContextMenuStrip = menu,
        };
        // Clic izquierdo = abrir (General 6.14); el derecho saca el menú.
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowFromTray(); };
    }

    private void ShowFromTray()
    {
        Show();
        ShowInTaskbar = true;
        WindowState = FormWindowState.Normal;
        Activate();
        BringToFront();
        if (UiHooks.DialogShown is null) Welcome(_cfg, GuideSteps);
        if (_needsSignIn && !_reallyExit && ServerAddresses.Parse(_cfg.Server).Count > 0) _ = SignInAsync();
    }

    private void OpenSettings() => EditSettings(_cfg, () => { _reallyExit = true; Close(); });
    /// <summary>Los ajustes abiertos desde la guía: si se guardan, el programa se reinicia y la guía se cierra.</summary>
    private bool SettingsFromGuide() => !EditSettings(_cfg, () => { _reallyExit = true; Close(); });

    private IReadOnlyList<GuideStep> GuideSteps() =>
    [
        ServerStep(_cfg, SettingsFromGuide),
        new(L.T("Entra con tu usuario"), L.T("Te lo da quien administra el servidor, en «Usuarios» de su web. La primera vez se pone también la aplicación de códigos."), false,
            () => _cfg.Session.Length > 0, SocMenu.GlyphUser, L.T("Entrar"), () => { _ = SignInAsync(); return true; }),
        new(L.T("Contraseñas de los demás equipos"), L.T("Tráelas del servidor para controlar los equipos sin escribirlas. También se piden y se recuerdan la primera vez que controlas cada uno."), true,
            () => _cfg.DevicePasswords.Count > 0, Glyphs.Download, L.T("Traer las del servidor"), () => { _ = FetchPasswordsAsync(); return true; }),
        PasswordStep(_cfg, SettingsFromGuide),
        StartupStep(_cfg, SetAutoStart),
        new(L.T("Copia de la configuración"), L.T("Guarda la configuración cifrada en tu Google Drive o en tu OneDrive, para recuperarla en otro equipo."), true,
            () => _cfg.CloudTokens.Length > 0, Glyphs.Cloud, L.T("Configuración en la nube"), () => { OpenCloud(); return !_reallyExit; }),
    ];

    private void OpenGuide() => GuideDialog.Open(_cfg, GuideSteps());
    private void OpenAbout() => ShowAbout(_cfg, () => { _reallyExit = true; Close(); });

    private void OpenCloud() => EditCloud(_cfg, () => { _reallyExit = true; Close(); });

    private void HideToTray()
    {
        Hide();
        ShowInTaskbar = false;
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        // La X minimiza a la bandeja; se sale de verdad desde el menú "Salir".
        if (!_reallyExit && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            HideToTray();
            _tray.ShowBalloonTip(1500, "RemoteSoc Connection", L.T("Sigue activo en la bandeja del sistema."), ToolTipIcon.Info);
            return;
        }
        _cts.Cancel();
        _tunnels.Dispose();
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

    // --- Túneles hacia la red de otro equipo ---

    private void OpenTunnels()
    {
        if (SelectedDevice() is not { } d) return;
        using var dialog = new TunnelsDialog(_cfg, d, _tunnels, StartTunnelsAsync);
        UiHooks.ShowDialog(dialog);
    }

    /// <summary>Comprueba que se puede abrir la sesión con el equipo; si no, avisa. Pide la contraseña la primera vez.</summary>
    private async Task<bool> StartTunnelsAsync(DeviceInfo d)
    {
        if (!_cfg.DevicePasswords.ContainsKey(d.DeviceId))
        {
            if (AskPassword(d, "") is not { } pwd) return false;
            _cfg.DevicePasswords[d.DeviceId] = pwd;
        }
        try { await _tunnels.EnsureAsync(d.DeviceId, _cts.Token); _cfg.Save(); return true; }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested) { return false; }
        catch (Exception ex)
        {
            if (ex is HttpRequestException { StatusCode: System.Net.HttpStatusCode.Forbidden }) _cfg.DevicePasswords.Remove(d.DeviceId);
            FileLog.Error($"No se pudo abrir la sesión de túneles con '{d.Alias}' ({d.DeviceId})", ex);
            UiHooks.Message(ex switch
            {
                TunnelRefusedException { Supported: true } => L.T("«{0}» no permite túneles. Actívalos en sus Ajustes o acepta la petición allí.", d.Alias),
                TunnelRefusedException => L.T("«{0}» tiene una versión que no conoce los túneles. Actualízalo.", d.Alias),
                _ => ConnectError(ex),
            }, "RemoteSoc", MessageBoxIcon.Warning);
            return false;
        }
    }

    // La llama TunnelManager, también para rehacer una sesión cortada: aquí no se puede preguntar nada.
    private async Task<TunnelLink> ConnectTunnelAsync(string deviceId, CancellationToken ct)
    {
        var ticket = await _api!.CreateSessionAsync(_cfg.DeviceId, deviceId, _cfg.DevicePasswords.GetValueOrDefault(deviceId, ""), ct, SessionMode.Tunnel);
        var relay = await RelayConnection.OpenAsync(ticket, ct);
        return await TunnelLink.ConnectAsync(relay.Stream, ticket, _cfg.AcceptSelfSignedCerts, ct);
    }

    private async Task ConnectSelectedAsync()
    {
        if (_api is null) return;
        var target = SelectedDevice();
        if (target is null) return;

        // Cada equipo tiene su contraseña: se pide la primera vez y si deja de valer.
        if (_cfg.DevicePasswords.TryGetValue(target.DeviceId, out var known) && await OpenSessionAsync(target, known, retry: true)) return;
        if (AskPassword(target, known ?? "") is { } pwd) await OpenSessionAsync(target, pwd, retry: false);
    }

    // --- Contraseñas de los equipos: del servidor o de un archivo exportado en su web ---

    internal async Task FetchPasswordsAsync()
    {
        try
        {
            if (_api is null) throw new HttpRequestException("Sin conexión con el servidor");
            if (_needsSignIn) { await SignInAsync(); if (_needsSignIn) return; }
            Imported(_cfg.Import(new ConfigExport { DevicePasswords = await _api.ListPasswordsAsync(_cts.Token) }));
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested) { }
        catch (Exception ex)
        {
            FileLog.Warn("No se han podido traer las contraseñas", ex);
            UiHooks.Message(ex is HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound }
                ? L.T("Ese servidor tiene una versión que no reparte las contraseñas. Actualízalo.") : LoginError(ex), "RemoteSoc", MessageBoxIcon.Warning);
        }
    }

    /// <summary>El código con el que la web del servidor cifra un archivo que solo se abre aquí.</summary>
    internal void CopyImportCode()
    {
        try { UiHooks.WriteClipboard(_cfg.ImportCode()); }
        catch (System.Runtime.InteropServices.ExternalException ex) { FileLog.Warn("El portapapeles está ocupado", ex); UiHooks.Message(L.T("No se ha podido copiar. Inténtalo otra vez."), "RemoteSoc", MessageBoxIcon.Warning); return; }
        UiHooks.Message(L.T("Código copiado. Pégalo en «Exportar» en la web del servidor: el archivo que descargue solo se podrá abrir en este dispositivo. No es secreto."), "RemoteSoc", MessageBoxIcon.Information);
    }

    internal async Task ImportFileAsync()
    {
        if (UiHooks.PickFiles(this, L.T("Importar las contraseñas exportadas en la web del servidor")) is not [var path, ..]) return;
        bool forMe = false;
        try
        {
            if (new FileInfo(path).Length > 4 * 1024 * 1024) throw new System.Security.Cryptography.CryptographicException("Demasiado grande");
            var text = await File.ReadAllTextAsync(path, _cts.Token);
            ConfigExport export;
            if (forMe = ConfigSeal.IsSealed(text))
            {
                export = ConfigExport.OpenSealed(text, _cfg.ImportKey);
                if (export.NeedsConfirmation(_cfg.ServerCertSha256) && !SocDialog.Confirm(L.T("Importar contraseñas"),
                        L.T("Este archivo lo firma un servidor que este dispositivo no conoce. Impórtalo solo si su huella es la que enseña la web de tu servidor al exportar:") + "\n\n" + export.SignedBy,
                        L.T("Importar"), Glyphs.Download)) return;
            }
            else
            {
                if (InputBox.Show(L.T("Importar contraseñas"), L.T("Frase con la que se cifró el archivo")) is not { } phrase) return;
                export = await Task.Run(() => ConfigExport.Open(text, phrase));
            }
            Imported(_cfg.Import(export));
            if (export.HasServer()) Restart(() => { _reallyExit = true; Close(); });
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            UiHooks.Message(forMe ? L.T("Ese archivo se exportó para otro dispositivo o está dañado. Copia el código de este y vuelve a exportarlo.")
                : L.T("La frase no es la de ese archivo, o no es un archivo exportado por RemoteSoc."), "RemoteSoc", MessageBoxIcon.Warning);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { FileLog.Warn("No se puede leer el archivo", ex); UiHooks.Message(L.T("No se puede leer ese archivo."), "RemoteSoc", MessageBoxIcon.Warning); }
    }

    private static void Imported(int count)
    {
        FileLog.Info($"Contraseñas de {count} equipos importadas");
        UiHooks.Message(count == 0 ? L.T("No había ninguna contraseña de otro equipo.") : L.T("Equipos con la contraseña puesta: {0}. Ya se pueden controlar sin escribirla.", count), "RemoteSoc", MessageBoxIcon.Information);
    }

    private static string? AskPassword(DeviceInfo d, string known) =>
        InputBox.Show(L.T("Conectar con «{0}»", d.Alias), L.T("Contraseña de conexión"), known);

    /// <summary>false solo si con <paramref name="retry"/> la contraseña recordada ya no vale y hay que volver a pedirla.</summary>
    private async Task<bool> OpenSessionAsync(DeviceInfo target, string pwd, bool retry)
    {
        try
        {
            FileLog.Info($"Conectando (RemoteSoc) a '{target.Alias}' ({target.DeviceId})…");
            var ticket = await _api!.CreateSessionAsync(_cfg.DeviceId, target.DeviceId, pwd, _cts.Token);
            var relay = await RelayConnection.OpenAsync(ticket, _cts.Token);
            _cfg.DevicePasswords[target.DeviceId] = pwd;
            _cfg.Save();
            new ViewerForm(relay, target.Alias, ticket, _cfg.AcceptSelfSignedCerts).Show();
            FileLog.Info($"Sesión {ticket.SessionId} abierta con '{target.Alias}' (relay {ticket.RelayHost}:{ticket.RelayPort})");
        }
        catch (HttpRequestException ex) when (retry && ex.StatusCode == System.Net.HttpStatusCode.Forbidden) { return false; }
        catch (Exception ex)
        {
            FileLog.Error($"No se pudo conectar a '{target.Alias}' ({target.DeviceId})", ex);
            UiHooks.Message(ConnectError(ex), "RemoteSoc", MessageBoxIcon.Warning);
        }
        return true;
    }
}
