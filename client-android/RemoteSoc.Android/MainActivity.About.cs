using Android.Content;
using Android.Views;
using Android.Widget;
using RemoteSoc.Client;
using RemoteSoc.Protocol;

namespace RemoteSoc.Android;

/// <summary>«Acerca de», novedades y guía paso a paso.</summary>
public partial class MainActivity
{
    /// <summary>Al abrir: sin servidor todavía, la guía; tras una versión nueva, las novedades; si aún no ha salido, la guía.</summary>
    private void Welcome()
    {
        bool guideSeen = AndroidConfig.Get(this, "guide").Length > 0, empty = ServerAddresses.Parse(_cfg.Server).Count == 0;
        if (AndroidConfig.Get(this, "seen") != AppVersion.Current)
        {
            AndroidConfig.Set(this, "seen", AppVersion.Current);
            if (guideSeen || !empty) { ShowNews(); return; }
        }
        if (!guideSeen) ShowGuide(0);
    }

    private void ShowAbout()
    {
        var d = new SocDialog(this, S.T("Acerca de RemoteSoc", "About RemoteSoc"));
        var brand = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        brand.SetGravity(GravityFlags.CenterVertical);
        var logo = new ImageView(this);
        logo.SetImageResource(Resource.Mipmap.appicon);
        brand.AddView(logo, new LinearLayout.LayoutParams(Dp(56), Dp(56)) { RightMargin = Dp(12) });
        var name = Label("RemoteSoc v" + AppVersion.Current + "\nSocratic", 15);
        name.SetTextColor(AndroidTheme.Text(this));
        brand.AddView(name);
        d.Body.AddView(brand);
        d.AddText(S.T("Control remoto de tus equipos con tu propio servidor.", "Remote control of your computers with your own server."));
        d.AddAction(Resource.Drawable.ic_news, S.T("Novedades", "What's new"), ShowNews);
        d.AddAction(Resource.Drawable.ic_guide, S.T("Guía", "Guide"), () => ShowGuide(0));
        d.AddAction(Resource.Drawable.ic_code, S.T("Código en GitHub", "Code on GitHub"), () => Browse(new Intent(Intent.ActionView, global::Android.Net.Uri.Parse(AppTexts.SourceUrl))), close: false);
        d.AddAction(Resource.Drawable.ic_mail, S.T("Contacto", "Contact"), () => Browse(new Intent(Intent.ActionSendto, global::Android.Net.Uri.Parse("mailto:" + AppTexts.ContactEmail))), close: false);
        d.AddText(S.T("Idioma", "Language"), heading: true);
        d.AddLanguages(code => { S.Chosen = code; AndroidConfig.Set(this, "language", code); Recreate(); });
        foreach (var section in AppTexts.Legal(S.Language))
        {
            d.AddText(section.Title, heading: true);
            foreach (var line in section.Lines) d.AddText(line);
        }
        d.Show(S.T("Cerrar", "Close"), () => true, cancel: false);
    }

    private void Browse(Intent intent)
    {
        try { StartActivity(intent); }
        catch (ActivityNotFoundException) { Toast.MakeText(this, intent.DataString, ToastLength.Long)?.Show(); }   // sin aplicación que lo abra, al menos se ve
    }

    private void ShowNews()
    {
        var d = new SocDialog(this, S.T("Novedades de RemoteSoc", "What's new in RemoteSoc"));
        foreach (var version in AppTexts.News(S.Language))
        {
            d.AddText("v" + version.Title, heading: true);
            foreach (var line in version.Lines) d.AddText("•  " + line);
        }
        d.Show(S.T("Cerrar", "Close"), () => true, cancel: false);
    }

    // --- Guía (General 6.10) ---

    private sealed record GuideStep(string Title, string Text, bool Optional, Func<bool> Done, int Icon, string Button, Action Run);

    private List<GuideStep> GuideSteps()
    {
        var steps = new List<GuideStep>
        {
            new(S.T("Conecta con tu servidor", "Connect to your server"),
                S.T("Pon la dirección, la clave de acceso y la huella de tu servidor. Puedes pegarlas o importar el archivo que exporta su web.", "Enter the address, the access key and the fingerprint of your server. You can paste them or import the file exported by its web page."),
                false, () => ServerAddresses.Parse(_cfg.Server).Count > 0, Resource.Drawable.ic_quality, S.T("Abrir Ajustes", "Open Settings"), ShowSettings),
            new(S.T("Entra con tu usuario", "Sign in with your user"),
                S.T("Te lo da quien administra el servidor, en «Usuarios» de su web. La primera vez se pone también la aplicación de códigos.", "Whoever manages the server gives it to you, in “Users” on its web page. The first time you also set up the authenticator app."),
                false, () => _cfg.Session.Length > 0, Resource.Drawable.ic_user, S.T("Entrar", "Sign in"), ShowLogin),
            new(S.T("Contraseñas de los equipos", "Passwords of the computers"),
                S.T("Tráelas del servidor para no escribirlas. También se piden y se recuerdan la primera vez que controlas cada equipo.", "Get them from the server so you need not type them. They are also asked for and remembered the first time you control each computer."),
                true, () => _cfg.DevicePasswords.Count > 0, Resource.Drawable.ic_key, S.T("Ver cómo traerlas", "See how to get them"), ShowPasswords),
            new(S.T("Controla un equipo", "Control a computer"),
                S.T("Cierra la guía y toca un equipo de la lista. Tira de ella hacia abajo para actualizarla.", "Close the guide and tap a computer in the list. Pull it down to refresh it."),
                false, () => AndroidConfig.Get(this, "controlled").Length > 0, Resource.Drawable.ic_refresh, S.T("Actualizar la lista", "Refresh list"), () => _ = RefreshAsync()),
        };
        if (OperatingSystem.IsAndroidVersionAtLeast(26))
            steps.Add(new(S.T("Actualizaciones", "Updates"),
                S.T("RemoteSoc busca versiones nuevas al abrirse. Para instalarlas, Android pide que le des permiso una vez.", "RemoteSoc looks for new versions when it opens. To install them, Android asks you to allow it once."),
                true, () => OperatingSystem.IsAndroidVersionAtLeast(26) && PackageManager!.CanRequestPackageInstalls(), Resource.Drawable.ic_download, S.T("Dar permiso", "Allow"),
                () => Browse(new Intent(global::Android.Provider.Settings.ActionManageUnknownAppSources, global::Android.Net.Uri.Parse("package:" + PackageName)))));
        return steps;
    }

    private void ShowGuide(int index)
    {
        AndroidConfig.Set(this, "guide", "1");
        var steps = GuideSteps();
        var step = steps[index];
        bool last = index == steps.Count - 1;
        var d = new SocDialog(this, S.T("Guía", "Guide") + $" · {index + 1}/{steps.Count}");
        d.AddText(step.Title, heading: true);
        var state = d.AddText("");
        d.AddText(step.Text);
        d.AddAction(step.Icon, step.Button, step.Run, close: false);
        if (index > 0) d.Extra(Resource.Drawable.ic_back, S.T("Anterior", "Back"), () => { d.Close(); ShowGuide(index - 1); });
        void Check()
        {
            bool done = step.Done();
            state.Text = done ? S.T("Hecho", "Done") : step.Optional ? S.T("Opcional", "Optional") : S.T("Pendiente", "Pending");
            state.SetTextColor(done ? AndroidTheme.Success : AndroidTheme.SubText(this));
            state.PostDelayed(() => { if (state.IsAttachedToWindow) Check(); }, 1000);   // también al volver de otra pantalla
        }
        Check();
        d.Show(last ? S.T("Cerrar", "Close") : S.T("Siguiente", "Next"), () => { if (!last) ShowGuide(index + 1); return true; }, cancel: !last, icon: last ? 0 : Resource.Drawable.ic_next);
    }
}
