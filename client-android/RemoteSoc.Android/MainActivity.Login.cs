using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.OS;
using Android.Text;
using Android.Views;
using Android.Widget;
using RemoteSoc.Client;
using RemoteSoc.Protocol;
using Orientation = Android.Widget.Orientation;

namespace RemoteSoc.Android;

/// <summary>Entrar en el servidor con usuario, contraseña y código, y cerrar la sesión.</summary>
public partial class MainActivity
{
    private bool _loginOpen;

    /// <summary>Sin sesión, o caducada: se vacía la lista y se pide entrar.</summary>
    private void NeedSignIn(bool expired)
    {
        if (_cfg.Session.Length > 0) { _cfg.Session = ""; _cfg.Save(this); }
        _api = null;
        _devices = [];
        _list.Adapter = new DeviceAdapter(this, _devices);
        _status.Text = expired ? S.T("Tu sesión se ha cerrado. Entra otra vez.", "You have been signed out. Sign in again.") : S.T("Entra con tu usuario para ver los equipos.", "Sign in with your user to see the computers.");
        _empty.Visibility = ViewStates.Gone;
        SocDialog.WhenNoneOpen(() => { if (_cfg.Session.Length == 0) ShowLogin(); });
    }

    private void ShowLogin()
    {
        if (_loginOpen || IsFinishing || IsDestroyed) return;
        if (ServerAddresses.Parse(_cfg.Server).Count == 0) { ShowSettings(); return; }
        _loginOpen = true;
        var api = new RemoteSocApiClient(CreateHttp()) { DeviceName = $"{Build.Manufacturer} {Build.Model}".Trim() };
        var dialog = new SocDialog(this, S.T("Entrar en RemoteSoc", "Sign in to RemoteSoc"));
        dialog.Closed += () => _loginOpen = false;

        var first = new LinearLayout(this) { Orientation = Orientation.Vertical };
        var user = AddField(first, S.T("Usuario", "User"), _cfg.User);
        var password = AddField(first, S.T("Contraseña", "Password"), "", secret: true);
        var trust = Label(S.T("Este dispositivo se recordará: no tendrás que volver a entrar.", "This device will be remembered: you will not have to sign in again."), 13);
        trust.SetPadding(0, Dp(8), 0, 0);
        first.AddView(trust);
        dialog.Body.AddView(first);
        var second = new LinearLayout(this) { Orientation = Orientation.Vertical, Visibility = ViewStates.Gone };
        dialog.Body.AddView(second);
        var error = Label("", 14);
        error.SetTextColor(AndroidTheme.Danger(this));
        error.SetPadding(0, Dp(10), 0, 0);
        error.Visibility = ViewStates.Gone;
        error.AccessibilityLiveRegion = AccessibilityLiveRegion.Polite;
        dialog.Body.AddView(error);

        EditText? code = null;
        bool busy = false;
        void Fail(string text) { error.Text = text; error.Visibility = text.Length == 0 ? ViewStates.Gone : ViewStates.Visible; }

        async Task EnterAsync()
        {
            if (busy) return;
            if (user.Text!.Trim().Length == 0 || password.Text!.Length == 0) { Fail(S.T("Escribe el usuario y la contraseña.", "Type the user and the password.")); return; }
            if (code is not null && code.Text!.Trim().Length == 0) { Fail(S.T("Escribe el código.", "Type the code.")); return; }
            busy = true;
            Fail("");
            try
            {
                var step = await api.SignInAsync(user.Text.Trim(), password.Text, code?.Text ?? "");
                if (step is null)
                {
                    (_cfg.User, _cfg.Session) = (user.Text.Trim(), api.Token);
                    _cfg.Save(this);
                    _api = api;
                    dialog.Close();
                    _ = RefreshAsync();
                }
                else if (code is null)
                {
                    first.Visibility = ViewStates.Gone;
                    second.Visibility = ViewStates.Visible;
                    code = AddCode(second, step);
                    code.RequestFocus();
                }
            }
            catch (Exception ex)
            {
                global::Android.Util.Log.Warn("RemoteSoc", $"No se ha podido entrar: {ex.Message}");
                Fail(ex is not HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized } ? Explain(ex)
                    : code is not null ? S.T("Ese código no vale. Espera al siguiente y comprueba la hora de tu dispositivo.", "That code is not valid. Wait for the next one and check the time on your device.")
                    : S.T("El usuario, la contraseña o la clave de acceso no son correctos.", "The user, the password or the access key is wrong."));
                code?.SelectAll();
            }
            finally { busy = false; }
        }
        dialog.Show(S.T("Entrar", "Sign in"), () => { _ = EnterAsync(); return false; });
    }

    /// <summary>El segundo paso: la casilla del código y, la primera vez, lo que hay que poner antes en la aplicación de códigos.</summary>
    private EditText AddCode(LinearLayout to, LoginStep step)
    {
        if (step is { Secret: { } secret, Uri: { } uri, Qr: { } rows })
        {
            var text = Label(S.T("Pon esta clave en tu aplicación de códigos y escribe el que te enseñe. Se pedirá, además de la contraseña, al entrar en la web o en otro dispositivo. Guárdala: es la única vez que se ve.",
                "Put this key in your authenticator app and type the code it shows. It is asked for, besides the password, when you sign in on the web page or on another device. Keep it safe: it is only shown now."), 15);
            text.SetTextColor(AndroidTheme.Text(this));
            text.SetPadding(0, Dp(6), 0, Dp(8));
            to.AddView(text);
            var key = Label(string.Join(' ', secret.Chunk(4).Select(c => new string(c))), 16);
            key.SetTextColor(AndroidTheme.Text(this));
            key.SetTypeface(Typeface.Monospace, TypefaceStyle.Normal);
            key.SetTextIsSelectable(true);
            to.AddView(key);
            var buttons = new LinearLayout(this) { Orientation = Orientation.Horizontal };
            var open = AndroidTheme.IconButton(this, Resource.Drawable.ic_lock, S.T("Abrir en la aplicación de códigos", "Open in the authenticator app"), AndroidTheme.PrimaryText(this));
            open.Click += (_, _) =>
            {
                try { StartActivity(new Intent(Intent.ActionView, global::Android.Net.Uri.Parse(uri))); }
                catch (ActivityNotFoundException) { Toast.MakeText(this, S.T("No hay ninguna aplicación de códigos que lo abra: copia la clave.", "No authenticator app can open it: copy the key."), ToastLength.Long)?.Show(); }
            };
            buttons.AddView(open);
            var copy = AndroidTheme.IconButton(this, Resource.Drawable.ic_paste, S.T("Copiar la clave", "Copy the key"), AndroidTheme.PrimaryText(this));
            copy.Click += (_, _) => CopySecret(secret);
            buttons.AddView(copy);
            to.AddView(buttons);

            // Para ponerla en otro dispositivo.
            var image = new ImageView(this) { ContentDescription = S.T("Código QR para la aplicación de códigos", "QR code for the authenticator app") };
            image.SetScaleType(ImageView.ScaleType.FitCenter);
            var dots = Bitmap.CreateBitmap(rows.Length, rows.Length, Bitmap.Config.Argb8888!)!;
            for (int y = 0; y < rows.Length; y++)
                for (int x = 0; x < rows[y].Length; x++) dots.SetPixel(x, y, rows[y][x] == '1' ? Color.Black : Color.White);
            var qr = new BitmapDrawable(Resources, dots);
            qr.SetFilterBitmap(false);   // cuadros nítidos
            image.SetImageDrawable(qr);
            to.AddView(image, new LinearLayout.LayoutParams(Dp(180), Dp(180)) { Gravity = GravityFlags.CenterHorizontal, TopMargin = Dp(4) });
        }
        var code = AddField(to, S.T("Código de 6 cifras", "6-digit code"), "");
        code.InputType = InputTypes.ClassNumber;
        code.SetFilters([new InputFilterLengthFilter(6)]);
        return code;
    }

    private void CopySecret(string secret)
    {
        var clip = ClipData.NewPlainText("RemoteSoc", secret)!;
        if (OperatingSystem.IsAndroidVersionAtLeast(33))   // que no la enseñe la vista previa del portapapeles
        {
            var extras = new global::Android.OS.PersistableBundle();
            extras.PutBoolean(ClipDescription.ExtraIsSensitive, true);
            clip.Description!.Extras = extras;
        }
        ((global::Android.Content.ClipboardManager)GetSystemService(ClipboardService)!).PrimaryClip = clip;
        Toast.MakeText(this, S.T("Clave copiada", "Key copied"), ToastLength.Short)?.Show();
    }

    private async Task SignOutAsync()
    {
        var api = _api;
        if (api is null) { api = new RemoteSocApiClient(CreateHttp()); api.Resume(_cfg.Session); }
        _cfg.Session = "";
        _cfg.Save(this);
        await api.SignOutAsync();
        NeedSignIn(expired: false);
    }
}
