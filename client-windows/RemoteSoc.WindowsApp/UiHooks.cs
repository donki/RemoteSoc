using System.Diagnostics;
using Microsoft.Win32;
using RemoteSoc.Client;

namespace RemoteSoc.WindowsApp;

/// <summary>
/// Lo que las ventanas piden a Windows y a la red, en un solo sitio: la conexion HTTP con el
/// servidor, los avisos (MessageBox), los dialogos propios cuando se enseñan, lanzar programas,
/// el registro (arranque con Windows), el portapapeles y elegir ficheros. En la aplicacion son las
/// llamadas de siempre; las pruebas cambian estas piezas por dobles y asi manejan las ventanas sin
/// red de verdad, sin avisos que bloqueen y sin tocar el registro ni el portapapeles de nadie.
/// </summary>
internal static class UiHooks
{
    /// <summary>El cliente HTTP con el servidor de la configuracion.</summary>
    public static Func<ClientConfig, HttpClient> CreateHttp { get; set; } =
        cfg => RemoteSocHttp.Create(cfg.Server, cfg.AcceptSelfSignedCerts, accessKey: cfg.AccessKey, certSha256: cfg.ServerCertSha256);

    private static readonly HttpClient CloudHttp = new() { Timeout = TimeSpan.FromSeconds(60) };

    /// <summary>La cuenta de la nube donde se guarda la configuracion.</summary>
    public static Func<CloudProvider, CloudAccount> CreateCloud { get; set; } = p =>
        new(CloudHttp, p, url => Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true })?.Dispose());

    /// <summary>Un aviso con un boton.</summary>
    public static Action<string, string, MessageBoxIcon> Message { get; set; } =
        SocDialog.Notice;

    /// <summary>Se llama al enseñarse un dialogo propio (las pruebas lo contestan desde aqui).</summary>
    public static Action<Form>? DialogShown { get; set; }

    /// <summary>Lanza un programa.</summary>
    public static Action<ProcessStartInfo> Start { get; set; } = psi => Process.Start(psi)?.Dispose();

    /// <summary>HKCU.</summary>
    public static Func<RegistryKey> CurrentUser { get; set; } = () => Registry.CurrentUser;

    /// <summary>El exe en marcha.</summary>
    public static Func<string?> ExePath { get; set; } = () => Environment.ProcessPath;

    /// <summary>¿Este equipo ya se ofrece como servicio de Windows?</summary>
    public static Func<bool> ServiceInstalled { get; set; } = AgentService.IsInstalled;

    /// <summary>Leer el texto del portapapeles (null si no hay).</summary>
    public static Func<string?> ReadClipboard { get; set; } = () => Clipboard.ContainsText() ? Clipboard.GetText() : null;

    /// <summary>Poner texto en el portapapeles.</summary>
    public static Action<string> WriteClipboard { get; set; } = Clipboard.SetText;

    /// <summary>Elegir ficheros (null si se cancela).</summary>
    public static Func<IWin32Window, string, string[]?> PickFiles { get; set; } = (owner, title) =>
    {
        using var dlg = new OpenFileDialog { Title = title, Multiselect = true };
        return dlg.ShowDialog(owner) == DialogResult.OK ? dlg.FileNames : null;
    };

    /// <summary>Enseña un dialogo propio y avisa a quien escuche.</summary>
    public static DialogResult ShowDialog(Form form)
    {
        if (DialogShown is { } hook)
            form.Shown += (_, _) => hook(form);
        return form.ShowDialog();
    }
}
