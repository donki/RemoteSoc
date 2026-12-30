using System.Drawing.Drawing2D;
using System.Drawing.Text;
using Microsoft.Win32;

namespace RemoteSoc.WindowsApp;

/// <summary>
/// Menús contextuales y de bandeja con el aspecto común de las apps sOC (constitución General
/// 6.14), el mismo que el de sOC ScreenShare (estilos <c>TrayMenu</c>, <c>TrayItem</c> y
/// <c>TraySeparator</c>): tarjeta con esquinas de 10 px, borde de 1 px del color de separador, sin
/// sombra; elementos de 32 px con resaltado redondeado, icono plano de Segoe Fluent Icons en una
/// columna de 26 px y texto de 13 px. Los menús se crean con <see cref="Create"/>, los elementos
/// con <see cref="Item"/> y los separadores con <see cref="Separator"/>.
/// </summary>
internal static class SocMenu
{
    // Glifos de Segoe Fluent Icons (con los mismos códigos en Segoe MDL2 Assets).
    public const string GlyphOpen = "\uE8A7";        // OpenInNewWindow
    public const string GlyphConnect = "\uE703";     // Connect
    public const string GlyphRdp = "\uE7F4";         // TVMonitor
    public const string GlyphTunnel = "\uE968";      // NetworkTower
    public const string GlyphMove = "\uE8DE";        // MoveToFolder
    public const string GlyphKey = "\uE8D7";         // Permissions
    public const string GlyphShield = "\uE72E";      // Lock (confirmar el control)
    public const string GlyphStartup = "\uE770";     // System (iniciar con Windows)
    public const string GlyphExit = "\uE7E8";        // PowerButton (como «Salir» en ScreenShare)
    public const string GlyphUser = "\uE77B";        // Contact
    public const string GlyphMonitor = "\uE7F4";     // TVMonitor
    public const string GlyphQuality = "\uE9E9";     // Equalizer / ajustes de imagen
    public const string GlyphGrayscale = "\uE790";   // Color
    private const string GlyphCheck = "\uE73E";      // CheckMark
    private const string GlyphArrow = "\uE76C";      // ChevronRight

    public static SocMenuRenderer Renderer { get; } = new(SocMenuPalette.FromWindows());

    /// <summary>Menú vacío ya con el aspecto común.</summary>
    public static ContextMenuStrip Create()
    {
        return new SocContextMenu();
    }

    /// <summary>Elemento con su glifo; <paramref name="danger"/> lo pinta en rojo (acción destructiva).</summary>
    public static SocMenuItem Item(string text, string glyph, EventHandler? onClick = null, bool danger = false)
    {
        var item = new SocMenuItem(text, glyph, danger);
        if (onClick is not null) item.Click += onClick;
        return item;
    }

    // Los del menú de los cuadros de texto (los mismos glifos que en las apps WPF).
    public const string GlyphCut = "\uE8C6";        // Cut
    public const string GlyphCopy = "\uE8C8";       // Copy
    public const string GlyphPaste = "\uE77F";      // Paste
    public const string GlyphSelectAll = "\uE8B3";  // SelectAll

    /// <summary>
    /// El menú de un cuadro de texto (General 6.14) en vez del gris del sistema: Cortar, Copiar,
    /// Pegar y Seleccionar todo, con iconos; cada uno se apaga cuando no hay qué hacer (en una
    /// contraseña oculta no se corta ni se copia). El portapapeles va por <see cref="UiHooks"/>.
    /// </summary>
    public static ContextMenuStrip ForText(TextBoxBase box)
    {
        var menu = Create();
        var cut = Item(L.T("Cortar"), GlyphCut, (_, _) => { Copy(box); if (!box.ReadOnly) box.SelectedText = ""; });
        var copy = Item(L.T("Copiar"), GlyphCopy, (_, _) => Copy(box));
        var paste = Item(L.T("Pegar"), GlyphPaste, (_, _) => { if (UiHooks.ReadClipboard() is { } text) box.SelectedText = text; });
        var all = Item(L.T("Seleccionar todo"), GlyphSelectAll, (_, _) => box.SelectAll());
        menu.Items.AddRange([cut, copy, paste, Separator(), all]);
        menu.Opening += (_, _) =>
        {
            var hidden = box is TextBox { UseSystemPasswordChar: true } or TextBox { PasswordChar: not '\0' };
            var selected = box.SelectionLength > 0 && !hidden;
            cut.Enabled = selected && !box.ReadOnly;
            copy.Enabled = selected;
            paste.Enabled = !box.ReadOnly && UiHooks.ReadClipboard() is { Length: > 0 };
            all.Enabled = box.TextLength > 0;
        };
        return menu;
    }

    private static void Copy(TextBoxBase box)
    {
        if (box.SelectionLength > 0)
            UiHooks.WriteClipboard(box.SelectedText);
    }

    public static ToolStripSeparator Separator() => new()
    {
        AutoSize = false,
        Height = 9,                 // 4 + 1 + 4: márgenes de 8·4 alrededor de la línea
        Margin = Padding.Empty,
    };

    // Contenedor: fondo de tarjeta, relleno de 4 (+1 del borde), sin sombra y con las esquinas
    // recortadas a 10 px; los submenús llevan el mismo contenedor con 220 de ancho mínimo.
    internal static void Style(ToolStripDropDownMenu menu, int minWidth)
    {
        menu.Renderer = Renderer;
        menu.DropShadowEnabled = false;
        menu.ShowImageMargin = false;
        menu.ShowCheckMargin = false;
        menu.Font = Renderer.Palette.TextFont;
        menu.BackColor = Renderer.Palette.Card;
        menu.ForeColor = Renderer.Palette.Text;
        menu.Opening += (_, _) => Measure(menu, minWidth);
        menu.SizeChanged += (_, _) => Round(menu);
        menu.ItemAdded += (_, e) => { if (e.Item is not null) e.Item.Margin = Padding.Empty; };
    }

    // Alto de 32 px por elemento (relleno de 6 + 1 que añade WinForms, texto y lo mismo abajo) y ancho del menú: relleno 8, columna de icono de
    // 26 px, texto, la columna de la flecha o de la marca si hace falta y 10 a la derecha. WinForms
    // da a todos los elementos de un menú el mismo ancho base (el del texto más largo y sus
    // márgenes) más su relleno, y no lo estira al del menú: se fija el ancho mínimo del menú y se
    // completa cada elemento con relleno a la derecha hasta el ancho útil. Cada fila la pinta el
    // renderizador dentro de ese ancho (ver SocMenuRenderer.Row).
    internal static void Measure(ToolStripDropDownMenu menu, int minWidth)
    {
        var items = menu.Items.OfType<ToolStripMenuItem>().ToList();
        int width = minWidth;
        foreach (var mi in items)
        {
            mi.Padding = new Padding(0, 6, 0, 6);
            var text = TextRenderer.MeasureText(mi.Text ?? "", Renderer.Palette.TextFont, Size.Empty,
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            int tail = mi.HasDropDownItems || mi.Checked ? 22 : 0;
            width = Math.Max(width, menu.Padding.Horizontal + 8 + 26 + text.Width + tail + 10);
        }
        if (items.Count == 0) return;

        menu.PerformLayout();
        int baseWidth = items.Max(i => i.Width);
        int row = Math.Max(width - menu.Padding.Horizontal, baseWidth);
        menu.MinimumSize = new Size(row + menu.Padding.Horizontal, 0);
        // Los elementos empiezan en x = 0 (no en el relleno): llegan hasta el final del ancho útil.
        int extra = menu.Padding.Left - items[0].Bounds.X + row - baseWidth;
        foreach (var mi in items)
            mi.Padding = new Padding(0, 6, Math.Max(0, extra), 6);
        menu.PerformLayout();
    }

    private static void Round(ToolStripDropDown menu)
    {
        if (menu.Width <= 0 || menu.Height <= 0) return;
        using var path = SocMenuRenderer.RoundedRect(new RectangleF(0, 0, menu.Width, menu.Height), 10);
        var old = menu.Region;
        menu.Region = new Region(path);
        old?.Dispose();
    }

    internal static string Check => GlyphCheck;
    internal static string Arrow => GlyphArrow;
}

/// <summary>Menú contextual con el aspecto común (ancho mínimo 240).</summary>
internal sealed class SocContextMenu : ContextMenuStrip
{
    public SocContextMenu() => SocMenu.Style(this, 240);

    // 1 del borde + 4 de relleno. Los menús de WinForms rehacen Padding con su valor por defecto
    // en cada disposición, así que se cambia ese valor y no la propiedad.
    protected override Padding DefaultPadding => new(5);
}

/// <summary>Submenú con el mismo contenedor (ancho mínimo 220).</summary>
internal sealed class SocDropDownMenu : ToolStripDropDownMenu
{
    public SocDropDownMenu() => SocMenu.Style(this, 220);

    protected override Padding DefaultPadding => new(5);
}

/// <summary>Elemento de menú con su icono plano (glifo) y si la acción es destructiva.</summary>
internal sealed class SocMenuItem : ToolStripMenuItem
{
    public SocMenuItem(string text, string glyph, bool danger) : base(text)
    {
        Glyph = glyph;
        Danger = danger;
        Margin = Padding.Empty;
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string Glyph { get; set; }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Danger { get; set; }

    // Los submenús se abren a la derecha con el mismo contenedor.
    protected override ToolStripDropDown CreateDefaultDropDown() => new SocDropDownMenu { OwnerItem = this };
}

/// <summary>
/// Colores del menú con los nombres de recurso de ScreenShare (CardBackground, Separator,
/// SelectionSurface, TextPrimary, PrimaryText, Danger), en claro u oscuro según el tema de Windows.
/// </summary>
internal sealed record SocMenuPalette(Color Card, Color Separator, Color Selection, Color Text, Color Accent, Color Danger)
{
    public static readonly SocMenuPalette Light = new(
        Hex(0xFFFFFF), Hex(0xC7C4D8), Hex(0xE4E1FF), Hex(0x191C1D), Hex(0x3525CD), Hex(0xBA1A1A));

    public static readonly SocMenuPalette Dark = new(
        Hex(0x201F27), Hex(0x48454F), Hex(0x2E2A55), Hex(0xE6E1E9), Hex(0xA9A3FF), Hex(0xBA1A1A));

    public Font TextFont { get; } = new("Segoe UI", 13f, GraphicsUnit.Pixel);
    public Font IconFont { get; } = new(IconFamily(), 14f, GraphicsUnit.Pixel);
    public Font ArrowFont { get; } = new(IconFamily(), 10f, GraphicsUnit.Pixel);

    public static SocMenuPalette FromWindows() => WindowsUsesDarkMode() ? Dark : Light;

    private static Color Hex(int rgb) => Color.FromArgb(0xFF, (rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);

    // Segoe Fluent Icons (Windows 11) y, si no está, Segoe MDL2 Assets (Windows 10).
    internal static string IconFamily()
    {
        try
        {
            using var fonts = new InstalledFontCollection();
            if (fonts.Families.Any(f => f.Name == "Segoe Fluent Icons")) return "Segoe Fluent Icons";
        }
        catch { }
        return "Segoe MDL2 Assets";
    }

    internal static bool WindowsUsesDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch { return false; }
    }
}

/// <summary>Dibuja el contenedor, los elementos y los separadores como la plantilla WPF de ScreenShare.</summary>
internal sealed class SocMenuRenderer : ToolStripRenderer
{
    private const float DisabledOpacity = 0.45f;

    public SocMenuRenderer(SocMenuPalette palette) => Palette = palette;

    public SocMenuPalette Palette { get; }

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        e.Graphics.Clear(Palette.Card);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = RoundedRect(new RectangleF(0.5f, 0.5f, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1), 10);
        using var pen = new Pen(Palette.Separator, 1);
        g.DrawPath(pen, path);
    }

    // Sin columna gris de imágenes: el icono va en la columna de 26 px que pinta el elemento.
    protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected || !e.Item.Enabled) return;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = RoundedRect(Row(e.Item), 6);
        using var brush = new SolidBrush(Palette.Selection);
        g.FillPath(brush, path);
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        var item = e.Item;
        var g = e.Graphics;
        bool enabled = item.Enabled;
        var back = item.Selected && enabled ? Palette.Selection : Palette.Card;

        // Icono: glifo de 14 px en el color de acento (rojo si es destructivo), alineado a la izquierda.
        if (item is SocMenuItem s && !string.IsNullOrEmpty(s.Glyph))
        {
            var color = Fade(s.Danger ? Palette.Danger : Palette.Accent, back, enabled);
            TextRenderer.DrawText(g, s.Glyph, Palette.IconFont, new Rectangle(Row(item).Left + 8, 0, 26, item.Height), color, back,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }

        // Texto de 13 px en el color principal; la flecha o la marca, en la última columna.
        var row = Row(item);
        bool hasTail = item is ToolStripMenuItem m && (m.HasDropDownItems || m.Checked);
        int right = row.Right - 10 - (hasTail ? 22 : 0);
        var textRect = new Rectangle(row.Left + 8 + 26, 0, Math.Max(0, right - row.Left - 34), item.Height);
        TextRenderer.DrawText(g, item.Text, Palette.TextFont, textRect, Fade(Palette.Text, back, enabled), back,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.EndEllipsis | TextFormatFlags.HidePrefix | TextFormatFlags.NoPadding);

        if (item is ToolStripMenuItem mi && mi.Checked && !mi.HasDropDownItems)
        {
            TextRenderer.DrawText(g, SocMenu.Check, Palette.IconFont, new Rectangle(row.Right - 10 - 14, 0, 14, item.Height),
                Fade(Palette.Accent, back, enabled), back,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }
    }

    // El icono y la marca los dibuja OnRenderItemText; WinForms no pinta los suyos.
    protected override void OnRenderItemImage(ToolStripItemImageRenderEventArgs e) { }
    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e) { }

    // Flecha › de submenú (glifo E76C de 10 px).
    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        if (e.Item is null) return;
        var item = e.Item;
        var back = item.Selected && item.Enabled ? Palette.Selection : Palette.Card;
        TextRenderer.DrawText(e.Graphics, SocMenu.Arrow, Palette.ArrowFont, new Rectangle(Row(item).Right - 10 - 10, 0, 10, item.Height),
            Fade(Palette.Text, back, item.Enabled), back,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
    }

    // Separador: línea de 1 px del color de separador con márgenes de 8·4.
    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        var row = Row(e.Item);
        int y = e.Item.Height / 2;
        using var pen = new Pen(Palette.Separator, 1);
        e.Graphics.DrawLine(pen, row.Left + 8, y, row.Right - 9, y);
    }

    // Fila del elemento en sus propias coordenadas: el área útil del menú (dentro del borde y del
    // relleno), porque WinForms coloca los elementos de un menú en x = 0 y con su propio ancho.
    internal static Rectangle Row(ToolStripItem item)
    {
        if (item.Owner is not { } owner) return new Rectangle(0, 0, item.Width, item.Height);
        var area = owner.DisplayRectangle;
        return new Rectangle(area.Left - item.Bounds.X, 0, area.Width, item.Height);
    }

    // Desactivado al 45 %: TextRenderer no admite transparencia, así que se mezcla con el fondo.
    private static Color Fade(Color fore, Color back, bool enabled)
    {
        if (enabled) return fore;
        static int Mix(int f, int b) => (int)Math.Round(b + (f - b) * DisabledOpacity);
        return Color.FromArgb(Mix(fore.R, back.R), Mix(fore.G, back.G), Mix(fore.B, back.B));
    }

    internal static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        float d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
