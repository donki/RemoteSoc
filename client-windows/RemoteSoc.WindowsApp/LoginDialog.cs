using RemoteSoc.Client;
using RemoteSoc.Protocol;

namespace RemoteSoc.WindowsApp;

/// <summary>
/// Entrar en el servidor: usuario y contraseña y, después, el código de un solo uso. La primera vez enseña el QR y la clave
/// que hay que poner en la aplicación de códigos. La contraseña no se guarda.
/// </summary>
internal sealed class LoginDialog : SocDialog
{
    private const int TextWidth = 350, QrSize = 200;
    private readonly RemoteSocApiClient _api;
    private readonly Field _user, _password, _code, _secret;
    private readonly Label _setup, _byHand, _error, _trust;
    private readonly PictureBox _qr;
    private readonly SocButton _copy, _enter;
    private readonly Control[] _order;
    private bool _second, _busy;

    public LoginDialog(RemoteSocApiClient api, string user) : base(L.T("Entrar en RemoteSoc"), 420, 250)
    {
        _api = api;
        StartPosition = FormStartPosition.CenterScreen;
        _user = new Field(L.T("Usuario"), user) { Name = "User" };
        _password = new Field(L.T("Contraseña"), "", secret: true) { Name = "Password" };
        _trust = Paragraph(L.T("Este equipo se recordará: no tendrás que volver a entrar."), TextWidth, Theme.Hint, Theme.Current.TextSecondary);
        _setup = Paragraph(L.T("Escanea este código con tu aplicación de códigos y escribe el que te enseñe. Se pedirá, además de la contraseña, al entrar en la web o en otro dispositivo."), TextWidth);
        _qr = new PictureBox { Name = "Qr", Height = QrSize, SizeMode = PictureBoxSizeMode.CenterImage, BackColor = Color.Transparent, AccessibleName = L.T("Código QR para la aplicación de códigos") };
        _byHand = Paragraph(L.T("Si no puedes escanearlo, escribe esta clave a mano. Guárdala: es la única vez que se ve."), TextWidth);
        _byHand.Padding = new Padding(0, 10, 0, 6);
        _secret = new Field(L.T("Clave"), "") { Name = "Secret" };
        _secret.Box.ReadOnly = true;
        _copy = new SocButton(SocMenu.GlyphCopy, L.T("Copiar la clave"), ButtonKind.Outline) { Name = "Copy" };
        _copy.Click += (_, _) =>
        {
            try { UiHooks.WriteClipboard(_secret.Box.Text.Replace(" ", "")); }
            catch (System.Runtime.InteropServices.ExternalException ex) { FileLog.Warn("El portapapeles está ocupado", ex); Fail(L.T("No se ha podido copiar. Inténtalo otra vez.")); }
        };
        _code = new Field(L.T("Código de 6 cifras"), "") { Name = "Code" };
        _code.Box.MaxLength = 7;
        _error = Paragraph("", TextWidth, color: Theme.Current.DangerText);
        _error.AccessibleRole = AccessibleRole.Alert;
        _code.Padding = new Padding(0, 10, 0, 8);
        _order = [_user, _password, _trust, _setup, _qr, _byHand, _secret, _copy, _code, _error];
        Stack(_order);
        foreach (var c in new Control[] { _setup, _qr, _byHand, _secret, _copy, _code, _error }) c.Visible = false;

        _enter = AddButton(Glyphs.Ok, L.T("Entrar"), ButtonKind.Primary, DialogResult.None);
        _enter.Click += async (_, _) => await EnterAsync();
        AddButton(Glyphs.Cancel, L.T("Cancelar"), ButtonKind.Outline, DialogResult.Cancel);
        AcceptButton = _enter;
        Shown += (_, _) => (user.Length == 0 ? _user : _password).Box.Focus();
    }

    /// <summary>Con qué usuario se ha entrado.</summary>
    public string User => _user.Box.Text.Trim();

    private async Task EnterAsync()
    {
        if (_busy) return;
        if (User.Length == 0 || _password.Box.Text.Length == 0) { Fail(L.T("Escribe el usuario y la contraseña.")); return; }
        if (_second && _code.Box.Text.Trim().Length == 0) { Fail(L.T("Escribe el código.")); return; }
        _busy = true;
        _enter.Enabled = false;
        Fail("");
        try
        {
            var step = await _api.SignInAsync(User, _password.Box.Text, _second ? _code.Box.Text : "");
            if (IsDisposed) return;
            if (step is null) { DialogResult = DialogResult.OK; return; }
            if (!_second) AskCode(step);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or System.Text.Json.JsonException)
        {
            FileLog.Warn($"No se ha podido entrar como '{User}'", ex);
            if (IsDisposed) return;
            Fail((ex as HttpRequestException)?.StatusCode switch
            {
                System.Net.HttpStatusCode.Unauthorized => _second ? L.T("Ese código no vale. Espera al siguiente y comprueba la hora de tu dispositivo.") : L.T("El usuario, la contraseña o la clave de acceso no son correctos."),
                _ => MainForm.LoginError(ex),
            });
            if (_second) { _code.Box.Focus(); _code.Box.SelectAll(); }
        }
        finally { _busy = false; if (!IsDisposed) _enter.Enabled = true; }
    }

    private void AskCode(LoginStep step)
    {
        _second = true;
        _user.Visible = _password.Visible = _trust.Visible = false;
        _code.Visible = true;
        if (step is { Secret: { } secret, Qr: { } rows })
        {
            _qr.Image = Draw(rows, LogicalToDeviceUnits(QrSize));
            _secret.Box.Text = string.Join(' ', secret.Chunk(4).Select(c => new string(c)));
            _setup.Visible = _qr.Visible = _byHand.Visible = _secret.Visible = _copy.Visible = true;
        }
        Fit();
        _code.Box.Focus();
    }

    /// <summary>El QR con el margen blanco que necesitan los lectores, cada cuadro del mismo tamaño.</summary>
    internal static Bitmap Draw(IReadOnlyList<string> rows, int size)
    {
        int cell = Math.Max(1, size / rows.Count);
        var image = new Bitmap(rows.Count * cell, rows.Count * cell);
        using var g = Graphics.FromImage(image);
        g.Clear(Color.White);
        for (int y = 0; y < rows.Count; y++)
            for (int x = 0; x < rows[y].Length; x++)
                if (rows[y][x] == '1') g.FillRectangle(Brushes.Black, x * cell, y * cell, cell, cell);
        return image;
    }

    private void Fail(string text)
    {
        _error.Text = text;
        _error.Visible = text.Length > 0;
        Fit();
    }

    // Alto justo para lo que se enseña, sin salirse de la pantalla.
    private void Fit()
    {
        // Al enseñar un control que estaba oculto, Windows lo pone delante y cambiaría de sitio.
        for (int i = 0; i < _order.Length; i++) Body.Controls.SetChildIndex(_order[i], _order.Length - 1 - i);
        var need = Body.Controls.Cast<Control>().Where(c => c.Visible).Sum(c => c.Height + c.Margin.Vertical) + Body.Padding.Vertical + LogicalToDeviceUnits(96);
        ClientSize = new Size(ClientSize.Width, Math.Clamp(need, LogicalToDeviceUnits(200), Screen.FromControl(this).WorkingArea.Height - LogicalToDeviceUnits(60)));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _qr?.Image?.Dispose();
        base.Dispose(disposing);
    }
}
