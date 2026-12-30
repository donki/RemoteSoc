using System.Drawing.Drawing2D;

namespace RemoteSoc.WindowsApp;

/// <summary>
/// Sistema visual sOCratic (constitución, sección 24 y anexo E.5): la paleta índigo común, en claro u
/// oscuro según Windows. Ninguna ventana escribe un color: todos salen de aquí.
/// </summary>
internal sealed record Theme(bool IsDark, Color PageBackground, Color CardBackground, Color Separator,
    Color TextPrimary, Color TextSecondary, Color PrimaryText, Color SelectionSurface)
{
    public static readonly Theme Light = new(false, Hex(0xF8F9FA), Hex(0xFFFFFF), Hex(0xC7C4D8), Hex(0x191C1D),
        Hex(0x464555), Hex(0x3525CD), Hex(0xE4E1FF));
    public static readonly Theme Dark = new(true, Hex(0x141318), Hex(0x201F27), Hex(0x48454F), Hex(0xE6E1E9),
        Hex(0xC7C4D8), Hex(0xA9A3FF), Hex(0x2E2A55));

    /// <summary>El tema de Windows al arrancar.</summary>
    public static Theme Current { get; set; } = SocMenuPalette.WindowsUsesDarkMode() ? Dark : Light;

    // Marca y estados: iguales en los dos temas.
    public static readonly Color Primary = Hex(0x3525CD);
    public static readonly Color PrimaryDark = Hex(0x2A1CB8);
    public static readonly Color PrimaryLight = Hex(0x635BF2);
    public static readonly Color OnPrimary = Color.White;
    public static readonly Color Danger = Hex(0xBA1A1A);
    public static readonly Color Success = Hex(0x27AE60);
    public static readonly Color Neutral = Hex(0x8A8799);

    // Sobre la cabecera índigo y el lienzo del visor.
    public static readonly Color HeaderMuted = Hex(0xC3C0FF);
    public static readonly Color HeaderGood = Hex(0xBEFFD6);
    public static readonly Color HeaderWarning = Hex(0xFFE2B8);
    public static readonly Color HeaderBad = Hex(0xFFC4C4);
    public static readonly Color Canvas = Hex(0x141318);

    public Color SuccessText => IsDark ? Hex(0x8BE0AB) : Hex(0x1C7C43);
    public Color DangerText => IsDark ? Hex(0xFFB4AB) : Danger;
    public Color WarningSurface => IsDark ? Hex(0x33291A) : Hex(0xFFF4E5);

    public const int CardRadius = 12;
    public const int ButtonRadius = 10;

    public static Font Body { get; } = new("Segoe UI", 13f, GraphicsUnit.Pixel);
    public static Font Strong { get; } = new("Segoe UI Semibold", 14f, GraphicsUnit.Pixel);
    public static Font Title { get; } = new("Segoe UI Semibold", 17f, GraphicsUnit.Pixel);
    public static Font AppName { get; } = new("Segoe UI Semibold", 26f, GraphicsUnit.Pixel);
    public static Font Version { get; } = new("Segoe UI", 14f, GraphicsUnit.Pixel);
    public static Font BodyStrong { get; } = new("Segoe UI Semibold", 13f, GraphicsUnit.Pixel);
    public static Font Small { get; } = new("Segoe UI", 11f, GraphicsUnit.Pixel);
    public static Font Hint { get; } = new("Segoe UI", 12f, GraphicsUnit.Pixel);
    public static Font Section { get; } = new("Segoe UI Semibold", 12f, GraphicsUnit.Pixel);
    public static Font Icons { get; } = new(SocMenuPalette.IconFamily(), 16f, GraphicsUnit.Pixel);

    public static Color Hex(int rgb) => Color.FromArgb(0xFF, (rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);

    public static Color Mix(Color a, Color b, float amount) => Color.FromArgb(
        (int)(a.R + (b.R - a.R) * amount), (int)(a.G + (b.G - a.G) * amount), (int)(a.B + (b.B - a.B) * amount));

    public static void FillRound(Graphics g, RectangleF bounds, float radius, Color fill, Color? border = null)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        bounds.Width -= 1; bounds.Height -= 1;
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        using var path = SocMenuRenderer.RoundedRect(bounds, Math.Min(radius, Math.Min(bounds.Width, bounds.Height) / 2));
        using var brush = new SolidBrush(fill);
        g.FillPath(brush, path);
        if (border is not { } color) return;
        using var pen = new Pen(color);
        g.DrawPath(pen, path);
    }
}

/// <summary>Glifos planos de Segoe Fluent Icons (mismos códigos en Segoe MDL2 Assets).</summary>
internal static class Glyphs
{
    public const string Settings = "\uE713";
    public const string News = "\uE789";        // Megaphone
    public const string SendFile = "\uE724";    // Send
    public const string FullScreen = "\uE740";
    public const string ExitFullScreen = "\uE73F"; // BackToWindow
    public const string See = "\uE7B3";         // RedEye
    public const string Hide = "\uED1A";
    public const string Ok = "\uE73E";
    public const string Cancel = "\uE711";
    public const string Info = "\uE946";
    public const string Warning = "\uE7BA";
    public const string Computer = "\uE7F8";    // DeviceLaptopNoPic
    public const string Cloud = "\uE753";
    public const string Download = "\uE896";
    public const string Delete = "\uE74D";
    public const string Save = "\uE74E";
    public const string Guide = "\uE9D5";       // CheckList
    public const string Code = "\uE943";
    public const string Mail = "\uE715";
    public const string Back = "\uE72B";
    public const string Next = "\uE72A";
    public const string Remote = "\uE8AF";      // Remote
}

internal enum ButtonKind { Primary, Outline, Ghost, Header, Danger }

/// <summary>Botón plano: icono y, si el icono no basta, texto. Esquinas de 10 px.</summary>
internal sealed class SocButton : Button
{
    private bool _hover, _pressed;

    public SocButton(string glyph, string text = "", ButtonKind kind = ButtonKind.Primary, string? tip = null)
    {
        Glyph = glyph;
        Kind = kind;
        Text = text;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Font = Theme.Body;
        Cursor = Cursors.Hand;
        AccessibleName = tip ?? text;
        Size = PreferredSize;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        // Los de la cabecera no cogen el foco: en el visor, Espacio e Intro son del equipo remoto.
        if (kind == ButtonKind.Header) SetStyle(ControlStyles.Selectable, false);
        if (tip is { Length: > 0 }) Tips.SetToolTip(this, tip);
    }

    private static readonly ToolTip Tips = new();

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string Glyph { get; set; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public ButtonKind Kind { get; set; }

    /// <summary>Bandera en lugar de icono: "es" o "en" (General 6.2).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string Flag { get; set; } = "";

    public override Size GetPreferredSize(Size proposed)
    {
        if (Text.Length == 0) return new Size(LogicalToDeviceUnits(36), LogicalToDeviceUnits(36));
        int text = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;
        return new Size(text + LogicalToDeviceUnits(Glyph.Length > 0 ? 54 : 32), LogicalToDeviceUnits(36));
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { _pressed = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var t = Theme.Current;
        // El fondo de verdad: un contenedor transparente no tiene color propio (saldría negro).
        var solidParent = Parent;
        while (solidParent is { BackColor.A: < 255 }) solidParent = solidParent.Parent;
        var back = solidParent?.BackColor ?? t.PageBackground;
        e.Graphics.Clear(back);
        var (fill, fore, border) = Kind switch
        {
            ButtonKind.Primary => (Theme.Primary, Theme.OnPrimary, (Color?)null),
            ButtonKind.Danger => (Theme.Danger, Theme.OnPrimary, null),
            ButtonKind.Outline => (back, t.PrimaryText, t.PrimaryText),
            ButtonKind.Header => (back, Theme.OnPrimary, null),
            _ => (back, t.PrimaryText, null),
        };
        bool solid = Kind is ButtonKind.Primary or ButtonKind.Danger;
        if (Enabled && (_hover || Focused && ShowFocusCues))
            fill = Theme.Mix(fill, Kind == ButtonKind.Header || solid ? Color.White : t.PrimaryText, _pressed ? 0.25f : 0.14f);
        if (!Enabled) { fill = Theme.Mix(back, fill, 0.35f); fore = Theme.Mix(back, fore, 0.45f); if (border is { } b) border = Theme.Mix(back, b, 0.45f); }
        Theme.FillRound(e.Graphics, ClientRectangle, LogicalToDeviceUnits(Theme.ButtonRadius), fill, border);

        const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
        if (Text.Length == 0)
        {
            TextRenderer.DrawText(e.Graphics, Glyph, Theme.Icons, ClientRectangle, fore, fill, flags | TextFormatFlags.HorizontalCenter);
            return;
        }
        // Icono y texto juntos, en el centro.
        int content = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width + (Glyph.Length > 0 ? LogicalToDeviceUnits(24) : 0);
        int x = Math.Max(LogicalToDeviceUnits(14), (Width - content) / 2);
        if (Glyph.Length > 0)
        {
            if (Flag.Length > 0) Flags.Draw(e.Graphics, Flag, new Rectangle(x - LogicalToDeviceUnits(3), (Height - LogicalToDeviceUnits(14)) / 2, LogicalToDeviceUnits(21), LogicalToDeviceUnits(14)));
            else TextRenderer.DrawText(e.Graphics, Glyph, Theme.Icons, new Rectangle(x, 0, LogicalToDeviceUnits(18), Height), fore, fill, flags);
            x += LogicalToDeviceUnits(24);
        }
        TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(x, 0, Width - x - 4, Height), fore, fill, flags | TextFormatFlags.EndEllipsis);
    }
}

/// <summary>Tarjeta: la superficie contenedora de la familia (radio 12, borde de separador).</summary>
internal sealed class Card : Panel
{
    public Card()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Theme.Current.CardBackground;
        Padding = new Padding(14);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? Theme.Current.PageBackground);
        Theme.FillRound(e.Graphics, ClientRectangle, LogicalToDeviceUnits(Theme.CardRadius), BackColor, Theme.Mix(BackColor, Theme.Current.Separator, 0.6f));
    }
}

/// <summary>Casilla de texto con su etiqueta encima y, si es una clave, el botón del ojo (General 6.6).</summary>
internal sealed class Field : TableLayoutPanel
{
    public TextBox Box { get; } = new();

    public Field(string label, string value, bool secret = false, string? placeholder = null)
    {
        var t = Theme.Current;
        AutoSize = true;
        Dock = DockStyle.Top;
        ColumnCount = secret ? 2 : 1;
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        if (secret) ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        Margin = Padding.Empty;
        Padding = new Padding(0, 0, 0, 8);
        BackColor = Color.Transparent;
        var caption = new Label { Text = label, AutoSize = true, Font = Theme.Hint, ForeColor = t.TextSecondary, Margin = new Padding(0, 0, 0, 3) };
        Controls.Add(caption, 0, 0);
        SetColumnSpan(caption, ColumnCount);
        Box.Text = value;
        Box.Dock = DockStyle.Fill;
        Box.Font = Theme.Strong;
        Box.BorderStyle = BorderStyle.FixedSingle;
        Box.BackColor = t.PageBackground;
        Box.ForeColor = t.TextPrimary;
        Box.AccessibleName = label;
        Box.PlaceholderText = placeholder ?? "";
        Box.Margin = new Padding(0, 5, 0, 0);
        Box.UseSystemPasswordChar = secret;
        Box.ContextMenuStrip = SocMenu.ForText(Box);
        Controls.Add(Box, 0, 1);
        if (!secret) return;
        var eye = new SocButton(Glyphs.See, kind: ButtonKind.Ghost, tip: L.T("Ver la contraseña")) { Name = "Eye", TabStop = false, Margin = new Padding(4, 0, 0, 0), BackColor = t.CardBackground };
        eye.Click += (_, _) =>
        {
            Box.UseSystemPasswordChar = !Box.UseSystemPasswordChar;
            eye.Glyph = Box.UseSystemPasswordChar ? Glyphs.See : Glyphs.Hide;
            eye.Invalidate();
        };
        Controls.Add(eye, 1, 1);
    }
}
