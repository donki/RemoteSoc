using System.Runtime.InteropServices;

namespace RemoteSoc.WindowsApp;

/// <summary>
/// Puente de portapapeles de texto para una ventana. Escucha los cambios del portapapeles del
/// sistema (WM_CLIPBOARDUPDATE) y notifica el texto; permite aplicar texto remoto sin reenviarlo
/// de vuelta (evita el eco). Todo en el hilo de UI.
/// </summary>
public sealed class ClipboardBridge : NativeWindow, IDisposable
{
    private const int WM_CLIPBOARDUPDATE = 0x031D;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    private readonly Control _owner;
    private string? _applied;   // lo último que llegó del otro lado: su aviso de cambio no se devuelve

    /// <summary>Texto copiado localmente (para enviar al otro extremo).</summary>
    public event Action<string>? LocalTextCopied;

    public ClipboardBridge(Control owner)
    {
        _owner = owner;
        if (owner.IsHandleCreated) Attach();
        owner.HandleCreated += (_, _) => Attach();   // también al recrearse la ventana (esconderla en la bandeja lo hace)
        owner.HandleDestroyed += (_, _) => Detach();
    }

    private void Attach()
    {
        AssignHandle(_owner.Handle);
        AddClipboardFormatListener(_owner.Handle);
    }

    private void Detach()
    {
        try { RemoveClipboardFormatListener(_owner.Handle); } catch { }
        ReleaseHandle();
    }

    /// <summary>Aplica texto remoto al portapapeles local sin disparar el eco.</summary>
    public void ApplyRemoteText(string text)
    {
        if (!_owner.IsHandleCreated) return;
        _owner.BeginInvoke(() =>
        {
            try
            {
                _applied = text;
                UiHooks.WriteClipboard(text);
            }
            catch { }
        });
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_CLIPBOARDUPDATE)
        {
            try
            {
                var text = UiHooks.ReadClipboard();
                if (text is not null && text != _applied) LocalTextCopied?.Invoke(text);
                _applied = null;
            }
            catch { }
        }
        base.WndProc(ref m);
    }

    public void Dispose() => Detach();
}
