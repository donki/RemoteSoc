using System.Diagnostics;
using RemoteSoc.Protocol;

namespace RemoteSoc.WindowsApp;

/// <summary>Las banderas de los dos idiomas, dibujadas: Windows no pinta las de emoji.</summary>
internal static class Flags
{
    public static void Draw(Graphics g, string language, Rectangle r)
    {
        void Fill(int rgb, float x, float y, float w, float h)
        {
            using var brush = new SolidBrush(Theme.Hex(rgb));
            g.FillRectangle(brush, r.X + r.Width * x, r.Y + r.Height * y, r.Width * w, r.Height * h);
        }
        if (language == "es") { Fill(0xAA151B, 0, 0, 1, 1); Fill(0xF1BF00, 0, 0.25f, 1, 0.5f); return; }
        Fill(0xB22234, 0, 0, 1, 1);
        for (int i = 1; i < 13; i += 2) Fill(0xFFFFFF, 0, i / 13f, 1, 1 / 13f);
        Fill(0x3C3B6E, 0, 0, 0.42f, 7 / 13f);
        for (int y = 0; y < 3; y++)
            for (int x = 0; x < 4; x++) Fill(0xFFFFFF, 0.04f + x * 0.1f, 0.06f + y * 0.16f, 0.04f, 0.06f);
    }
}

/// <summary>«Español» y «English», cada uno con su bandera; el elegido va relleno.</summary>
internal sealed class LanguageButtons : FlowLayoutPanel
{
    private readonly SocButton[] _buttons;

    public string Selected { get; private set; } = L.Language;
    public event Action? Chosen;

    /// <param name="width">Ancho de cada botón; 0 = el justo.</param>
    public LanguageButtons(int width = 0)
    {
        AutoSize = true;
        BackColor = Color.Transparent;
        Margin = Padding.Empty;
        Padding = new Padding(0, 0, 0, width > 0 ? 0 : 10);
        AccessibleName = L.T("Idioma");
        _buttons = [Create("es", "Español"), Create("en", "English")];
        if (width > 0) { foreach (var b in _buttons) b.Width = width; _buttons[1].Margin = Padding.Empty; }
        Controls.AddRange(_buttons);
        Mark();
    }

    private SocButton Create(string language, string name)
    {
        var b = new SocButton(Glyphs.Info, name, ButtonKind.Outline) { Flag = language, Name = "Language-" + language, Margin = new Padding(0, 0, 8, 0) };
        b.Click += (_, _) => { if (Selected == language) return; Selected = language; Mark(); Chosen?.Invoke(); };
        return b;
    }

    private void Mark()
    {
        foreach (var b in _buttons) { b.Kind = b.Flag == Selected ? ButtonKind.Primary : ButtonKind.Outline; b.Invalidate(); }
    }
}

/// <summary>Tarjeta de «Acerca de»: una columna, esquinas redondeadas y, si va sobre la página, una sombra suave.</summary>
internal sealed class AboutCard : TableLayoutPanel
{
    private const int Shadow = 3;
    private readonly int _radius;
    private readonly bool _raised;

    public AboutCard(Color fill, int radius, bool raised, Padding padding)
    {
        (_radius, _raised) = (radius, raised);
        DoubleBuffered = true;
        ResizeRedraw = true;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        BackColor = fill;
        ColumnCount = 1;
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Padding = padding;
        Margin = Padding.Empty;
    }

    /// <summary>Añade algo debajo, a <paramref name="gap"/> de lo anterior: centrado o a todo lo ancho.</summary>
    public AboutCard Add(Control c, int gap = 0, bool center = false)
    {
        c.Anchor = center ? AnchorStyles.None : AnchorStyles.Left | AnchorStyles.Right;
        c.Margin = new Padding(0, gap, 0, 0);
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(c, 0, RowCount++);
        return this;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? Theme.Current.PageBackground);
        RectangleF r = ClientRectangle;
        if (_raised)
        {
            int s = LogicalToDeviceUnits(Shadow);
            r.Inflate(-s, -s);
            for (int i = s; i > 0; i--)
            {
                var shade = r;
                shade.Inflate(i, i);
                shade.Offset(0, 1);
                Theme.FillRound(e.Graphics, shade, LogicalToDeviceUnits(_radius) + i, Color.FromArgb(10, Color.Black));
            }
        }
        Theme.FillRound(e.Graphics, r, LogicalToDeviceUnits(_radius), BackColor);
    }
}

/// <summary>
/// «Acerca de», con las mismas tarjetas, medidas y textos que en las demás aplicaciones de escritorio del catálogo (constitución,
/// A.9): cabecera, novedades, contacto, otras versiones, idioma, privacidad, licencia y aviso legal.
/// </summary>
internal sealed class AboutDialog : SocDialog
{
    private const int CardWidth = 500, TextWidth = 440;
    private bool _languageChanged;

    private AboutDialog(ClientConfig cfg) : base(L.T("Acerca de RemoteSoc"), 560, 720, cards: true)
    {
        var t = Theme.Current;
        ClientSize = new Size(560, Math.Min(720, Screen.PrimaryScreen!.WorkingArea.Height * 96 / DeviceDpi - 60));
        var legal = AppTexts.Legal(L.Language);

        var logo = new PictureBox { Size = new Size(84, 84), SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Transparent, Image = Logo() };
        var head = Page(27, 25).Add(logo, center: true)
            .Add(Text("RemoteSoc", Theme.AppName, t.PrimaryText, true), 10, true)
            .Add(Text("v" + AppVersion.Current, Theme.Version, t.TextSecondary, true), 6, true)
            .Add(Text(L.T("Control remoto de tus equipos con tu propio servidor."), Theme.Small, t.TextSecondary, true), 10, true)
            .Add(Text("Socratic", Theme.Small, t.TextSecondary, true), 10, true);

        var news = Page().Add(Heading(L.T("Novedades"))).Add(Wide(Glyphs.News, L.T("Ver las novedades"), NewsDialog.Open), 10);

        var contact = Page().Add(Heading(L.T("Contacto")))
            .Add(Link(L.T("Escribir al autor"), "mailto:" + AppTexts.ContactEmail), 10, true)
            .Add(Text(L.T("Sugerencias, fallos o ideas: todo se lee."), Theme.Small, t.TextSecondary, true), 8, true);

        var also = Page().Add(Heading(L.T("También disponible en")))
            .Add(Link(L.T("Todas las versiones en GitHub (APK y EXE)"), AppTexts.SourceUrl + "/releases"), 10, true)
            .Add(Text(L.T("Entra con el mismo usuario en el móvil y en el PC."), Theme.Small, t.TextSecondary, true), 8, true);

        var buttons = new LanguageButtons(230);
        buttons.Chosen += () => { cfg.Language = buttons.Selected; cfg.Save(); _languageChanged = true; Close(); };
        var language = Page().Add(Heading(L.T("Idioma"))).Add(buttons, 10)
            .Add(Text(L.T("El idioma se aplica al momento."), Theme.Small, t.TextSecondary, true), 8, true);

        var privacy = Page().Add(Heading(legal[0].Title, t.SuccessText));
        foreach (var line in legal[0].Lines) privacy.Add(Text(line, Theme.Body, t.TextSecondary), 8);

        var license = Page().Add(Heading(legal[1].Title));
        foreach (var line in legal[1].Lines.SkipLast(1)) license.Add(Text(line, Theme.Body, t.TextSecondary), 8);
        license.Add(Text(legal[1].Lines[^1], Theme.Small, t.TextSecondary), 8);

        var surface = new AboutCard(t.WarningSurface, 8, false, new Padding(15));
        foreach (var (line, i) in legal[2].Lines.SkipLast(1).Select((l, i) => (l, i))) surface.Add(Text(line, Theme.Body, t.TextSecondary, width: TextWidth - 30), i == 0 ? 0 : 10);
        var warning = new AboutCard(Theme.Danger, 6, false, new Padding(12));
        warning.Add(Text(legal[2].Lines[^1], Theme.BodyStrong, Color.White, true, TextWidth - 54), center: true);
        surface.Add(warning, 10);
        var notice = Page().Add(Heading(legal[2].Title, t.DangerText)).Add(surface, 10);

        Control[] cards = [head, news, contact, also, language, privacy, license, notice];
        Stack([.. cards.SelectMany((c, i) => i == 0 ? new[] { c } : [new Panel { Height = 6, BackColor = t.PageBackground }, c])]);
        AddButton(Glyphs.Cancel, "", ButtonKind.Ghost, DialogResult.OK, L.T("Cerrar"));
    }

    // El relleno cuenta los 3 px de la sombra.
    private static AboutCard Page(int horizontal = 23, int vertical = 21) =>
        new(Theme.Current.CardBackground, 16, true, new Padding(horizontal, vertical, horizontal, vertical)) { MinimumSize = new Size(CardWidth, 0) };

    // El del propio programa, en grande: el de la ventana es de 32 px y saldría borroso.
    private Image? Logo()
    {
        using var big = Environment.ProcessPath is { } exe ? System.Drawing.Icon.ExtractIcon(exe, 0, 256) : null;
        return (big ?? Icon)?.ToBitmap();
    }

    private static new Label Text(string text, Font font, Color color, bool center = false, int width = TextWidth) => new()
    {
        Text = text, AutoSize = true, MaximumSize = new Size(width, 0), Font = font, ForeColor = color, BackColor = Color.Transparent,
        UseMnemonic = false, TextAlign = center ? ContentAlignment.MiddleCenter : ContentAlignment.TopLeft,
    };

    private static Label Heading(string text, Color? color = null) => Text(text, Theme.Title, color ?? Theme.Current.PrimaryText);

    private static SocButton Wide(string glyph, string text, Action click)
    {
        var b = new SocButton(glyph, text, ButtonKind.Outline);
        b.Click += (_, _) => click();
        return b;
    }

    private static LinkLabel Link(string text, string url)
    {
        var t = Theme.Current;
        var l = new LinkLabel { Text = text, AutoSize = true, MaximumSize = new Size(TextWidth, 0), Font = Theme.Body, BackColor = Color.Transparent, UseMnemonic = false, LinkColor = t.PrimaryText, ActiveLinkColor = t.PrimaryText, VisitedLinkColor = t.PrimaryText };
        l.LinkClicked += (_, _) => Browse(url);
        return l;
    }

    private static void Browse(string url)
    {
        try { UiHooks.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception ex)
        {
            Client.FileLog.Warn($"No se abre {url}", ex);
            UiHooks.Message(url, "RemoteSoc", MessageBoxIcon.Information);   // sin programa que lo abra, al menos se ve
        }
    }

    /// <summary>Lo enseña y devuelve si se ha cambiado el idioma.</summary>
    public static bool Open(ClientConfig cfg)
    {
        using var d = new AboutDialog(cfg);
        UiHooks.ShowDialog(d);
        return d._languageChanged;
    }
}

/// <summary>Un paso de la guía. <paramref name="Run"/> devuelve si la guía sigue abierta después.</summary>
internal sealed record GuideStep(string Title, string Text, bool Optional, Func<bool> Done, string Glyph, string Button, Func<bool> Run);

/// <summary>Guía paso a paso (General 6.10): cada paso dice qué hace, tiene un botón que lo hace y enseña si está hecho.</summary>
internal sealed class GuideDialog : SocDialog
{
    private readonly IReadOnlyList<GuideStep> _steps;
    private readonly SocButton _next, _back;
    private readonly System.Windows.Forms.Timer _check = new() { Interval = 1000, Enabled = true };
    private Label _state = null!;
    private int _index;

    private GuideDialog(IReadOnlyList<GuideStep> steps) : base(L.T("Guía de RemoteSoc"), 460, 320)
    {
        _steps = steps;
        _next = AddButton(Glyphs.Next, L.T("Siguiente"), ButtonKind.Primary, DialogResult.None);
        _back = AddButton(Glyphs.Back, L.T("Anterior"), ButtonKind.Outline, DialogResult.None);
        _next.Click += (_, _) => { if (_index == _steps.Count - 1) Close(); else ShowStep(_index + 1); };
        _back.Click += (_, _) => ShowStep(_index - 1);
        AcceptButton = _next;
        CancelButton = null;
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };
        _check.Tick += (_, _) => ShowState();
        ShowStep(0);
    }

    private void ShowStep(int index)
    {
        _index = index;
        var step = _steps[index];
        foreach (var old in Body.Controls.Cast<Control>().ToList()) old.Dispose();
        _state = Paragraph("", 390, Theme.Section);
        var run = new SocButton(step.Glyph, step.Button, ButtonKind.Outline) { Name = "Run" };
        run.Click += (_, _) => { if (step.Run()) ShowState(); else Close(); };
        var row = new FlowLayoutPanel { AutoSize = true, BackColor = Color.Transparent };
        row.Controls.Add(run);
        Stack(Paragraph($"{index + 1}/{_steps.Count} · {step.Title}", 390, Theme.Title, Theme.Current.PrimaryText), _state, Paragraph(step.Text, 390), row);
        _back.Visible = index > 0;
        bool last = index == _steps.Count - 1;
        (_next.Text, _next.Glyph) = last ? (L.T("Cerrar"), Glyphs.Ok) : (L.T("Siguiente"), Glyphs.Next);
        _next.Size = _next.PreferredSize;
        _next.Invalidate();
        ShowState();
    }

    private void ShowState()
    {
        if (IsDisposed || _state.IsDisposed) return;
        var step = _steps[_index];
        bool done = step.Done();
        _state.Text = done ? L.T("Hecho") : step.Optional ? L.T("Opcional") : L.T("Pendiente");
        _state.ForeColor = done ? Theme.Success : Theme.Current.TextSecondary;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _check.Dispose();
        base.Dispose(disposing);
    }

    public static void Open(ClientConfig cfg, IReadOnlyList<GuideStep> steps)
    {
        if (!cfg.GuideSeen) { cfg.GuideSeen = true; cfg.Save(); }
        using var d = new GuideDialog(steps);
        UiHooks.ShowDialog(d);
    }
}
