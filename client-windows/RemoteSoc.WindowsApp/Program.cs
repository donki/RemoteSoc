using System.Diagnostics;
using RemoteSoc.Client;

namespace RemoteSoc.WindowsApp;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        // Log detallado a fichero (logs\ junto al exe real): 10 MB máx. por fichero, 7 días de retención.
        FileLog.Init(Path.Combine(ClientConfig.AppDir, "logs"));
        FileLog.Info($"=== Arranque RemoteSoc cliente v{RemoteSoc.Protocol.AppVersion.Current} · exe='{Path.GetFileName(Environment.ProcessPath)}' · pid={Environment.ProcessId} ===");

        // Errores no controlados: al log con su traza, aviso en español o inglés y el cliente sigue.
        CrashGuard.Install();

        // Instancia única: si ya hay otra copia de ESTE mismo ejecutable en marcha, se cierra la
        // anterior y arranca esta. (Solo el mismo binario: gestor y remoto pueden convivir.)
        CloseOtherInstances();

        ApplicationConfiguration.Initialize();
        Application.SetColorMode(SystemColorMode.System); // barra de título y controles del sistema, claros u oscuros
        var cfg = ClientConfig.Load();
        L.Use(cfg.Language);
        cfg.Save(); // las claves de un paquete recién preparado quedan cifradas ya

        // El rol se decide, por este orden de prioridad:
        //   1) El nombre del ejecutable (RemoteSocRemoto.exe / RemoteSocGestor.exe): así un mismo publish
        //      ofrece los dos roles como binarios distintos junto a los mismos DLL.
        //   2) La config (remotesoc-client-conf.json / REMOTESOC_ROLE) si el nombre no lo indica.
        cfg.Role = ResolveRole(cfg, Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? ""));
        if (ServerAddresses.Parse(cfg.Server).Count == 0 && !SettingsDialog.Edit(cfg)) return; // sin servidor no hay nada que hacer
        FileLog.Info($"Rol={cfg.Role} · alias='{cfg.Alias}' · deviceId='{cfg.DeviceId}' · grupo='{cfg.Group}' · servidor='{cfg.Server}'");

        // El gestor ve y controla todos los equipos; el remoto solo se ofrece para ser controlado
        // y nunca recibe la lista de los demás.
        Form main = cfg.IsManager ? new MainForm(cfg) : new RemoteForm(cfg);
        try { Application.Run(main); }
        finally { FileLog.Info("=== Cierre del cliente ==="); FileLog.Dispose(); }
    }

    /// <summary>Ojo: el nombre del programa ya empieza por «Remote», así que se busca «remoto» entero.</summary>
    internal static string ResolveRole(ClientConfig cfg, string exe)
    {
        if (exe.Contains("gestor", StringComparison.OrdinalIgnoreCase) || exe.Contains("manager", StringComparison.OrdinalIgnoreCase)) return ClientRole.Manager;
        if (exe.Contains("remoto", StringComparison.OrdinalIgnoreCase)) return ClientRole.Remote;
        return cfg.IsManager ? ClientRole.Manager : ClientRole.Remote;
    }

    // Mata cualquier otro proceso con el mismo nombre de ejecutable (misma copia del cliente),
    // dando prioridad a la instancia recién lanzada. No toca otros binarios (servidor, relay,
    // ni el otro rol de cliente).
    private static void CloseOtherInstances()
    {
        try
        {
            var me = Process.GetCurrentProcess();
            foreach (var p in Process.GetProcessesByName(me.ProcessName))
            {
                if (p.Id == me.Id) continue;
                try { FileLog.Info($"Instancia única: cerrando instancia previa pid={p.Id}"); p.Kill(entireProcessTree: true); p.WaitForExit(3000); }
                catch (Exception ex) { FileLog.Warn($"No se pudo cerrar la instancia previa pid={p.Id}", ex); }
                finally { p.Dispose(); }
            }
        }
        catch { /* enumerar procesos puede fallar por permisos: no es crítico */ }
    }
}
