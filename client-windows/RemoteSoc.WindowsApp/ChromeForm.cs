using System.Runtime.InteropServices;
using RemoteSoc.Client;
using RemoteSoc.Protocol;

namespace RemoteSoc.WindowsApp;

/// <summary>
/// Ventana base con el cromo ESTÁNDAR de Windows (constitución, anexo F.2): barra de título y borde
/// los pone el sistema. Debajo va la cabecera índigo de la familia sOCratic, con el nombre a la
/// izquierda y, a la derecha, el estado y los botones de icono que añada cada ventana. Los colores
/// salen de <see cref="Theme"/>, en claro u oscuro según Windows.
/// </summary>
public class ChromeForm : Form
{
    private protected static Theme Colors => Theme.Current;

    public bool IsDark => Colors.IsDark;

    // Cabecera índigo (NO es la barra de título; el título lo dibuja el sistema).
    protected readonly Panel CaptionBar = new() { Dock = DockStyle.Top, Height = 52, BackColor = Theme.Primary, Padding = new Padding(16, 8, 10, 8) };
    private readonly Label _heading = new()
    {
        Dock = DockStyle.Fill, ForeColor = Theme.OnPrimary, Font = Theme.Title, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, UseMnemonic = false,
    };
    private readonly FlowLayoutPanel _buttons = new()
    {
        Dock = DockStyle.Right, WrapContents = false, AutoSize = true, Margin = Padding.Empty, BackColor = Theme.Primary,
    };

    private bool _fullscreen;
    private Rectangle _restoreBounds;
    private FormWindowState _restoreState;
    private FormBorderStyle _restoreBorder;
    private readonly SocButton _exitFull = new(Glyphs.ExitFullScreen, L.T("Salir de pantalla completa")) { Visible = false, Name = "ExitFullScreen", BackColor = Theme.Canvas };

    public ChromeForm()
    {
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        DoubleBuffered = true;
        Font = Theme.Body;
        UseAppIcon(this);
        BackColor = Colors.PageBackground;
        ForeColor = Colors.TextPrimary;

        _exitFull.Click += (_, _) => ToggleFullscreen();
        CaptionBar.Controls.Add(_heading);
        CaptionBar.Controls.Add(_buttons);
        Controls.Add(CaptionBar);
        Controls.Add(_exitFull);
        Resize += (_, _) => PositionExitFull();
    }

    internal static void UseAppIcon(Form form)
    {
        try { if (Environment.ProcessPath is { } exe) form.Icon = Icon.ExtractAssociatedIcon(exe); }
        catch (Exception ex) when (ex is IOException or ArgumentException) { /* se queda el de Windows */ }
    }

    /// <summary>Título de la barra NATIVA y nombre en la cabecera.</summary>
    protected void SetTitle(string title, string heading) { Text = title; _heading.Text = heading; }

    /// <summary>Añade un botón de icono a la cabecera (de izquierda a derecha).</summary>
    protected Button AddCaptionButton(string glyph, string tip, EventHandler onClick, string name = "")
    {
        var b = new SocButton(glyph, kind: ButtonKind.Header, tip: tip) { Name = name, TabStop = false, Margin = new Padding(2, 0, 0, 0), BackColor = Theme.Primary };
        b.Click += onClick;
        _buttons.Controls.Add(b);
        return b;
    }

    /// <summary>Añade una etiqueta de estado a la cabecera.</summary>
    protected Label AddCaptionStatus()
    {
        var l = new Label { AutoSize = true, ForeColor = Theme.OnPrimary, Font = Theme.Section, Margin = new Padding(8, 10, 8, 0), UseMnemonic = false };
        _buttons.Controls.Add(l);
        return l;
    }

    /// <summary>Añade el botón de pantalla completa a la cabecera.</summary>
    protected void EnableFullscreenButton() =>
        AddCaptionButton(Glyphs.FullScreen, L.T("Pantalla completa"), (_, _) => ToggleFullscreen(), "FullScreen");

    // Pantalla completa: se oculta la cabecera y el borde del sistema, ocupando todo el monitor.
    protected void ToggleFullscreen()
    {
        if (!_fullscreen)
        {
            _restoreBounds = Bounds;
            _restoreState = WindowState;
            _restoreBorder = FormBorderStyle;
            _fullscreen = true;
            CaptionBar.Visible = false;
            WindowState = FormWindowState.Normal;
            FormBorderStyle = FormBorderStyle.None;
            Bounds = Screen.FromHandle(Handle).Bounds;
            _exitFull.Size = _exitFull.PreferredSize;
            _exitFull.Visible = true;
            _exitFull.BringToFront();
            PositionExitFull();
        }
        else
        {
            _fullscreen = false;
            _exitFull.Visible = false;
            FormBorderStyle = _restoreBorder;
            CaptionBar.Visible = true;
            WindowState = _restoreState;
            if (_restoreState == FormWindowState.Normal) Bounds = _restoreBounds;
        }
    }

    private void PositionExitFull()
    {
        if (_exitFull.Visible) _exitFull.Location = new Point(ClientSize.Width - _exitFull.Width - 16, 12);
    }

    // --- Piezas comunes del gestor y del remoto ---

    private protected static Label SectionLabel(string text) => new()
    {
        Dock = DockStyle.Top, Height = 30, Text = text, Font = Theme.Section, ForeColor = Colors.TextSecondary, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false,
    };

    /// <summary>Pie: una pista a la izquierda y la versión a la derecha (anexo E.7).</summary>
    private protected static Panel Footer(Label hint)
    {
        var p = new Panel { Dock = DockStyle.Bottom, Height = 28, BackColor = Colors.PageBackground };
        hint.Dock = DockStyle.Fill;
        hint.Font = Theme.Hint;
        hint.ForeColor = Colors.TextSecondary;
        hint.TextAlign = ContentAlignment.BottomLeft;
        hint.AutoEllipsis = true;
        hint.UseMnemonic = false;
        p.Controls.Add(hint);
        p.Controls.Add(new Label { Name = "Version", Dock = DockStyle.Right, AutoSize = false, Width = 110, Text = "v" + Protocol.AppVersion.Current,
            Font = Theme.Hint, ForeColor = Colors.TextSecondary, TextAlign = ContentAlignment.BottomRight });
        return p;
    }

    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);

    // La petición debe verse SIEMPRE en este equipo (el controlado): al frente aunque la app esté en
    // la bandeja, y con sonido.
    private static void Alert(Form f)
    {
        f.Activate();
        f.BringToFront();
        SetForegroundWindow(f.Handle);
        System.Media.SystemSounds.Exclamation.Play();
    }

    private protected bool AskAllow(string peer) => SocDialog.AskAllow(peer, Alert);

    // Quién está usando ahora la red de este equipo con túneles.
    private readonly List<string> _tunnelPeers = [];

    private protected string? TunnelText()
    {
        lock (_tunnelPeers)
            return _tunnelPeers.Count == 0 ? null : L.T("Usan la red de este equipo: {0}", string.Join(", ", _tunnelPeers.Distinct()));
    }

    /// <summary>Atiende una sesión de túneles, si este equipo los permite (y, si pide confirmación, si la dan).</summary>
    private protected async Task ServeTunnelAsync(ClientConfig cfg, RelayConnection relay, SessionTicket ticket, Action changed, CancellationToken ct)
    {
        using var _ = relay;
        var who = string.IsNullOrWhiteSpace(ticket.Peer) ? L.T("Un equipo remoto") : ticket.Peer;
        bool allowed = cfg.AllowTunnels && (!cfg.ConfirmAccess || (bool)Invoke(new Func<bool>(() => SocDialog.AskAllow(ticket.Peer, Alert, tunnel: true)))!);
        FileLog.Info($"Túneles de '{ticket.Peer}' {(allowed ? "ACEPTADOS" : "DENEGADOS")} (sesión {ticket.SessionId})");
        if (allowed) { lock (_tunnelPeers) _tunnelPeers.Add(who); changed(); }
        try { await TunnelLink.ServeAsync(relay.Stream, AgentIdentity.Certificate, ticket.SessionKey, allowed, ct, who); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { FileLog.Warn($"Túneles de '{ticket.Peer}' terminados con error", ex); }
        finally
        {
            if (allowed) { lock (_tunnelPeers) _tunnelPeers.Remove(who); if (!IsDisposed) changed(); }
            FileLog.Info($"Túneles de '{ticket.Peer}' finalizados (sesión {ticket.SessionId})");
        }
    }

    private protected static void ShowConnected(Label pill, bool connected)
    {
        pill.Text = connected ? L.T("● Conectado") : L.T("● Reconectando…");
        pill.ForeColor = connected ? Theme.HeaderGood : Theme.HeaderWarning;
    }

    // --- Autoactualización ---

    /// <summary>
    /// Mira cada seis horas si hay una versión nueva (en el servidor y en GitHub) y, si la hay, la descarga, la
    /// comprueba y la instala. La espera inicial y la semilla, por equipo, reparten las descargas en el tiempo.
    /// </summary>
    private protected static async Task UpdateLoopAsync(RemoteSocApiClient api, string deviceId, Action<string> found, Action<string> install, CancellationToken ct)
    {
        int seed = deviceId.GetHashCode();
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(15 + new Random(seed).Next(0, 90)), ct);
            while (true)
            {
                var nextWait = TimeSpan.FromHours(6);
                try
                {
                    var dir = Path.Combine(Path.GetTempPath(), "remotesoc_update");
                    Directory.CreateDirectory(dir);
                    var package = Path.Combine(dir, "RemoteSocClient.zip");
                    if (await new UpdateClient(api, "windows").FetchAsync(package, seed, v => { FileLog.Info($"Actualización disponible v{v}; descargando…"); found(v); }, ct) is { } version)
                    {
                        FileLog.Info($"Instalando actualización v{version} y reiniciando");
                        install(package);
                        return;
                    }
                }
                catch (Exception ex) when (!ct.IsCancellationRequested) { nextWait = TimeSpan.FromMinutes(30); FileLog.Warn("Fallo en la comprobación/descarga de actualización", ex); }
                await Task.Delay(nextWait, ct);
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Ajustes: si se guardan, el cliente se reinicia para aplicarlos.</summary>
    private protected static bool EditSettings(ClientConfig cfg, Action exit)
    {
        if (!SettingsDialog.Edit(cfg)) return false;
        Restart(exit);
        return true;
    }

    /// <summary>«Acerca de»; al cambiar de idioma el cliente se reinicia para aplicarlo.</summary>
    private protected static void ShowAbout(ClientConfig cfg, Func<IReadOnlyList<GuideStep>> guide, Action exit)
    {
        switch (AboutDialog.Open(cfg))
        {
            case AboutDialog.Result.LanguageChanged: Restart(exit); break;
            case AboutDialog.Result.Guide: GuideDialog.Open(cfg, guide()); break;
        }
    }

    /// <summary>Lo que sale solo al abrir: tras una versión nueva, las novedades; si aún no se ha visto, la guía.</summary>
    private protected static void Welcome(ClientConfig cfg, Func<IReadOnlyList<GuideStep>> guide)
    {
        if (cfg.LastSeenVersion.Length > 0 && cfg.LastSeenVersion != Protocol.AppVersion.Current) { NewsDialog.ShowIfNew(cfg); return; }
        if (cfg.LastSeenVersion.Length == 0) { cfg.LastSeenVersion = Protocol.AppVersion.Current; cfg.Save(); }
        if (!cfg.GuideSeen) GuideDialog.Open(cfg, guide());
    }

    private protected static GuideStep ServerStep(ClientConfig cfg, Func<bool> settings) => new(L.T("Conecta con tu servidor"),
        L.T("Escribe en Ajustes la dirección del servidor, su clave de acceso y la huella de su certificado."), false,
        () => ServerAddresses.Parse(cfg.Server).Count > 0 && (!cfg.IsManager || cfg.ApiUser.Length > 0), Glyphs.Settings, L.T("Abrir Ajustes"), settings);

    private protected static GuideStep PasswordStep(ClientConfig cfg, Func<bool> settings) => new(L.T("Contraseña de este equipo"),
        L.T("Quien quiera controlar este equipo la necesita. Es distinta en cada uno, y se ve y se cambia en Ajustes."), false,
        () => cfg.ConnectionPassword.Length > 0, Glyphs.Settings, L.T("Abrir Ajustes"), settings);

    private protected static GuideStep StartupStep(ClientConfig cfg, Action<bool> set) => new(L.T("Iniciar con Windows"),
        L.T("RemoteSoc se abre solo al iniciar sesión y se queda junto al reloj. Con el mismo botón se quita."), true,
        () => cfg.AutoStart, SocMenu.GlyphStartup, L.T("Cambiar"), () => { set(!cfg.AutoStart); return true; });

    /// <summary>Configuración en la nube; si se recupera una, el cliente se reinicia para aplicarla.</summary>
    private protected static void EditCloud(ClientConfig cfg, Action exit)
    {
        using var d = new CloudDialog(cfg);
        UiHooks.ShowDialog(d);
        if (d.Restored) Restart(exit);
    }

    private protected static void Restart(Action exit)
    {
        if (UiHooks.ExePath() is { } exe) UiHooks.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false });
        exit();
    }
}
