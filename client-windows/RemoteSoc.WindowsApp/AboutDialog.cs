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

    public LanguageButtons()
    {
        AutoSize = true;
        BackColor = Color.Transparent;
        Margin = Padding.Empty;
        Padding = new Padding(0, 0, 0, 10);
        AccessibleName = L.T("Idioma");
        _buttons = [Create("es", "Español"), Create("en", "English")];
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

/// <summary>«Acerca de»: versión, contacto, idioma, privacidad, licencia y aviso legal (anexo E de la constitución).</summary>
internal sealed class AboutDialog : SocDialog
{
    internal enum Result { None, LanguageChanged, Guide }

    private const int TextWidth = 410;
    private Result _result;

    private AboutDialog(ClientConfig cfg) : base(L.T("Acerca de RemoteSoc"), 480, 520)
    {
        var logo = new PictureBox { Size = new Size(56, 56), SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Transparent, Margin = new Padding(0, 0, 12, 0), Image = Icon?.ToBitmap() };
        var brand = Row(logo, new Label { AutoSize = true, BackColor = Color.Transparent, ForeColor = Theme.Current.TextPrimary, Font = Theme.Title, UseMnemonic = false,
            Text = $"RemoteSoc{Environment.NewLine}v{AppVersion.Current} · Socratic", Margin = new Padding(0, 6, 0, 0) });

        var news = Action(Glyphs.News, L.T("Novedades"), NewsDialog.Open);
        var guide = Action(Glyphs.Guide, L.T("Guía"), () => Finish(Result.Guide));
        var code = Action(Glyphs.Code, L.T("Código en GitHub"), () => Browse(AppTexts.SourceUrl));
        var contact = Action(Glyphs.Mail, L.T("Contacto"), () => Browse("mailto:" + AppTexts.ContactEmail));
        var language = new LanguageButtons();
        language.Chosen += () => { cfg.Language = language.Selected; cfg.Save(); Finish(Result.LanguageChanged); };

        List<Control> parts = [brand, Paragraph(L.T("Control remoto de tus equipos con tu propio servidor."), TextWidth), Row(news, guide), Row(code, contact), Heading(L.T("Idioma")), language];
        foreach (var section in AppTexts.Legal(L.Language))
        {
            parts.Add(Heading(section.Title));
            parts.AddRange(section.Lines.Select(l => Paragraph(l, TextWidth)));
        }
        Stack([.. parts]);
        AddButton(Glyphs.Ok, L.T("Cerrar"), ButtonKind.Primary, DialogResult.OK);
    }

    private static Label Heading(string text) => Paragraph(text, TextWidth, Theme.Strong, Theme.Current.PrimaryText);

    private static FlowLayoutPanel Row(params Control[] controls)
    {
        var row = new FlowLayoutPanel { AutoSize = true, BackColor = Color.Transparent, Margin = Padding.Empty, Padding = new Padding(0, 0, 0, 10) };
        row.Controls.AddRange(controls);
        return row;
    }

    private static SocButton Action(string glyph, string text, Action click)
    {
        var b = new SocButton(glyph, text, ButtonKind.Outline) { Margin = new Padding(0, 0, 8, 0) };
        b.Click += (_, _) => click();
        return b;
    }

    private void Finish(Result result) { _result = result; Close(); }

    private static void Browse(string url)
    {
        try { UiHooks.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception ex)
        {
            Client.FileLog.Warn($"No se abre {url}", ex);
            UiHooks.Message(url, "RemoteSoc", MessageBoxIcon.Information);   // sin programa que lo abra, al menos se ve
        }
    }

    public static Result Open(ClientConfig cfg)
    {
        using var d = new AboutDialog(cfg);
        UiHooks.ShowDialog(d);
        return d._result;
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
