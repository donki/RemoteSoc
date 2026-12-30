using Android.App;
using Android.Graphics;
using Android.OS;
using Android.Text;
using Android.Views;
using Android.Widget;
using RemoteSoc.Client;
using RemoteSoc.Protocol;

namespace RemoteSoc.Android;

/// <summary>
/// Pantalla principal del cliente Android (controlador): muestra directamente la lista de
/// equipos online. La configuración (servidor, credenciales, contraseña de conexión) se edita
/// en Ajustes y se guarda en SharedPreferences. Colores comunes, en claro y oscuro.
/// </summary>
[Activity(Label = "RemoteSoc", MainLauncher = true)]
public partial class MainActivity : Activity
{
    private TextView _status = null!;
    private TextView _empty = null!;
    private ListView _list = null!;
    private AndroidX.SwipeRefreshLayout.Widget.SwipeRefreshLayout _pull = null!;

    private AndroidConfig _cfg = null!;
    private RemoteSocApiClient? _api;
    private List<DeviceInfo> _devices = [];
    private readonly string _deviceId = "ANDROID-" + (Build.Model?.Replace(' ', '-') ?? "device");

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        ActionBar?.Hide();
        _cfg = AndroidConfig.Load(this);

        var root = new LinearLayout(this) { Orientation = Orientation.Vertical };
        root.SetBackgroundColor(AndroidTheme.Bg(this));

        var bar = AndroidTheme.Header(this);
        var brand = new TextView(this) { Text = "RemoteSoc", TextSize = 20 };
        brand.SetTextColor(Color.White);
        brand.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        brand.SetSingleLine(true);
        brand.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f) { LeftMargin = Dp(8) };
        bar.AddView(brand);
        var refresh = AndroidTheme.IconButton(this, Resource.Drawable.ic_refresh, S.T("Actualizar la lista", "Refresh list"), Color.White);
        refresh.Click += (_, _) => _ = RefreshAsync();
        bar.AddView(refresh);
        var keys = AndroidTheme.IconButton(this, Resource.Drawable.ic_key, S.T("Contraseñas de los equipos", "Passwords of the computers"), Color.White);
        keys.Click += (_, _) => ShowPasswords();
        bar.AddView(keys);
        var settings = AndroidTheme.IconButton(this, Resource.Drawable.ic_quality, S.T("Ajustes", "Settings"), Color.White);
        settings.Click += (_, _) => ShowSettings();
        bar.AddView(settings);
        var about = AndroidTheme.IconButton(this, Resource.Drawable.ic_info, S.T("Acerca de RemoteSoc", "About RemoteSoc"), Color.White);
        about.Click += (_, _) => ShowAbout();
        bar.AddView(about);
        root.AddView(bar);
        AndroidTheme.FitSystemBars(root, bar);

        _status = Label("", 14);
        _status.SetPadding(Dp(16), Dp(12), Dp(16), Dp(8));
        root.AddView(_status);

        _empty = Label("", 14);
        _empty.Visibility = ViewStates.Gone;
        _empty.SetPadding(Dp(16), Dp(24), Dp(16), 0);
        root.AddView(_empty);

        _list = new ListView(this) { Divider = null, DividerHeight = 0 };
        _list.ItemClick += OnDeviceClick;
        _pull = new(this);
        _pull.SetColorSchemeColors(AndroidTheme.PrimaryText(this).ToArgb());
        _pull.SetProgressBackgroundColorSchemeColor(AndroidTheme.Surface(this).ToArgb());
        _pull.Refresh += (_, _) => _ = RefreshAsync();
        _pull.AddView(_list, new ViewGroup.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        root.AddView(_pull, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1f));

        SetContentView(root);
        Welcome();
        if (ServerAddresses.Parse(_cfg.Server).Count == 0) { _status.Text = S.T("Falta el servidor: ponlo en Ajustes.", "No server yet: enter it in Settings."); return; }

        _ = RefreshAsync();
        _ = CheckForUpdateAsync();
    }

    private int Dp(float dp) => AndroidTheme.Dp(this, dp);

    private TextView Label(string text, float size)
    {
        var t = new TextView(this) { Text = text, TextSize = size };
        t.SetTextColor(AndroidTheme.SubText(this));
        return t;
    }

    private HttpClient CreateHttp() => RemoteSocHttp.Create(_cfg.Server, _cfg.AcceptSelfSignedCerts, accessKey: _cfg.AccessKey, certSha256: _cfg.ServerCertSha256);

    // --- Autoactualización ---
    //
    // Al arrancar busca una versión más nueva, en el servidor y en GitHub; comprobada la firma, el sistema
    // pregunta al usuario si la instala.
    private async Task CheckForUpdateAsync()
    {
        try
        {
            int seed = _deviceId.GetHashCode();
            var rnd = new Random(seed);
            await Task.Delay(TimeSpan.FromSeconds(10 + rnd.Next(0, 60)));

            using var http = CreateHttp();
            var upd = new UpdateClient(new RemoteSocApiClient(http), "android");

            var dir = new Java.IO.File(GetExternalFilesDir(null), "updates");
            dir.Mkdirs();
            var dest = new Java.IO.File(dir, "RemoteSoc-update.apk").AbsolutePath;

            var version = await upd.FetchAsync(dest, seed, v => RunOnUiThread(() =>
                Toast.MakeText(this, S.T("Descargando la actualización v", "Downloading update v") + v + "…", ToastLength.Short)?.Show()));
            if (version is not null) RunOnUiThread(() => InstallApk(dest));
        }
        catch (Exception ex) { global::Android.Util.Log.Warn("RemoteSoc", $"Sin comprobar actualizaciones: {ex.Message}"); /* se reintenta en el próximo arranque */ }
    }

    private void InstallApk(string path)
    {
        try
        {
            var file = new Java.IO.File(path);
            var uri = AndroidX.Core.Content.FileProvider.GetUriForFile(this, $"{PackageName}.fileprovider", file);
            var install = new global::Android.Content.Intent(global::Android.Content.Intent.ActionView);
            install.SetDataAndType(uri, "application/vnd.android.package-archive");
            // Dentro de nuestra tarea, no en una nueva: con NewTask, Android volvía a sacar la pantalla de una
            // instalación anterior fallida en vez de abrir esta.
            install.AddFlags(global::Android.Content.ActivityFlags.GrantReadUriPermission);
            StartActivity(install);
        }
        catch (Exception ex)
        {
            global::Android.Util.Log.Error("RemoteSoc", $"No se pudo instalar la actualización: {ex}");
            Toast.MakeText(this, S.T("No se pudo instalar la actualización.", "The update could not be installed."), ToastLength.Long)?.Show();
        }
    }

    // --- Ajustes ---

    private const InputTypes Hidden = InputTypes.ClassText | InputTypes.TextVariationPassword;
    private const InputTypes Shown = InputTypes.ClassText | InputTypes.TextVariationVisiblePassword;

    /// <summary>Casilla con su nombre encima y, si es una contraseña, el ojo para verla.</summary>
    private EditText AddField(LinearLayout to, string label, string value, bool secret = false)
    {
        var caption = Label(label, 13);
        caption.SetPadding(0, Dp(10), 0, 0);
        to.AddView(caption);
        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        row.SetGravity(GravityFlags.CenterVertical);
        var e = new EditText(this) { InputType = secret ? Hidden : InputTypes.ClassText | InputTypes.TextVariationUri, Text = value, ContentDescription = label };
        e.SetSingleLine(true);
        e.SetTextColor(AndroidTheme.Text(this));
        e.BackgroundTintList = global::Android.Content.Res.ColorStateList.ValueOf(AndroidTheme.PrimaryText(this));
        if (secret) e.TransformationMethod = global::Android.Text.Method.PasswordTransformationMethod.Instance;
        e.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f);
        row.AddView(e);
        if (secret)
        {
            var eye = AndroidTheme.IconButton(this, Resource.Drawable.ic_eye, S.T("Ver la contraseña", "Show password"), AndroidTheme.SubText(this));
            bool visible = false;
            eye.Click += (_, _) =>
            {
                visible = !visible;
                e.TransformationMethod = visible ? null : global::Android.Text.Method.PasswordTransformationMethod.Instance;
                eye.SetColorFilter(visible ? AndroidTheme.PrimaryText(this) : AndroidTheme.SubText(this));
                e.SetSelection(e.Text!.Length);
            };
            row.AddView(eye);
        }
        to.AddView(row);
        return e;
    }

    private void ShowSettings()
    {
        var dialog = new SocDialog(this, S.T("Ajustes", "Settings"));
        var layout = dialog.Body;
        var server = AddField(layout, S.T("Servidor (varias direcciones, separadas por «;»)", "Server (several addresses, separated by “;”)"), _cfg.Server);
        var key = AddField(layout, S.T("Clave de acceso del servidor", "Server access key"), _cfg.AccessKey, secret: true);
        var cert = AddField(layout, S.T("Huella SHA-256 del certificado", "Certificate SHA-256 fingerprint"), _cfg.ServerCertSha256);
        if (_cfg.Session.Length > 0)
            dialog.AddAction(Resource.Drawable.ic_user, S.T($"Cerrar la sesión de «{_cfg.User}»", $"Sign out “{_cfg.User}”"), () => _ = SignOutAsync());
        dialog.AddAction(Resource.Drawable.ic_guide, S.T("Guía", "Guide"), () => ShowGuide(0));
        var passwords = new Dictionary<string, string>();   // las que vengan en una configuración pegada
        var version = Label("RemoteSoc v" + AppVersion.Current, 12);
        version.SetPadding(0, Dp(12), 0, 0);
        layout.AddView(version);
        dialog.Extra(Resource.Drawable.ic_paste, S.T("Pegar configuración", "Paste settings"), () =>
        {
            var clip = (global::Android.Content.ClipboardManager)GetSystemService(ClipboardService)!;
            if (AndroidConfig.Parse(clip.PrimaryClip?.GetItemAt(0)?.CoerceToText(this)) is not { } v)
            {
                Toast.MakeText(this, S.T("Copia antes el texto de la configuración (el JSON que empieza por «{»).", "First copy the settings text (the JSON starting with “{”)."), ToastLength.Long)?.Show();
                return;
            }
            foreach (var (box, name) in new[] { (server, "Server"), (key, "AccessKey"), (cert, "ServerCertSha256") })
                if (v.TryGetValue(name, out var text)) box.Text = text;
            passwords = AndroidConfig.ParsePasswords(clip.PrimaryClip?.GetItemAt(0)?.CoerceToText(this));
        });
        dialog.Extra(Resource.Drawable.ic_download, S.T("Importar un archivo", "Import a file"), () => { dialog.Close(); PickFile(); });
        dialog.Show(S.T("Guardar", "Save"), () =>
        {
            if (ServerAddresses.Parse(server.Text).Count == 0) { server.Error = S.T("Escríbelo como https://IP:puerto", "Write it as https://IP:port"); server.RequestFocus(); return false; }
            if ((_cfg.Server, _cfg.ServerCertSha256) != (server.Text!.Trim(), cert.Text!.Trim())) _cfg.Session = "";   // la sesión no se manda a otro servidor
            (_cfg.Server, _cfg.AccessKey, _cfg.ServerCertSha256) = (server.Text!.Trim(), key.Text!.Trim(), cert.Text!.Trim());
            foreach (var (id, password) in passwords) _cfg.DevicePasswords[id] = password;
            _cfg.Save(this);
            _api = null; // con lo nuevo, otra conexión
            _ = RefreshAsync();
            return true;
        });
    }

    // --- Lista y conexión ---

    private static string Explain(Exception ex) => (ex as HttpRequestException)?.StatusCode switch
    {
        System.Net.HttpStatusCode.Unauthorized => S.T("Tu sesión se ha cerrado. Entra otra vez.", "You have been signed out. Sign in again."),
        System.Net.HttpStatusCode.Forbidden => S.T("La contraseña de conexión no es correcta o el equipo se ha desconectado.", "The connection password is wrong or the computer has gone offline."),
        System.Net.HttpStatusCode.TooManyRequests => S.T("Demasiados intentos con claves erróneas. Espera cinco minutos.", "Too many attempts with wrong credentials. Wait five minutes."),
        _ => S.T("No se llega al servidor. Comprueba la red y la dirección en Ajustes.", "The server cannot be reached. Check the network and the address in Settings."),
    };

    private async Task RefreshAsync()
    {
        try
        {
            if (_cfg.Session.Length == 0) { NeedSignIn(expired: false); return; }
            _status.Text = S.T("Conectando…", "Connecting…");
            if (_api is null)
            {
                var api = new RemoteSocApiClient(CreateHttp());
                api.Resume(_cfg.Session);
                _api = api;
            }
            _devices = (await _api.ListDevicesAsync()).Where(d => d.DeviceId != _deviceId && d.Kind != ClientKind.Gateway)   // el servidor no tiene pantalla
                .OrderBy(d => d.Group.Length == 0).ThenBy(d => d.Group).ThenBy(d => d.Alias).ToList();
            _list.Adapter = new DeviceAdapter(this, _devices);
            _status.Text = _devices.Count == 1 ? S.T("1 equipo conectado", "1 computer online") : _devices.Count + S.T(" equipos conectados", " computers online");
            _empty.Text = S.T("No hay ningún equipo conectado.", "No computers online.");
            _empty.Visibility = _devices.Count == 0 ? ViewStates.Visible : ViewStates.Gone;
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Unauthorized) { NeedSignIn(expired: true); }
        catch (Exception ex)
        {
            global::Android.Util.Log.Warn("RemoteSoc", $"Sin lista de equipos: {ex}");
            _api = null;
            _status.Text = Explain(ex);
        }
        finally { _pull.Refreshing = false; }
    }

    // --- Contraseñas de los equipos: del servidor o de un archivo exportado en su web ---

    private const int PickExport = 7;

    private void ShowPasswords()
    {
        var dialog = new SocDialog(this, S.T("Contraseñas de los equipos", "Passwords of the computers"));
        dialog.AddAction(Resource.Drawable.ic_download, S.T("Traer las del servidor", "Get them from the server"), () => _ = FetchPasswordsAsync());
        dialog.AddAction(Resource.Drawable.ic_paste, S.T("Importar un archivo", "Import a file"), PickFile);
        dialog.AddAction(Resource.Drawable.ic_key, S.T("Copiar el código de este dispositivo", "Copy the code of this device"), CopyImportCode);
        dialog.Show(S.T("Cerrar", "Close"), () => true, cancel: false);
    }

    /// <summary>El código con el que la web del servidor cifra un archivo que solo se abre aquí. Se copia y se ofrece compartirlo.</summary>
    private void CopyImportCode()
    {
        var code = _cfg.ImportCode(this);
        ((global::Android.Content.ClipboardManager)GetSystemService(ClipboardService)!).PrimaryClip = global::Android.Content.ClipData.NewPlainText("RemoteSoc", code);
        Toast.MakeText(this, S.T("Código copiado: pégalo en «Exportar» en la web del servidor", "Code copied: paste it in “Export” on the server web page"), ToastLength.Long)?.Show();
        var send = new global::Android.Content.Intent(global::Android.Content.Intent.ActionSend).SetType("text/plain")!.PutExtra(global::Android.Content.Intent.ExtraText, code);
        StartActivity(global::Android.Content.Intent.CreateChooser(send, S.T("Enviar el código", "Send the code")));
    }

    private async Task FetchPasswordsAsync()
    {
        try
        {
            if (_api is null) await RefreshAsync();
            if (_api is null) return;   // RefreshAsync ya ha dicho por qué
            Import(new ConfigExport { DevicePasswords = await _api.ListPasswordsAsync() });
        }
        catch (Exception ex)
        {
            global::Android.Util.Log.Warn("RemoteSoc", $"Sin contraseñas: {ex}");
            _status.Text = ex is HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound }
                ? S.T("Ese servidor tiene una versión que no reparte las contraseñas. Actualízalo.", "That server has a version that does not hand out the passwords. Update it.") : Explain(ex);
        }
    }

    private void Import(ConfigExport from)
    {
        _cfg.Import(this, from);
        int n = from.DevicePasswords.Count;
        Toast.MakeText(this, n == 0 ? S.T("No había ninguna contraseña.", "There was no password.")
            : S.T($"Equipos con la contraseña puesta: {n}", $"Computers with their password set: {n}"), ToastLength.Long)?.Show();
        if (from.HasServer()) { _api = null; _ = RefreshAsync(); }
    }

    private void PickFile()
    {
        var pick = new global::Android.Content.Intent(global::Android.Content.Intent.ActionOpenDocument);
        pick.AddCategory(global::Android.Content.Intent.CategoryOpenable);
        pick.SetType("*/*");
        StartActivityForResult(pick, PickExport);
    }

    protected override async void OnActivityResult(int requestCode, Result resultCode, global::Android.Content.Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode != PickExport || resultCode != Result.Ok || data?.Data is not { } uri) return;
        string text;
        try
        {
            using var reader = new StreamReader(ContentResolver!.OpenInputStream(uri)!);
            var buffer = new char[1024 * 1024];   // un archivo exportado ocupa unos pocos KB
            text = new string(buffer, 0, await reader.ReadBlockAsync(buffer));
        }
        catch (Exception ex) when (ex is IOException or Java.IO.IOException or Java.Lang.SecurityException)
        {
            Toast.MakeText(this, S.T("No se puede leer ese archivo.", "That file cannot be read."), ToastLength.Long)?.Show();
            return;
        }
        if (ConfigSeal.IsSealed(text)) { OpenSealed(text); return; }
        var dialog = new SocDialog(this, S.T("Importar contraseñas", "Import passwords"));
        var phrase = AddField(dialog.Body, S.T("Frase con la que se cifró el archivo", "Passphrase the file was encrypted with"), "", secret: true);
        dialog.Show(S.T("Importar", "Import"), () => { _ = OpenExportAsync(dialog, phrase, text); return false; });
    }

    // Cifrado para este dispositivo: no hay frase que pedir.
    private void OpenSealed(string text)
    {
        ConfigExport export;
        try { export = ConfigExport.OpenSealed(text, _cfg.ImportKey); }
        catch (System.Security.Cryptography.CryptographicException ex)
        {
            global::Android.Util.Log.Warn("RemoteSoc", $"No se abre el archivo: {ex}");
            var failed = new SocDialog(this, S.T("Importar contraseñas", "Import passwords"));
            failed.Body.AddView(Label(S.T("Ese archivo se exportó para otro dispositivo o está dañado. Copia el código de este y vuelve a exportarlo.",
                "That file was exported for another device or is damaged. Copy the code of this one and export it again."), 15));
            failed.Show(S.T("Cerrar", "Close"), () => true, cancel: false);
            return;
        }
        if (!export.NeedsConfirmation(_cfg.ServerCertSha256)) { Import(export); return; }
        var ask = new SocDialog(this, S.T("Importar contraseñas", "Import passwords"));
        ask.Body.AddView(Label(S.T("Este archivo lo firma un servidor que este dispositivo no conoce. Impórtalo solo si su huella es la que enseña la web de tu servidor al exportar:",
            "This file is signed by a server this device does not know. Import it only if its fingerprint is the one your server web page shows when exporting:") + "\n\n" + export.SignedBy, 15));
        ask.Show(S.T("Importar", "Import"), () => { Import(export); return true; });
    }

    private async Task OpenExportAsync(SocDialog dialog, EditText phrase, string text)
    {
        try
        {
            var typed = phrase.Text!;
            var export = await Task.Run(() => ConfigExport.Open(text, typed));
            dialog.Close();
            Import(export);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            phrase.Error = S.T("No es la frase de ese archivo, o no es un archivo exportado por RemoteSoc", "Not the passphrase of that file, or not a file exported by RemoteSoc");
        }
    }

    private void OnDeviceClick(object? sender, AdapterView.ItemClickEventArgs e)
    {
        if (_api is null || e.Position < 0 || e.Position >= _devices.Count) return;
        var target = _devices[e.Position];
        if (_cfg.DevicePasswords.TryGetValue(target.DeviceId, out var known)) _ = ConnectAsync(target, known, remembered: true);
        else AskPassword(target, "");
    }

    // Cada equipo tiene su contraseña: se pide la primera vez y si deja de valer.
    private void AskPassword(DeviceInfo target, string known)
    {
        var dialog = new SocDialog(this, target.Alias);
        var input = AddField(dialog.Body, S.T("Contraseña de conexión", "Connection password"), known, secret: true);
        dialog.Show(S.T("Controlar", "Control"), () => { _ = ConnectAsync(target, input.Text!, remembered: false); return true; });
    }

    private async Task ConnectAsync(DeviceInfo target, string pwd, bool remembered)
    {
        var before = _status.Text;
        try
        {
            _status.Text = S.T("Abriendo la sesión con ", "Opening the session with ") + target.Alias + "…";
            var ticket = await _api!.CreateSessionAsync(_deviceId, target.DeviceId, pwd);
            _cfg.DevicePasswords[target.DeviceId] = pwd;
            _cfg.Save(this);
            AndroidConfig.Set(this, "controlled", "1");
            var intent = new global::Android.Content.Intent(this, typeof(ViewerActivity));
            intent.PutExtra("relayHost", ticket.RelayHost);
            intent.PutExtra("relayPort", ticket.RelayPort);
            intent.PutExtra("relayToken", ticket.RelayTokenHex);
            intent.PutExtra("role", ticket.Role);
            intent.PutExtra("sessionKey", ticket.SessionKey);
            intent.PutExtra("peerCert", ticket.PeerCertSha256);
            intent.PutExtra("alias", target.Alias);
            intent.PutExtra("acceptSelfSigned", _cfg.AcceptSelfSignedCerts);
            StartActivity(intent);
            _status.Text = before;
        }
        catch (HttpRequestException ex) when (remembered && ex.StatusCode == System.Net.HttpStatusCode.Forbidden)
        {
            _status.Text = before;
            AskPassword(target, pwd);
        }
        catch (Exception ex)
        {
            global::Android.Util.Log.Warn("RemoteSoc", $"No se pudo conectar: {ex}");
            _status.Text = Explain(ex);
        }
    }

    /// <summary>Una tarjeta por equipo: icono, nombre y, debajo, grupo e identificador.</summary>
    private sealed class DeviceAdapter(MainActivity ctx, List<DeviceInfo> items) : BaseAdapter<DeviceInfo>
    {
        public override DeviceInfo this[int position] => items[position];
        public override int Count => items.Count;
        public override long GetItemId(int position) => position;

        public override View GetView(int position, View? convertView, ViewGroup? parent)
        {
            var d = items[position];
            var outer = new FrameLayout(ctx);
            outer.SetPadding(ctx.Dp(16), ctx.Dp(4), ctx.Dp(16), ctx.Dp(4));
            var card = new LinearLayout(ctx) { Orientation = Orientation.Horizontal };
            card.SetGravity(GravityFlags.CenterVertical);
            card.Background = AndroidTheme.Rounded(AndroidTheme.Surface(ctx), ctx.Dp(12), AndroidTheme.Divider(ctx), Math.Max(1, ctx.Dp(0.5f)));
            card.SetPadding(ctx.Dp(16), ctx.Dp(12), ctx.Dp(16), ctx.Dp(12));
            var icon = new ImageView(ctx) { LayoutParameters = new LinearLayout.LayoutParams(ctx.Dp(28), ctx.Dp(28)) { RightMargin = ctx.Dp(14) } };
            icon.SetImageResource(Resource.Drawable.ic_computer);
            icon.SetColorFilter(AndroidTheme.PrimaryText(ctx));
            card.AddView(icon);
            var texts = new LinearLayout(ctx) { Orientation = Orientation.Vertical };
            var alias = new TextView(ctx) { Text = d.Alias, TextSize = 16 };
            alias.SetTextColor(AndroidTheme.Text(ctx));
            alias.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
            texts.AddView(alias);
            texts.AddView(ctx.Label(d.Group.Length > 0 ? $"{d.Group}  ·  {d.DeviceId}" : d.DeviceId, 13));
            card.AddView(texts);
            outer.AddView(card);
            return outer;
        }
    }
}
