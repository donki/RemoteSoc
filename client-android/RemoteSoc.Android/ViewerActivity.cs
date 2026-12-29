using Android.App;
using Android.Content.PM;
using Android.Graphics;
using Android.OS;
using Android.Views;
using Android.Widget;
using RemoteSoc.Client;
using RemoteSoc.Protocol;

namespace RemoteSoc.Android;

/// <summary>
/// Visor/control de una sesión remota en Android, pensado para uso táctil cómodo:
/// cursor visible (arrastrar para mover, tocar para clic donde se toca, doble toque = doble clic),
/// teclado que sale solo al tocar una casilla de texto (o con su botón),
/// zoom con dos dedos (pinch) y paneo a dos dedos, más una barra con clic derecho, rueda y
/// reset de zoom. Distingue cierre local ("se cerró aquí") de cierre remoto
/// ("la sesión se canceló").
/// </summary>
[Activity(Label = "RemoteSoc", Exported = false, WindowSoftInputMode = SoftInput.AdjustResize,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize
        | ConfigChanges.ScreenLayout | ConfigChanges.KeyboardHidden | ConfigChanges.SmallestScreenSize)]
public class ViewerActivity : Activity
{
    private RemoteView _remote = null!;
    private TextView _state = null!;
    private ImageButton _monitorBtn = null!;
    private int _monitorCount = 1;
    private int _currentMonitor;
    private int _quality = 60;
    private bool _grayscale;
    private long _lastBytes;
    private int _lastFrames;
    private System.Threading.Timer? _statsTimer;
    private static readonly (string Label, int Q)[] QualityLevels =
        [(S.T("Alta", "High"), 85), (S.T("Media", "Medium"), 60), (S.T("Baja", "Low"), 35), (S.T("Mínima", "Minimum"), 15)];
    private bool _connected;
    private AndroidSessionViewer _viewer = null!;
    private readonly CancellationTokenSource _cts = new();
    private bool _closing;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        ActionBar?.Hide();
        Window!.AddFlags(WindowManagerFlags.KeepScreenOn);

        var alias = Intent?.GetStringExtra("alias") ?? S.T("Equipo remoto", "Remote computer");
        _viewer = new AndroidSessionViewer
        {
            AcceptSelfSigned = Intent?.GetBooleanExtra("acceptSelfSigned", true) ?? true,
            SessionKey = Intent?.GetStringExtra("sessionKey") ?? "",
            PeerCertSha256 = Intent?.GetStringExtra("peerCert") ?? "",
        };
        var root = new LinearLayout(this) { Orientation = Orientation.Vertical };
        root.SetBackgroundColor(AndroidTheme.Canvas);

        // Cabecera: cerrar, nombre con el estado debajo y los botones.
        var bar = AndroidTheme.Header(this);
        void Add(ImageButton b, Action click) { b.Click += (_, _) => click(); bar.AddView(b); }
        Add(AndroidTheme.IconButton(this, Resource.Drawable.ic_close, S.T("Cerrar la sesión", "Close session"), Color.White), Finish);

        var names = new LinearLayout(this) { Orientation = Orientation.Vertical, LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f) { LeftMargin = Dp(4) } };
        var title = new TextView(this) { Text = alias, TextSize = 16 };
        title.SetTextColor(Color.White); title.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        title.SetSingleLine(true);
        title.Ellipsize = global::Android.Text.TextUtils.TruncateAt.End;
        names.AddView(title);
        _state = new TextView(this) { TextSize = 12 };
        _state.SetSingleLine(true);
        _state.Ellipsize = global::Android.Text.TextUtils.TruncateAt.End;
        names.AddView(_state);
        SetState(S.T("Conectando…", "Connecting…"), AndroidTheme.HeaderMuted);
        bar.AddView(names);

        _monitorBtn = AndroidTheme.IconButton(this, Resource.Drawable.ic_monitor, S.T("Elegir pantalla", "Choose screen"), Color.White);
        _monitorBtn.Visibility = ViewStates.Gone;
        Add(_monitorBtn, ShowMonitorPicker);
        Add(AndroidTheme.IconButton(this, Resource.Drawable.ic_keyboard, S.T("Teclado", "Keyboard"), Color.White), ToggleKeyboard);
        Add(AndroidTheme.IconButton(this, Resource.Drawable.ic_quality, S.T("Calidad de la imagen", "Image quality"), Color.White), ShowQualityPicker);
        Add(AndroidTheme.IconButton(this, Resource.Drawable.ic_more, S.T("Más opciones", "More options"), Color.White), ShowMore);
        root.AddView(bar);
        AndroidTheme.FitSystemBars(root, bar, keyboard: true);

        // Área de control: RemoteView a pantalla completa, todo por gestos.
        _remote = new RemoteView(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1f),
        };
        _remote.Move += (nx, ny) => Send(new InputMessage(0, nx, ny, 0, 0, 0));
        _remote.ButtonEvent += (code, down) => Send(new InputMessage(1, 0, 0, code, down ? 1 : 0, 0));
        _remote.Wheel += d => Send(new InputMessage(3, 0, 0, 0, 0, d));
        _remote.Typed += Send;
        root.AddView(_remote);

        SetContentView(root);

        _viewer.DownloadDir = System.IO.Path.Combine(GetExternalFilesDir(null)!.AbsolutePath, "RemoteSoc");
        _viewer.FileReceived += p => RunOnUiThread(() =>
            Toast.MakeText(this, S.T("Archivo recibido: ", "File received: ") + System.IO.Path.GetFileName(p), ToastLength.Long)?.Show());

        _viewer.MonitorInfoReceived += (count, current) => RunOnUiThread(() =>
        {
            _monitorCount = Math.Max(1, count);
            _currentMonitor = Math.Clamp(current, 0, _monitorCount - 1);
            _monitorBtn.Visibility = _monitorCount > 1 ? ViewStates.Visible : ViewStates.Gone;
        });

        _viewer.TextFocusChanged += editable => RunOnUiThread(() => OnTextFocus(editable));

        _viewer.FrameReady += _remote.SetFrame;
        _viewer.PatchReady += _remote.SetPatch;
        _viewer.FrameCompleted += () =>
        {
            _remote.PostInvalidateOnAnimation();
            if (_connected) return;
            _connected = true;
            RunOnUiThread(() =>
            {
                SetState(S.T("Conectado", "Connected"), AndroidTheme.HeaderGood);
                Toast.MakeText(this, S.T("Toca: clic. Mantén: arrastrar desde el puntero. Dos dedos: clic derecho o rueda. Pellizca: zoom.", "Tap: click. Hold: drag from the pointer. Two fingers: right click or scroll. Pinch: zoom."), ToastLength.Long)?.Show();
            });
        };

        _statsTimer = new System.Threading.Timer(_ => RunOnUiThread(UpdateSpeed), null, 1000, 1000);

        SessionService.Start(this, alias);
        _ = RunAsync(TicketFromIntent());
    }

    private void UpdateSpeed()
    {
        long bytes = _viewer.TotalEncodedBytes;
        int frames = _viewer.TotalFrames;
        double kbps = (bytes - _lastBytes) / 1024.0;
        int fps = frames - _lastFrames;
        _lastBytes = bytes;
        _lastFrames = frames;
        _ = _viewer.SendPingAsync(_cts.Token);
        int ms = _viewer.LatencyMs;
        if (!_connected || _ended || ms < 0) return;
        SetState($"{ms} ms · {kbps:F0} KB/s · {fps} fps", ms < 150 ? AndroidTheme.HeaderGood : ms < 400 ? AndroidTheme.HeaderWarning : AndroidTheme.HeaderBad);
    }

    // El teclado que salió solo se esconde solo; el que se sacó con el botón, no.
    private bool _keyboardWanted, _keyboardAuto;

    private bool KeyboardVisible => OperatingSystem.IsAndroidVersionAtLeast(30)
        ? _remote.RootWindowInsets?.IsVisible(WindowInsets.Type.Ime()) ?? false
        : _keyboardWanted;

    private void ToggleKeyboard() => SetKeyboard(!KeyboardVisible, auto: false);

    private void OnTextFocus(bool editable)
    {
        if (_ended || _closing) return;
        if (editable) { if (!KeyboardVisible) SetKeyboard(true, auto: true); }
        else if (_keyboardAuto) SetKeyboard(false, auto: false);
    }

    private void SetKeyboard(bool show, bool auto)
    {
        (_keyboardWanted, _keyboardAuto) = (show, show && auto);
        if (show) _remote.ShowKeyboard(); else _remote.HideKeyboard();
    }

    private void SetState(string text, Color color) { _state.Text = text; _state.SetTextColor(color); }

    private void ShowQualityPicker()
    {
        var names = QualityLevels.Select(l => l.Label).ToArray();
        var dialog = new SocDialog(this, S.T("Calidad de la imagen", "Image quality"));
        dialog.AddChoices(names, Array.FindIndex(QualityLevels, l => l.Q == _quality), i => { _quality = QualityLevels[i].Q; Apply(); });
        var gray = new CheckBox(this) { Text = S.T("Blanco y negro", "Black and white"), Checked = _grayscale };
        gray.CheckedChange += (_, e) => { _grayscale = e.IsChecked; Apply(); };
        dialog.Style(gray);
        dialog.Body.AddView(gray);
        dialog.Show(S.T("Aceptar", "OK"), () => true, cancel: false);
        void Apply() => _ = _viewer.SendSetQualityAsync(_quality, _grayscale, _cts.Token);
    }

    private void ShowMore()
    {
        var dialog = new SocDialog(this, S.T("Más opciones", "More options"));
        dialog.AddAction(Resource.Drawable.ic_send, S.T("Enviar archivo", "Send file"), PickFile);
        dialog.AddAction(Resource.Drawable.ic_lock, S.T("Enviar Ctrl+Alt+Supr", "Send Ctrl+Alt+Del"), () => new RemoteKeyboard(Send).PressSecureAttention());
        dialog.Show(S.T("Cerrar", "Close"), () => true, cancel: false);
    }

    private int Dp(float dp) => AndroidTheme.Dp(this, dp);
    private void Send(InputMessage m) => _ = _viewer.SendInputAsync(m, _cts.Token);

    private void ShowMonitorPicker()
    {
        if (_monitorCount <= 1) return;
        var names = new string[_monitorCount];
        for (int i = 0; i < _monitorCount; i++) names[i] = S.T("Pantalla ", "Screen ") + (i + 1);
        var dialog = new SocDialog(this, S.T("Elegir pantalla", "Choose screen"));
        dialog.AddChoices(names, _currentMonitor, i => _ = _viewer.SendSelectMonitorAsync(i, _cts.Token));
        dialog.Show(S.T("Aceptar", "OK"), () => true, cancel: false);
    }

    private const int PickFileRequest = 4711;

    private void PickFile()
    {
        var i = new global::Android.Content.Intent(global::Android.Content.Intent.ActionOpenDocument);
        i.AddCategory(global::Android.Content.Intent.CategoryOpenable!);
        i.SetType("*/*");
        StartActivityForResult(i, PickFileRequest);
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, global::Android.Content.Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode == PickFileRequest && resultCode == Result.Ok && data?.Data is { } uri)
            _ = SendUriAsync(uri);
    }

    private async Task SendUriAsync(global::Android.Net.Uri uri)
    {
        var name = System.IO.Path.GetFileName(QueryDisplayName(uri) ?? "archivo");
        var tmp = System.IO.Path.Combine(CacheDir!.AbsolutePath, name);
        try
        {
            Toast.MakeText(this, S.T("Enviando ", "Sending ") + name + "…", ToastLength.Short)?.Show();
            await Task.Run(async () =>
            {
                using (var input = ContentResolver!.OpenInputStream(uri) ?? throw new System.IO.IOException("sin acceso al fichero"))
                using (var outp = System.IO.File.Create(tmp))
                    await input.CopyToAsync(outp);
                await _viewer.SendFileAsync(tmp, _cts.Token);
            });
            Toast.MakeText(this, S.T("Enviado: ", "Sent: ") + name, ToastLength.Short)?.Show();
        }
        catch (Exception ex) when (!_closing)
        {
            global::Android.Util.Log.Error("RemoteSoc", $"No se pudo enviar el fichero: {ex}");
            Toast.MakeText(this, S.T("No se pudo enviar ", "Could not send ") + name, ToastLength.Long)?.Show();
        }
        catch (Exception) { /* se cerró la sesión */ }
        finally { System.IO.File.Delete(tmp); }
    }

    private string? QueryDisplayName(global::Android.Net.Uri uri)
    {
        using var c = ContentResolver!.Query(uri, null, null, null, null);
        if (c is not null && c.MoveToFirst())
        {
            int idx = c.GetColumnIndex("_display_name"); // OpenableColumns.DISPLAY_NAME
            if (idx >= 0) return c.GetString(idx);
        }
        return null;
    }

    private async Task RunAsync(SessionTicket ticket)
    {
        try
        {
            await Task.Run(async () =>
            {
                using var relay = await RelayConnection.OpenAsync(ticket, _cts.Token);
                await _viewer.RunAsync(relay.Stream, _cts.Token);
            });
            if (!_closing) Ended(_connected ? S.T("El equipo remoto cerró la sesión", "The remote computer closed the session") : NotAllowed);
        }
        catch (Exception) when (_closing) { /* cierre local en curso */ }
        catch (Exception ex)
        {
            global::Android.Util.Log.Warn("RemoteSoc", $"La sesión se ha cortado: {ex}");
            Ended(_connected ? S.T("La sesión se ha cortado", "The session was interrupted") : NotAllowed);
        }
    }

    // Sin haber recibido imagen: han pulsado Denegar, nadie ha contestado o no hay escritorio que enseñar.
    private static string NotAllowed => S.T("Sin imagen: no lo han aceptado allí o no hay sesión iniciada", "No picture: it was not allowed there, or nobody is signed in");

    private bool _ended;
    private void Ended(string text) => RunOnUiThread(() => { _ended = true; SessionService.Stop(this); SetState(text, AndroidTheme.HeaderBad); });

    private SessionTicket TicketFromIntent()
    {
        var i = Intent!;
        return new SessionTicket(
            SessionId: "",
            RelayHost: i.GetStringExtra("relayHost") ?? "127.0.0.1",
            RelayPort: i.GetIntExtra("relayPort", 21117),
            RelayTokenHex: i.GetStringExtra("relayToken") ?? "",
            Role: i.GetStringExtra("role") ?? "Controller");
    }

    protected override void OnDestroy()
    {
        _closing = true;
        _statsTimer?.Dispose();
        _cts.Cancel();
        SessionService.Stop(this);
        base.OnDestroy();
    }
}
