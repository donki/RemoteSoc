using System.Diagnostics;
using RemoteSoc.Client;

namespace RemoteSoc.WindowsApp;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var mode = args.FirstOrDefault() ?? "";
        if (mode is AgentServiceSetup.InstallArg or AgentServiceSetup.UninstallArg)
        {
            FileLog.Init(Path.Combine(Path.GetTempPath(), "RemoteSoc"), "servicio.log");
            ApplicationConfiguration.Initialize();
            Application.SetColorMode(SystemColorMode.System);
            L.Use(ClientConfig.Load().Language);
            return AgentServiceSetup.Run(mode, args.Contains(AgentServiceSetup.QuietArg));
        }
        if (mode == AgentService.ServiceArg)
        {
            FileLog.Init(Path.Combine(ClientConfig.AppDir, "logs"), "RemoteSocServicio.log");
            FileLog.Info($"=== Servicio RemoteSoc v{RemoteSoc.Protocol.AppVersion.Current} ===");
            System.ServiceProcess.ServiceBase.Run(new AgentService());
            return 0;
        }
        bool service = mode == AgentService.AgentArg;

        // Log detallado a fichero (logs\ junto al exe real): 10 MB máx. por fichero, 7 días de retención.
        FileLog.Init(Path.Combine(ClientConfig.AppDir, "logs"));
        FileLog.Info($"=== Arranque RemoteSoc cliente v{RemoteSoc.Protocol.AppVersion.Current} · exe='{Path.GetFileName(Environment.ProcessPath)}' · pid={Environment.ProcessId} ===");

        // Errores no controlados: al log con su traza, aviso en español o inglés y el cliente sigue.
        CrashGuard.Install(silent: service);

        // Instancia única: si ya hay otra copia de ESTE mismo ejecutable en marcha, se cierra la
        // anterior y arranca esta. (Solo el mismo binario: gestor y remoto pueden convivir.)
        if (!service) CloseOtherInstances();   // el del servicio lo vigila el servicio, y se llama igual que él

        ApplicationConfiguration.Initialize();
        Application.SetColorMode(SystemColorMode.System); // barra de título y controles del sistema, claros u oscuros
        var cfg = ClientConfig.Load();
        L.Use(cfg.Language);
        if (cfg.ConnectionPassword.Length == 0) cfg.ConnectionPassword = ClientConfig.NewPassword(); // ningún equipo sin clave, ni con la de otro
        cfg.Save(); // las claves de un paquete recién preparado quedan cifradas ya

        // El rol se decide, por este orden de prioridad:
        //   1) El nombre del ejecutable (RemoteSocRemoto.exe / RemoteSocGestor.exe): así un mismo publish
        //      ofrece los dos roles como binarios distintos junto a los mismos DLL.
        //   2) La config (remotesoc-client-conf.json / REMOTESOC_ROLE) si el nombre no lo indica.
        cfg.Role = ResolveRole(cfg, Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? ""));
        if (service) return RunServiceAgent(cfg);
        if (!cfg.IsManager && UiHooks.ServiceInstalled())
        {
            AutoStart.Apply(false);
            SocDialog.Notice(L.T("Este equipo ya se ofrece como servicio de Windows, también sin nadie conectado, así que no hace falta abrir el remoto."), "RemoteSoc Connection", MessageBoxIcon.Information);
            return 0;
        }
        if (ServerAddresses.Parse(cfg.Server).Count == 0 && !SettingsDialog.Edit(cfg)) return 0; // sin servidor no hay nada que hacer
        FileLog.Info($"Rol={cfg.Role} · alias='{cfg.Alias}' · deviceId='{cfg.DeviceId}' · grupo='{cfg.Group}' · servidor='{cfg.Server}'");

        // El gestor ve y controla todos los equipos; el remoto solo se ofrece para ser controlado
        // y nunca recibe la lista de los demás.
        Form main = cfg.IsManager ? new MainForm(cfg) : new RemoteForm(cfg);
        try { Application.Run(main); }
        finally { FileLog.Info("=== Cierre del cliente ==="); FileLog.Dispose(); }
        return 0;
    }

    private static int RunServiceAgent(ClientConfig cfg)
    {
        cfg.Role = ClientRole.Remote;
        FileLog.Info($"Agente del servicio · alias='{cfg.Alias}' · deviceId='{cfg.DeviceId}' · servidor='{cfg.Server}'");
        NativeCore.FollowInputDesktop(1);
        using var form = new RemoteForm(cfg, service: true);
        Application.Run(form);
        FileLog.Dispose();
        return form.Updated ? AgentService.UpdatedExit : 0;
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
