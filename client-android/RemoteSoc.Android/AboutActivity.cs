using Android.App;
using Android.Content;
using Android.Content.Res;
using Android.Graphics;
using Android.OS;
using Android.Views;
using Android.Widget;
using RemoteSoc.Protocol;
using Orientation = Android.Widget.Orientation;

namespace RemoteSoc.Android;

/// <summary>
/// «Acerca de», con las mismas tarjetas, medidas y colores que en las demás aplicaciones del catálogo (constitución, A.9):
/// cabecera, novedades, contacto, otras versiones, idioma, privacidad, licencia y aviso legal.
/// </summary>
[Activity(Exported = false)]
public sealed class AboutActivity : Activity
{
    private LinearLayout _page = null!;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        ActionBar?.Hide();
        AndroidConfig.Load(this);   // el idioma elegido, si Android ha vuelto a abrir la aplicación aquí
        Title = S.T("Acerca de", "About");
        var root = new LinearLayout(this) { Orientation = Orientation.Vertical };
        root.SetBackgroundColor(AndroidTheme.Bg(this));

        var bar = AndroidTheme.Header(this);
        var back = AndroidTheme.IconButton(this, Resource.Drawable.ic_back, S.T("Volver", "Back"), Color.White);
        back.Click += (_, _) => Finish();
        bar.AddView(back);
        var title = Text(Title!, 20, Color.White, bold: true);
        title.SetPadding(Dp(8), 0, 0, 0);
        bar.AddView(title);
        root.AddView(bar);
        AndroidTheme.FitSystemBars(root, bar);

        _page = new LinearLayout(this) { Orientation = Orientation.Vertical };
        _page.SetPadding(Dp(16), Dp(16), Dp(16), Dp(4));
        _page.SetClipToPadding(false);
        var scroll = new ScrollView(this);
        scroll.AddView(_page);
        root.AddView(scroll, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1f));
        Fill();
        SetContentView(root);
    }

    private void Fill()
    {
        Color primary = AndroidTheme.PrimaryText(this), soft = AndroidTheme.SubText(this), body = AndroidTheme.Text(this);

        var head = Card(30, 25);
        var logo = new ImageView(this);
        logo.SetImageResource(Resource.Mipmap.appicon);
        head.AddView(logo, new LinearLayout.LayoutParams(Dp(84), Dp(84)) { Gravity = GravityFlags.CenterHorizontal });
        Add(head, Text("RemoteSoc", 26, primary, bold: true, center: true), 10);
        Add(head, Text(S.T("Versión ", "Version ") + AppVersion.Current, 15, soft, center: true), 10);
        Add(head, Text(S.T("Control remoto de tus equipos con tu propio servidor", "Remote control of your computers with your own server"), 12, soft, center: true), 10);
        Add(head, Text("Socratic", 12, soft, center: true), 18);

        var news = Card();
        news.AddView(Heading(Resource.Drawable.ic_news, S.T("Novedades", "What's new"), primary));
        Add(news, Outline(Resource.Drawable.ic_news, S.T("Ver las novedades", "See what's new"), () => MainActivity.ShowNews(this)), 12);

        var contact = Card();
        contact.AddView(Heading(Resource.Drawable.ic_mail, S.T("Contacto", "Contact"), primary));
        Add(contact, Outline(0, AppTexts.ContactEmail, () => MainActivity.Browse(this, new Intent(Intent.ActionSendto, global::Android.Net.Uri.Parse("mailto:" + AppTexts.ContactEmail + "?subject=RemoteSoc")))), 12);
        Add(contact, Text(S.T("Toca para enviar un correo electrónico", "Tap to send an email"), 12, soft, center: true), 12);

        var also = Card();
        also.AddView(Heading(Resource.Drawable.ic_computer, S.T("También disponible en", "Also available on"), primary));
        Add(also, Outline(Resource.Drawable.ic_code, S.T("Todas las versiones en GitHub (APK y EXE)", "All versions on GitHub (APK and EXE)"),
            () => MainActivity.Browse(this, new Intent(Intent.ActionView, global::Android.Net.Uri.Parse(AppTexts.SourceUrl + "/releases")))), 12);

        var language = Card();
        language.AddView(Heading(Resource.Drawable.ic_language, S.T("Idioma", "Language"), primary));
        var pair = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        foreach (var (code, name, flag) in new[] { ("es", "Español", Resource.Drawable.ic_flag_es), ("en", "English", Resource.Drawable.ic_flag_us) })
        {
            var b = LanguageButton(name, flag, code == S.Language, () => { S.Chosen = code; AndroidConfig.Set(this, "language", code); Recreate(); });
            pair.AddView(b, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.MatchParent, 1f) { LeftMargin = code == "en" ? Dp(10) : 0 });
        }
        Add(language, pair, 12);
        Add(language, Text(S.T("Selecciona tu idioma preferido", "Select your preferred language"), 12, soft, center: true), 12);

        var legal = AppTexts.Legal(S.Language);
        var privacy = Card();
        privacy.AddView(Heading(Resource.Drawable.ic_lock, legal[0].Title, AndroidTheme.SuccessText(this)));
        foreach (var line in legal[0].Lines) Add(privacy, Paragraph(line, body), 10);

        var license = Card();
        license.AddView(Heading(Resource.Drawable.ic_license, legal[1].Title, primary));
        foreach (var line in legal[1].Lines.SkipLast(1)) Add(license, Paragraph(line, body), 10);
        Add(license, Text(legal[1].Lines[^1], 11, soft), 10);

        var notice = Card();
        notice.AddView(Heading(Resource.Drawable.ic_legal, legal[2].Title, AndroidTheme.Danger(this)));
        var surface = new LinearLayout(this) { Orientation = Orientation.Vertical };
        surface.Background = AndroidTheme.Rounded(AndroidTheme.WarningSurface(this), Dp(8));
        surface.SetPadding(Dp(15), Dp(5), Dp(15), Dp(15));
        foreach (var line in legal[2].Lines.SkipLast(1)) Add(surface, Paragraph(line, body), 10);
        var warning = new LinearLayout(this) { Orientation = Orientation.Horizontal, Background = AndroidTheme.Rounded(Color.Rgb(0xBA, 0x1A, 0x1A), Dp(6)) };
        warning.SetGravity(GravityFlags.Center);
        warning.SetPadding(Dp(12), Dp(12), Dp(12), Dp(12));
        warning.AddView(Icon(Resource.Drawable.ic_warning, Color.White), new LinearLayout.LayoutParams(Dp(20), Dp(20)) { RightMargin = Dp(8) });
        warning.AddView(Text(legal[2].Lines[^1], 13, Color.White, bold: true));
        Add(surface, warning, 10);
        Add(notice, surface, 12);

        var close = Pill(Resource.Drawable.ic_back, S.T("Volver", "Back"), 15, Color.White, bold: true, minHeight: 48);
        close.Background = AndroidTheme.Rounded(AndroidTheme.Primary, Dp(10));
        close.Click += (_, _) => Finish();
        Add(_page, close, 4);
        ((LinearLayout.LayoutParams)close.LayoutParameters!).BottomMargin = Dp(16);
    }

    // --- Piezas ---

    private int Dp(float dp) => AndroidTheme.Dp(this, dp);

    private LinearLayout Card(int horizontal = 25, int vertical = 20)
    {
        var card = new LinearLayout(this) { Orientation = Orientation.Vertical, Background = AndroidTheme.Rounded(AndroidTheme.Surface(this), Dp(16)), Elevation = Dp(2) };
        card.SetPadding(Dp(horizontal), Dp(vertical), Dp(horizontal), Dp(vertical));
        _page.AddView(card, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { BottomMargin = Dp(16) });
        return card;
    }

    private void Add(LinearLayout to, View view, int gap) =>
        to.AddView(view, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Dp(gap) });

    private TextView Text(string text, float size, Color color, bool bold = false, bool center = false)
    {
        var t = new TextView(this) { Text = text, TextSize = size };
        t.SetTextColor(color);
        if (bold) t.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        if (center) t.Gravity = GravityFlags.CenterHorizontal;
        return t;
    }

    private TextView Paragraph(string text, Color color)
    {
        var t = Text(text, 13, color);
        t.SetLineSpacing(0, 1.2f);
        return t;
    }

    private ImageView Icon(int icon, Color color)
    {
        var i = new ImageView(this);
        i.SetImageResource(icon);
        i.SetColorFilter(color);
        return i;
    }

    private LinearLayout Heading(int icon, string text, Color color)
    {
        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        row.SetGravity(GravityFlags.CenterVertical);
        row.AddView(Icon(icon, color), new LinearLayout.LayoutParams(Dp(22), Dp(22)) { RightMargin = Dp(10) });
        var t = Text(text, 18, color, bold: true);
        if (OperatingSystem.IsAndroidVersionAtLeast(28)) t.AccessibilityHeading = true;
        row.AddView(t);
        return row;
    }

    /// <summary>Botón con su icono pegado al texto, los dos en el centro.</summary>
    private LinearLayout Pill(int icon, string text, float size, Color color, bool bold = false, int minHeight = 45, bool tint = true)
    {
        var b = new LinearLayout(this) { Orientation = Orientation.Horizontal, Clickable = true, Focusable = true, ContentDescription = text };
        b.SetGravity(GravityFlags.Center);
        b.SetPadding(Dp(10), Dp(10), Dp(10), Dp(10));
        b.SetMinimumHeight(Dp(minHeight));
        if (icon != 0)
        {
            var i = new ImageView(this);
            i.SetImageResource(icon);
            if (tint) i.SetColorFilter(color);
            b.AddView(i, new LinearLayout.LayoutParams(Dp(22), Dp(22)) { RightMargin = Dp(8) });
        }
        b.AddView(Text(text, size, color, bold, center: true), new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent));
        var ripple = new global::Android.Util.TypedValue();
        Theme!.ResolveAttribute(global::Android.Resource.Attribute.SelectableItemBackground, ripple, true);
        if (OperatingSystem.IsAndroidVersionAtLeast(23)) b.Foreground = GetDrawable(ripple.ResourceId);
        return b;
    }

    private LinearLayout Outline(int icon, string text, Action click)
    {
        var b = Pill(icon, text, 14, AndroidTheme.PrimaryText(this));
        b.Background = AndroidTheme.Rounded(Color.Transparent, Dp(8), AndroidTheme.PrimaryText(this), Math.Max(1, Dp(1)));
        b.Click += (_, _) => click();
        return b;
    }

    private LinearLayout LanguageButton(string name, int flag, bool active, Action chosen)
    {
        var b = Pill(flag, name, 14, active ? Color.White : AndroidTheme.PrimaryText(this), bold: active, minHeight: 48, tint: false);
        b.Background = active ? AndroidTheme.Rounded(AndroidTheme.Primary, Dp(10)) : AndroidTheme.Rounded(Color.Transparent, Dp(8), AndroidTheme.PrimaryText(this), Math.Max(1, Dp(1)));
        b.Selected = active;
        b.Click += (_, _) => { if (!active) chosen(); };
        return b;
    }
}
