using Android.Content;
using Android.Content.Res;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.OS;
using Android.Views;
using Android.Widget;

namespace RemoteSoc.Android;

/// <summary>Paleta sOCratic índigo en claro y oscuro (constitución, sección 24) y piezas comunes de las pantallas.</summary>
internal static class AndroidTheme
{
    public static bool IsDark(Context c) =>
        ((UiMode)((int)c.Resources!.Configuration!.UiMode & (int)UiMode.NightMask)) == UiMode.NightYes;

    public static readonly Color Primary = Color.Rgb(0x35, 0x25, 0xCD);
    public static readonly Color Canvas = Color.Rgb(0x14, 0x13, 0x18);
    public static readonly Color HeaderMuted = Color.Rgb(0xC3, 0xC0, 0xFF);
    public static readonly Color HeaderGood = Color.Rgb(0xBE, 0xFF, 0xD6);
    public static readonly Color HeaderWarning = Color.Rgb(0xFF, 0xE2, 0xB8);
    public static readonly Color HeaderBad = Color.Rgb(0xFF, 0xC4, 0xC4);
    public static readonly Color Success = Color.Rgb(0x27, 0xAE, 0x60);

    public static Color Danger(Context c) => IsDark(c) ? Color.Rgb(0xFF, 0xB4, 0xAB) : Color.Rgb(0xBA, 0x1A, 0x1A);
    public static Color SuccessText(Context c) => IsDark(c) ? Color.Rgb(0x8B, 0xE0, 0xAB) : Color.Rgb(0x1B, 0x7F, 0x3B);
    public static Color WarningSurface(Context c) => IsDark(c) ? Color.Rgb(0x2B, 0x1E, 0x1E) : Color.Rgb(0xFD, 0xF2, 0xF2);
    public static Color PrimaryText(Context c) => IsDark(c) ? Color.Rgb(0xA9, 0xA3, 0xFF) : Primary;
    public static Color Bg(Context c) => IsDark(c) ? Color.Rgb(0x14, 0x13, 0x18) : Color.Rgb(0xF8, 0xF9, 0xFA);
    public static Color Surface(Context c) => IsDark(c) ? Color.Rgb(0x20, 0x1F, 0x27) : Color.White;
    public static Color Text(Context c) => IsDark(c) ? Color.Rgb(0xE6, 0xE1, 0xE9) : Color.Rgb(0x19, 0x1C, 0x1D);
    public static Color SubText(Context c) => IsDark(c) ? Color.Rgb(0xC7, 0xC4, 0xD8) : Color.Rgb(0x46, 0x45, 0x55);
    public static Color Divider(Context c) => IsDark(c) ? Color.Rgb(0x48, 0x45, 0x4F) : Color.Rgb(0xC7, 0xC4, 0xD8);

    public static int Dp(Context c, float dp) => (int)(dp * c.Resources!.DisplayMetrics!.Density + 0.5f);

    public static GradientDrawable Rounded(Color fill, int radiusPx, Color? border = null, int borderPx = 0)
    {
        var d = new GradientDrawable();
        d.SetShape(ShapeType.Rectangle);
        d.SetColor(fill);
        d.SetCornerRadius(radiusPx);
        if (border is { } b) d.SetStroke(borderPx, b);
        return d;
    }

    /// <summary>Botón de icono de 48 dp, con su nombre para el lector de pantalla y al mantenerlo pulsado.</summary>
    public static ImageButton IconButton(Context c, int icon, string name, Color color)
    {
        var b = new ImageButton(c) { ContentDescription = name };
        b.SetImageResource(icon);
        b.SetColorFilter(color);
        b.SetScaleType(ImageView.ScaleType.Center);
        var ripple = new global::Android.Util.TypedValue();
        c.Theme!.ResolveAttribute(global::Android.Resource.Attribute.SelectableItemBackgroundBorderless, ripple, true);
        b.SetBackgroundResource(ripple.ResourceId);
        if (OperatingSystem.IsAndroidVersionAtLeast(26)) b.TooltipText = name;
        b.LayoutParameters = new LinearLayout.LayoutParams(Dp(c, 48), Dp(c, 48));
        return b;
    }

    /// <summary>Cabecera índigo.</summary>
    public static LinearLayout Header(Context c)
    {
        var bar = new LinearLayout(c) { Orientation = global::Android.Widget.Orientation.Horizontal };
        bar.SetBackgroundColor(Primary);
        bar.SetGravity(GravityFlags.CenterVertical);
        bar.SetPadding(Dp(c, 8), Dp(c, 4), Dp(c, 8), Dp(c, 4));
        return bar;
    }

    /// <summary>Android 15 y posteriores dibujan la app por debajo de las barras del sistema: se les deja su sitio,
    /// con el color de la cabecera arriba.</summary>
    public static void FitSystemBars(View root, View header, bool keyboard = false)
    {
        var (l, t, r, b) = (header.PaddingLeft, header.PaddingTop, header.PaddingRight, header.PaddingBottom);
        root.SetOnApplyWindowInsetsListener(new Listener((v, insets) =>
        {
            int left, top, right, bottom;
            if (OperatingSystem.IsAndroidVersionAtLeast(30))
            {
                var i = insets.GetInsets(WindowInsets.Type.SystemBars() | WindowInsets.Type.DisplayCutout() | (keyboard ? WindowInsets.Type.Ime() : 0));
                (left, top, right, bottom) = (i.Left, i.Top, i.Right, i.Bottom);
            }
            else
            {
#pragma warning disable CA1422
                (left, top, right, bottom) = (insets.SystemWindowInsetLeft, insets.SystemWindowInsetTop, insets.SystemWindowInsetRight, insets.SystemWindowInsetBottom);
#pragma warning restore CA1422
            }
            header.SetPadding(l + left, t + top, r + right, b);
            v.SetPadding(0, 0, 0, bottom);
            return insets;
        }));
    }

    private sealed class Listener(Func<View, WindowInsets, WindowInsets> apply) : Java.Lang.Object, View.IOnApplyWindowInsetsListener
    {
        public WindowInsets OnApplyWindowInsets(View v, WindowInsets insets) => apply(v, insets);
    }
}
