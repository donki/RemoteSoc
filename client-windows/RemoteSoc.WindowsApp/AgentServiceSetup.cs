using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text.Json;
using Microsoft.Win32;
using RemoteSoc.Client;

namespace RemoteSoc.WindowsApp;

/// <summary>
/// Pone y quita el servicio (<see cref="AgentService"/>). Todo lo suyo vive en Archivos de programa, donde solo
/// escribe un administrador: el programa, la configuración, los temporales y lo que se extrae al arrancar. Si
/// algo de eso estuviera en una carpeta de usuario, cualquiera podría colar código que correría como sistema.
/// </summary>
internal static class AgentServiceSetup
{
    public const string InstallArg = "--install-service", UninstallArg = "--uninstall-service", QuietArg = "--quiet";
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + AgentService.Name;

    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "RemoteSoc Connection");
    private static string Exe => Path.Combine(Dir, "RemoteSocServicio.exe");

    /// <summary>Pide permiso de administrador y se vuelve a lanzar para ponerlo o quitarlo.</summary>
    public static void Elevate(string action)
    {
        try { UiHooks.Start(new ProcessStartInfo(UiHooks.ExePath()!, action) { UseShellExecute = true, Verb = "runas" }); }
        catch (System.ComponentModel.Win32Exception ex) { FileLog.Info("Sin permiso de administrador: " + ex.Message); }   // han dicho que no
    }

    /// <summary>Devuelve el código de salida del programa.</summary>
    public static int Run(string action, bool quiet)
    {
        if (!Environment.IsPrivilegedProcess)
        {
            if (!quiet) Elevate(action);
            return 1;
        }
        try
        {
            if (action == InstallArg) Install(quiet); else Uninstall();
            var done = action == InstallArg
                ? L.T("Este equipo ya se puede controlar aunque nadie haya iniciado sesión. Para quitarlo: Configuración de Windows, Aplicaciones, «RemoteSoc Connection (servicio)».")
                : L.T("El servicio se ha quitado de este equipo.");
            FileLog.Info(done);
            if (_newPassword is not null) done += "\n\n" + L.T("Contraseña de conexión") + ": " + _newPassword;
            if (!quiet) UiHooks.Message(done, "RemoteSoc Connection", MessageBoxIcon.Information);
            return 0;
        }
        catch (Exception ex)
        {
            FileLog.Error("No se pudo cambiar el servicio", ex);
            if (!quiet) UiHooks.Message(L.T("No se pudo completar: {0}", ex.Message), "RemoteSoc Connection", MessageBoxIcon.Error);
            return 1;
        }
    }

    private static string? _newPassword;

    private static void Install(bool quiet)
    {
        var cfg = ClientConfig.Load();
        // Instalado a mano y sin haber abierto nunca el remoto, la clave propia se crea aquí y se enseña al acabar.
        if (cfg.ConnectionPassword.Length == 0 && !quiet) _newPassword = cfg.ConnectionPassword = ClientConfig.NewPassword();
        if (ServerAddresses.Parse(cfg.Server).Count == 0 || cfg.ConnectionPassword.Length == 0)
            throw new InvalidOperationException(L.T("antes hay que poner en Ajustes el servidor y la contraseña de conexión de este equipo, con la misma cuenta de Windows"));

        StopService();
        CloseUserAgents();
        Directory.CreateDirectory(Dir);
        File.Copy(Environment.ProcessPath!, Exe, overwrite: true);
        WriteConfig(cfg);

        if (!AgentService.IsInstalled()) Sc("create", AgentService.Name, "binPath=", CommandLine(Exe), "start=", "auto", "DisplayName=", "RemoteSoc Connection");
        else Sc("config", AgentService.Name, "binPath=", CommandLine(Exe), "start=", "auto");
        Sc("description", AgentService.Name, "Permite controlar este equipo con RemoteSoc aunque nadie haya iniciado sesión.");
        Sc("failure", AgentService.Name, "reset=", "3600", "actions=", "restart/3000/restart/10000/restart/60000");

        using (var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{AgentService.Name}", writable: true)!)
            key.SetValue("Environment", Variables(Dir), RegistryValueKind.MultiString);
        Directory.CreateDirectory(Path.Combine(Dir, "temp"));

        using (var key = Registry.LocalMachine.CreateSubKey(UninstallKey))
        {
            key.SetValue("DisplayName", "RemoteSoc Connection (servicio)");
            key.SetValue("Publisher", "sOCratic");
            key.SetValue("DisplayIcon", Exe);
            key.SetValue("InstallLocation", Dir);
            key.SetValue("UninstallString", $"\"{Exe}\" {UninstallArg}");
            key.SetValue("NoModify", 1);
            key.SetValue("NoRepair", 1);
        }

        AutoStart.Apply(false);   // el remoto de la sesión ya no hace falta
        using var service = new ServiceController(AgentService.Name);
        service.Start();
        service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(60));
    }

    private static void Uninstall()
    {
        StopService();
        if (AgentService.IsInstalled()) Sc("delete", AgentService.Name);
        Registry.LocalMachine.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);
        // Este mismo programa puede estar corriendo desde esa carpeta: la borra otro cuando termine. Los archivos
        // recibidos se quedan, que son de quien usa el equipo.
        foreach (var name in (string[])["temp", ".extract", ".update_staging", "logs"])
            try { Directory.Delete(Path.Combine(Dir, name), recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        File.Delete(Path.Combine(Dir, ClientConfig.FileName));
        File.Delete(Exe + ".old");
        UiHooks.Start(new ProcessStartInfo("cmd.exe", $"/c \"ping -n 6 127.0.0.1 >nul & del /q \"{Exe}\" & rmdir \"{Dir}\"\"") { CreateNoWindow = true, UseShellExecute = false });
    }

    internal static string CommandLine(string exe) => $"\"{exe}\" {AgentService.ServiceArg}";

    internal static string[] Variables(string dir) =>
    [
        "DOTNET_BUNDLE_EXTRACT_BASE_DIR=" + Path.Combine(dir, ".extract"),
        "TEMP=" + Path.Combine(dir, "temp"),
        "TMP=" + Path.Combine(dir, "temp"),
    ];

    // Las claves van en claro hasta que el servicio arranca y las cifra con su cuenta: el fichero nace
    // ya cerrado a los demás.
    private static void WriteConfig(ClientConfig cfg)
    {
        var path = Path.Combine(Dir, ClientConfig.FileName);
        File.Delete(path);
        using var file = new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.FullControl, FileShare.None, 4096, FileOptions.None, Private());
        JsonSerializer.Serialize(file, cfg.ForService());
    }

    internal static FileSecurity Private()
    {
        var acl = new FileSecurity();
        acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var who in (WellKnownSidType[])[WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid])
            acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(who, null), FileSystemRights.FullControl, AccessControlType.Allow));
        return acl;
    }

    private static void StopService()
    {
        if (!AgentService.IsInstalled()) return;
        using var service = new ServiceController(AgentService.Name);
        if (service.Status == ServiceControllerStatus.Stopped) return;
        service.Stop();
        service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
    }

    // Dos agentes con el mismo identificador se quitarían el sitio en el servidor.
    private static void CloseUserAgents()
    {
        foreach (var p in Process.GetProcessesByName("RemoteSocRemoto"))
        {
            using (p)
                if (p.Id != Environment.ProcessId)
                    try { p.Kill(); p.WaitForExit(5000); }
                    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { FileLog.Warn("Un remoto sigue abierto", ex); }
        }
    }

    private static void Sc(params string[] args)
    {
        var psi = new ProcessStartInfo("sc.exe") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"sc {args[0]}: {output.Trim()}");
    }
}
