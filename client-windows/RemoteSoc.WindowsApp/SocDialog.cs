using RemoteSoc.Protocol;

namespace RemoteSoc.WindowsApp;

/// <summary>
/// Diálogos propios (anexo E.1) en lugar de los del sistema: página del tema, una tarjeta con el
/// contenido y los botones abajo a la derecha. Avisos, preguntas y formularios salen de aquí.
/// </summary>
internal class SocDialog : Form
{
    protected Panel Body { get; }
    private readonly FlowLayoutPanel _buttons = new()
    {
        Dock = DockStyle.Bottom, Height = 52, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 12, 0, 0),
    };

    /// <param name="cards">El contenido son tarjetas sueltas sobre la página, no una sola.</param>
    public SocDialog(string title, int width, int height, bool cards = false)
    {
        var t = Theme.Current;
        Body = cards ? new Panel { BackColor = t.PageBackground } : new Card { Padding = new Padding(16) };
        Body.Dock = DockStyle.Fill;
        Body.AutoScroll = true;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        Text = title;
        ClientSize = new Size(width, height);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = false;
        BackColor = t.PageBackground;
        ForeColor = t.TextPrimary;
        Font = Theme.Body;
        Padding = new Padding(14);
        ChromeForm.UseAppIcon(this);
        _buttons.BackColor = t.PageBackground;
        if (t.IsDark) Body.HandleCreated += (_, _) => SetWindowTheme(Body.Handle, "DarkMode_Explorer", null);   // barra de desplazamiento oscura
        Controls.Add(Body);
        Controls.Add(_buttons);
    }

    [System.Runtime.InteropServices.DllImport("uxtheme.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr window, string app, string? ids);

    /// <summary>Añade un botón, de derecha a izquierda.</summary>
    protected SocButton AddButton(string glyph, string text, ButtonKind kind, DialogResult result, string? tip = null)
    {
        var b = new SocButton(glyph, text, kind, tip) { DialogResult = result, Margin = new Padding(8, 0, 0, 0) };
        _buttons.Controls.Add(b);
        if (result is DialogResult.OK or DialogResult.Yes) AcceptButton = b;
        else if (result != DialogResult.None) CancelButton = b;   // a uno sin resultado, Windows le pondría «Cancelar»
        return b;
    }

    /// <summary>Pone los controles en la tarjeta, de arriba abajo.</summary>
    protected void Stack(params Control[] controls)
    {
        Body.SuspendLayout();
        foreach (var c in controls.Reverse()) { c.Dock = DockStyle.Top; Body.Controls.Add(c); }
        foreach (var (c, i) in controls.Select((c, i) => (c, i))) c.TabIndex = i;
        Body.ResumeLayout();
    }

    protected static Label Paragraph(string text, int width, Font? font = null, Color? color = null) => new()
    {
        Text = text, AutoSize = true, MaximumSize = new Size(width, 0), Font = font ?? Theme.Body,
        ForeColor = color ?? Theme.Current.TextPrimary, BackColor = Color.Transparent, Padding = new Padding(0, 0, 0, 10), UseMnemonic = false,
    };

    /// <summary>Aviso con un botón.</summary>
    public static void Notice(string text, string title, MessageBoxIcon icon)
    {
        using var d = new NoticeDialog(text, title, icon == MessageBoxIcon.Warning || icon == MessageBoxIcon.Error);
        d.ShowDialog(ActiveForm);
    }

    private sealed class NoticeDialog : SocDialog
    {
        public NoticeDialog(string text, string title, bool warning) : base(title, 420, 200)
        {
            var glyph = new Label { Text = warning ? Glyphs.Warning : Glyphs.Info, Font = new Font(Theme.Icons.FontFamily, 24f, GraphicsUnit.Pixel),
                AutoSize = true, BackColor = Color.Transparent, ForeColor = warning ? Theme.Danger : Theme.Current.PrimaryText, Padding = new Padding(0, 0, 0, 8) };
            var body = Paragraph(text, 340);
            Stack(glyph, body);
            var need = TextRenderer.MeasureText(text, Theme.Body, new Size(340, 0), TextFormatFlags.WordBreak).Height;
            ClientSize = new Size(420, Math.Clamp(need + 170, 200, 460));
            AddButton(Glyphs.Ok, L.T("Aceptar"), ButtonKind.Primary, DialogResult.OK);
        }
    }

    /// <summary>Pregunta con dos botones; por defecto, cancelar.</summary>
    public static bool Confirm(string title, string text, string yes, string glyph)
    {
        using var d = new ConfirmDialog(title, text, yes, glyph);
        return UiHooks.ShowDialog(d) == DialogResult.Yes;
    }

    private sealed class ConfirmDialog : SocDialog
    {
        public ConfirmDialog(string title, string text, string yes, string glyph) : base(title, 420, 260)
        {
            Stack(Paragraph(text, 340));
            var need = TextRenderer.MeasureText(text, Theme.Body, new Size(340, 0), TextFormatFlags.WordBreak).Height;
            ClientSize = new Size(420, Math.Clamp(need + 150, 200, 460));
            AddButton(glyph, yes, ButtonKind.Primary, DialogResult.Yes);
            AddButton(Glyphs.Cancel, L.T("Cancelar"), ButtonKind.Outline, DialogResult.Cancel);
        }
    }

    /// <summary>«¿Dejas que X controle este equipo?». Sin respuesta en 30 s, se deniega.</summary>
    public static bool AskAllow(string peer, Action<Form> bringToFront, bool tunnel = false)
    {
        using var d = new AllowDialog(string.IsNullOrWhiteSpace(peer) ? L.T("Un equipo remoto") : peer, tunnel) { TopMost = true };
        using var timer = new System.Windows.Forms.Timer { Interval = 30_000 };
        timer.Tick += (_, _) => { timer.Stop(); d.DialogResult = DialogResult.No; d.Close(); };
        d.Shown += (_, _) => { timer.Start(); bringToFront(d); };
        return UiHooks.ShowDialog(d) == DialogResult.Yes;
    }

    private sealed class AllowDialog : SocDialog
    {
        public AllowDialog(string who, bool tunnel) : base(L.T("RemoteSoc: solicitud de control"), 420, 200)
        {
            StartPosition = FormStartPosition.CenterScreen;
            Stack(Paragraph(tunnel ? L.T("«{0}» quiere usar la red de este equipo.", who) : L.T("«{0}» quiere controlar este equipo.", who), 360, Theme.Title, Theme.Current.PrimaryText),
                  Paragraph(tunnel ? L.T("Podrá conectarse a otros equipos de esta red a través de este. ¿Lo permites?")
                      : L.T("Verá la pantalla y podrá usar el teclado y el ratón. ¿Lo permites?"), 360));
            AddButton(Glyphs.Ok, L.T("Permitir"), ButtonKind.Primary, DialogResult.Yes);
            AddButton(Glyphs.Cancel, L.T("Denegar"), ButtonKind.Outline, DialogResult.No);
        }
    }
}

/// <summary>Pide una contraseña (oculta, con el ojo) o un texto.</summary>
internal static class InputBox
{
    public static string? Show(string title, string prompt, string defaultValue = "") => Ask(title, prompt, defaultValue, secret: true);
    public static string? ShowText(string title, string prompt, string defaultValue = "") => Ask(title, prompt, defaultValue, secret: false);

    private static string? Ask(string title, string prompt, string value, bool secret)
    {
        using var d = new InputDialog(title, prompt, value, secret);
        return UiHooks.ShowDialog(d) == DialogResult.OK ? d.Value : null;
    }

    private sealed class InputDialog : SocDialog
    {
        private readonly Field _field;
        public string Value => _field.Box.Text;

        public InputDialog(string title, string prompt, string value, bool secret) : base(title, 420, 178)
        {
            _field = new Field(prompt, value, secret);
            Stack(_field);
            AddButton(Glyphs.Ok, L.T("Aceptar"), ButtonKind.Primary, DialogResult.OK);
            AddButton(Glyphs.Cancel, L.T("Cancelar"), ButtonKind.Outline, DialogResult.Cancel);
            Shown += (_, _) => { _field.Box.Focus(); _field.Box.SelectAll(); };
        }
    }
}

/// <summary>Lo que cambió en las cinco últimas versiones (General 6.7), las mismas que en la web y en Android.</summary>
internal sealed class NewsDialog : SocDialog
{
    public NewsDialog() : base(L.T("Novedades de RemoteSoc"), 480, 440)
    {
        var parts = new List<Control>();
        foreach (var (version, notes) in AppTexts.News(L.Language))
        {
            parts.Add(Paragraph("v" + version, 410, Theme.Title, Theme.Current.PrimaryText));
            parts.AddRange(notes.Select(n => Paragraph("•  " + n, 410)));
        }
        Stack([.. parts]);
        AddButton(Glyphs.Ok, L.T("Aceptar"), ButtonKind.Primary, DialogResult.OK);
    }

    /// <summary>La primera vez que se abre una versión nueva, las enseña y lo apunta.</summary>
    public static void ShowIfNew(ClientConfig cfg)
    {
        if (cfg.LastSeenVersion == AppVersion.Current) return;
        cfg.LastSeenVersion = AppVersion.Current;
        cfg.Save();
        Open();
    }

    public static void Open()
    {
        using var d = new NewsDialog();
        UiHooks.ShowDialog(d);
    }
}
