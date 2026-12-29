using System.Security.Cryptography;

namespace RemoteSoc.WindowsApp;

/// <summary>Guardar la configuración en el Google Drive o el OneDrive del usuario, o recuperarla, cifrada con una frase suya.</summary>
internal sealed class CloudDialog : SocDialog
{
    private const int TextWidth = 420, MinPassphrase = 10;
    private readonly ClientConfig _cfg;
    private readonly CancellationTokenSource _closing = new();
    private readonly Label _state;
    private readonly FlowLayoutPanel _signIn = Bar(), _actions = Bar();
    private readonly Field _phrase;
    private CloudAccount? _account;

    /// <summary>Se ha recuperado una configuración: hay que reiniciar para aplicarla.</summary>
    public bool Restored { get; private set; }

    public CloudDialog(ClientConfig cfg) : base(L.T("Configuración en la nube"), 500, 430)
    {
        _cfg = cfg;
        _state = Paragraph("", TextWidth, Theme.Strong);
        foreach (var p in CloudConfig.Providers) _signIn.Controls.Add(Button(Glyphs.Cloud, p.Name, "SignIn" + p.Name.Replace(" ", ""), () => SignInAsync(p)));
        _phrase = new Field(L.T("Frase para cifrarla (al menos {0} caracteres)", MinPassphrase), "", secret: true);
        _actions.Controls.AddRange([Button(Glyphs.Save, L.T("Guardar"), "Save", SaveAsync), Button(Glyphs.Download, L.T("Recuperar"), "Restore", RestoreAsync),
            Button(Glyphs.Cancel, L.T("Olvidar la cuenta"), "Forget", ForgetAsync, ButtonKind.Outline)]);
        Stack(Paragraph(L.T("Guarda el servidor, las claves, los túneles y los ajustes de este equipo en tu propia nube, para recuperarlos aquí o en otro."), TextWidth, color: Theme.Current.TextSecondary),
            _state, _signIn, _phrase, Paragraph(L.T("Solo se puede abrir con esa frase: ni Google, ni Microsoft, ni nosotros podemos leerla ni recuperarla si la olvidas."), TextWidth, Theme.Hint, Theme.Current.TextSecondary), _actions);
        AddButton(Glyphs.Ok, L.T("Cerrar"), ButtonKind.Outline, DialogResult.Cancel);
        FormClosed += (_, _) => _closing.Cancel();
        if (CloudConfig.Providers.FirstOrDefault(p => p.Name == cfg.CloudProvider) is { } known) _account = CloudConfig.Open(cfg, known);
        ShowState();
    }

    private static FlowLayoutPanel Bar() => new() { AutoSize = true, BackColor = Color.Transparent, Padding = new Padding(0, 0, 0, 10) };

    private SocButton Button(string glyph, string text, string name, Func<Task> click, ButtonKind kind = ButtonKind.Primary)
    {
        var b = new SocButton(glyph, text, kind) { Name = name, Margin = new Padding(0, 0, 8, 6) };
        b.Click += async (_, _) => await BusyAsync(click);
        return b;
    }

    private void ShowState()
    {
        bool signedIn = _account?.Tokens is not null;
        _state.Text = signedIn ? L.T("{0}: {1}", _cfg.CloudProvider, _account!.Tokens!.Email)
            : _signIn.Controls.Count == 0 ? L.T("Esta compilación no lleva ningún proveedor de nube.") : L.T("Entra con tu cuenta:");
        _signIn.Visible = !signedIn;
        _phrase.Visible = _actions.Visible = signedIn;
    }

    // Mientras se trabaja no se puede pulsar otra vez; los errores, en una frase.
    private async Task BusyAsync(Func<Task> work)
    {
        _signIn.Enabled = _actions.Enabled = false;
        try { await work(); }
        catch (OperationCanceledException) when (_closing.IsCancellationRequested) { return; }
        catch (CryptographicException) { Warn(L.T("Esa frase no abre la configuración que hay guardada.")); }
        catch (CloudException ex)
        {
            if (ex.SignInAgain) await ForgetAsync();
            Warn(ex.Message);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or System.Text.Json.JsonException)
        {
            Client.FileLog.Warn("Nube: sin respuesta", ex);
            Warn(L.T("No se llega a la nube. Comprueba la conexión a Internet e inténtalo otra vez."));
        }
        if (IsDisposed) return;
        _signIn.Enabled = _actions.Enabled = true;
        ShowState();
    }

    private async Task SignInAsync(CloudProvider provider)
    {
        var account = CloudConfig.Open(_cfg, provider);
        _state.Text = L.T("Termina de entrar en el navegador…");
        await account.SignInAsync(_closing.Token);
        _account = account;
    }

    private async Task SaveAsync()
    {
        if (Phrase() is not { } phrase) return;
        _state.Text = L.T("Guardando…");
        await new CloudConfig(_cfg, _account!).SaveAsync(phrase, _closing.Token);
        UiHooks.Message(L.T("Configuración guardada. Para recuperarla hará falta la misma frase."), "RemoteSoc", MessageBoxIcon.Information);
    }

    private async Task RestoreAsync()
    {
        if (Phrase() is not { } phrase) return;
        _state.Text = L.T("Recuperando…");
        if (!await new CloudConfig(_cfg, _account!).RestoreAsync(phrase, _closing.Token)) { Warn(L.T("Todavía no hay ninguna configuración guardada en esta cuenta.")); return; }
        Restored = true;
        Close();
    }

    private Task ForgetAsync() { CloudConfig.Forget(_cfg); _account = null; return Task.CompletedTask; }

    private string? Phrase()
    {
        if (_phrase.Box.Text.Length >= MinPassphrase) return _phrase.Box.Text;
        Warn(L.T("La frase tiene que tener al menos {0} caracteres.", MinPassphrase));
        return null;
    }

    private static void Warn(string text) => UiHooks.Message(text, "RemoteSoc", MessageBoxIcon.Warning);
}
