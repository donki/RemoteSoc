using Microsoft.Win32;

namespace RemoteSoc.WindowsApp;

/// <summary>Arranque automático con Windows vía la clave Run del usuario actual (sin admin).</summary>
internal static class AutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    // Valor por ejecutable (RemoteSoc-RemoteSocGestor / RemoteSoc-RemoteSocRemoto): así gestor y remoto pueden
    // arrancar ambos con Windows sin pisarse la entrada.
    private static string ValueName =>
        "RemoteSoc-" + Path.GetFileNameWithoutExtension(UiHooks.ExePath() ?? "RemoteSoc");

    public static void Apply(bool enable)
    {
        try
        {
            using var key = UiHooks.CurrentUser().OpenSubKey(RunKey, writable: true)
                            ?? UiHooks.CurrentUser().CreateSubKey(RunKey);
            if (key is null) return;
            // La entrada de cuando el programa se llamaba RSoc apuntaba a un ejecutable que ya no se usa.
            key.DeleteValue(ValueName.Replace("RemoteSoc", "RSoc"), throwOnMissingValue: false);
            if (enable)
            {
                var exe = UiHooks.ExePath();
                if (!string.IsNullOrEmpty(exe)) key.SetValue(ValueName, $"\"{exe}\"");
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
        }
        catch { /* ignorar */ }
    }
}
