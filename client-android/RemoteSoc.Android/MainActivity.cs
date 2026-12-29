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
public class MainActivity : Activity
{
    private TextView _status = null!;
    private TextView _empty = null!;
    private ListView _list = null!;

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
        var settings = AndroidTheme.IconButton(this, Resource.Drawable.ic_quality, S.T("Ajustes", "Settings"), Color.White);
        settings.Click += (_, _) => ShowSettings();
        bar.AddView(settings);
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
        _list.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1f);
        root.AddView(_list);

        SetContentView(root);
        if (ServerAddresses.Parse(_cfg.Server).Count == 0) { ShowSettings(); return; }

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
    // Al arrancar, consulta la versión del servidor por HTTPS; si es más nueva, descarga el APK
    // (también por HTTPS, aceptando el cert autofirmado), respetando el rollout escalonado y
    // verificando el SHA-256, y lo ofrece a instalar por el sistema (el usuario confirma).
    private async Task CheckForUpdateAsync()
    {
        try
        {
            int seed = _deviceId.GetHashCode();
            var rnd = new Random(seed);
            await Task.Delay(TimeSpan.FromSeconds(10 + rnd.Next(0, 60)));

            using var http = CreateHttp();
            var upd = new UpdateClient(new RemoteSocApiClient(http), "android");

            var m = await upd.CheckAsync();
            if (m is null || !m.UpdateAvailable || string.IsNullOrEmpty(m.Sha256)) return;

            var dir = new Java.IO.File(GetExternalFilesDir(null), "updates");
            dir.Mkdirs();
            var dest = new Java.IO.File(dir, "RemoteSoc-update.apk").AbsolutePath;

            RunOnUiThread(() =>
                Toast.MakeText(this, S.T("Descargando la actualización v", "Downloading update v") + m.LatestVersion + "…", ToastLength.Short)?.Show());

            // DownloadWithRolloutAsync espera ranura (con jitter) y verifica el SHA-256.
            if (await upd.DownloadWithRolloutAsync(m, dest, seed))
                RunOnUiThread(() => InstallApk(dest));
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
        var user = AddField(layout, S.T("Usuario de gestión", "Management user"), _cfg.ApiUser);
        var pass = AddField(layout, S.T("Contraseña de gestión", "Management password"), _cfg.ApiPassword, secret: true);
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
            foreach (var (box, name) in new[] { (server, "Server"), (key, "AccessKey"), (cert, "ServerCertSha256"), (user, "ApiUser"), (pass, "ApiPassword") })
                if (v.TryGetValue(name, out var text)) box.Text = text;
            passwords = AndroidConfig.ParsePasswords(clip.PrimaryClip?.GetItemAt(0)?.CoerceToText(this));
        });
        dialog.Show(S.T("Guardar", "Save"), () =>
        {
            if (ServerAddresses.Parse(server.Text).Count == 0) { server.Error = S.T("Escríbelo como https://IP:puerto", "Write it as https://IP:port"); server.RequestFocus(); return false; }
            (_cfg.Server, _cfg.AccessKey, _cfg.ServerCertSha256) = (server.Text!.Trim(), key.Text!.Trim(), cert.Text!.Trim());
            (_cfg.ApiUser, _cfg.ApiPassword) = (user.Text!.Trim(), pass.Text!);
            foreach (var (id, password) in passwords) _cfg.DevicePasswords[id] = password;
            _cfg.Save(this);
            _api = null; // con lo nuevo, otro inicio de sesión
            _ = RefreshAsync();
            return true;
        });
    }

    // --- Lista y conexión ---

    private static string Explain(Exception ex) => (ex as HttpRequestException)?.StatusCode switch
    {
        System.Net.HttpStatusCode.Unauthorized => S.T("El servidor no acepta las claves. Revísalas en Ajustes.", "The server rejects the credentials. Check them in Settings."),
        System.Net.HttpStatusCode.Forbidden => S.T("La contraseña de conexión no es correcta o el equipo se ha desconectado.", "The connection password is wrong or the computer has gone offline."),
        System.Net.HttpStatusCode.TooManyRequests => S.T("Demasiados intentos con claves erróneas. Espera cinco minutos.", "Too many attempts with wrong credentials. Wait five minutes."),
        _ => S.T("No se llega al servidor. Comprueba la red y la dirección en Ajustes.", "The server cannot be reached. Check the network and the address in Settings."),
    };

    private async Task RefreshAsync()
    {
        try
        {
            _status.Text = S.T("Conectando…", "Connecting…");
            if (_api is null)
            {
                var api = new RemoteSocApiClient(CreateHttp());
                await api.LoginAsync(_cfg.ApiUser, _cfg.ApiPassword);
                _api = api;
            }
            _devices = (await _api.ListDevicesAsync()).Where(d => d.DeviceId != _deviceId && d.Kind != ClientKind.Gateway)   // el servidor no tiene pantalla
                .OrderBy(d => d.Group.Length == 0).ThenBy(d => d.Group).ThenBy(d => d.Alias).ToList();
            _list.Adapter = new DeviceAdapter(this, _devices);
            _status.Text = _devices.Count == 1 ? S.T("1 equipo conectado", "1 computer online") : _devices.Count + S.T(" equipos conectados", " computers online");
            _empty.Text = S.T("No hay ningún equipo conectado.", "No computers online.");
            _empty.Visibility = _devices.Count == 0 ? ViewStates.Visible : ViewStates.Gone;
        }
        catch (Exception ex)
        {
            global::Android.Util.Log.Warn("RemoteSoc", $"Sin lista de equipos: {ex}");
            _api = null;
            _status.Text = Explain(ex);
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
