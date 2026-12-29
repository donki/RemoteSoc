using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using Microsoft.Win32;
using RemoteSoc.Client;

namespace RemoteSoc.WindowsApp;

/// <summary>
/// El remoto como servicio de Windows: el equipo se puede controlar sin que nadie haya iniciado sesión.
/// El servicio vive en la sesión 0, que no tiene pantalla; lo que hace es mantener un agente (este mismo
/// ejecutable con <see cref="AgentArg"/>) en la sesión que se ve en la consola, y cambiarlo de sesión cuando cambia.
/// Ese agente corre como sistema, así que no enseña ninguna ventana que se pueda manejar.
/// </summary>
internal sealed class AgentService : ServiceBase
{
    public const string Name = "RemoteSocAgent";
    public const string ServiceArg = "--service", AgentArg = "--service-agent";
    public const string SasEventName = @"Global\RemoteSocAgentSas";
    /// <summary>Código con el que sale el agente cuando ha puesto una versión nueva: el servicio se reinicia con ella.</summary>
    public const int UpdatedExit = 77;
    private const uint NoSession = 0xFFFFFFFF;

    private readonly ManualResetEvent _stop = new(false);
    private Thread? _loop;

    public AgentService() { ServiceName = Name; CanShutdown = true; }

    protected override void OnStart(string[] args)
    {
        _loop = new Thread(Supervise) { IsBackground = true };
        _loop.Start();
    }

    protected override void OnStop()
    {
        _stop.Set();
        _loop?.Join(TimeSpan.FromSeconds(10));
    }

    protected override void OnShutdown() => OnStop();

    private void Supervise()
    {
        WindowsUpdater.CleanUp();
        using var sas = new EventWaitHandle(false, EventResetMode.AutoReset, SasEventName);
        using var job = new KillOnCloseJob();
        Process? agent = null;
        uint session = NoSession;
        var notBefore = DateTime.MinValue;
        WaitHandle[] signals = [_stop, sas];

        while (true)
        {
            int signal = WaitHandle.WaitAny(signals, 1000);
            if (signal == 0) break;
            try
            {
                if (signal == 1) SecureAttention.Send();
                uint now = Native.WTSGetActiveConsoleSessionId();
                if (agent is { HasExited: true })
                {
                    FileLog.Info($"El agente de la sesión {session} ha terminado (código {agent.ExitCode})");
                    if (agent.ExitCode == UpdatedExit)
                    {
                        FileLog.Dispose();
                        Environment.Exit(1);   // sin avisar de la parada: Windows lo reinicia, ya con la versión nueva
                    }
                    agent.Dispose();
                    agent = null;
                    notBefore = DateTime.UtcNow.AddSeconds(3);
                }
                if (agent is not null && now != session)
                {
                    FileLog.Info($"La consola pasa de la sesión {session} a la {(now == NoSession ? "ninguna" : now)}");
                    agent.Kill();
                    agent.WaitForExit(5000);
                    agent.Dispose();
                    agent = null;
                }
                if (agent is null && now != NoSession && DateTime.UtcNow >= notBefore)
                {
                    notBefore = DateTime.UtcNow.AddSeconds(3);
                    agent = Native.StartInSession(now, AgentArg);
                    session = now;
                    job.Add(agent);
                    FileLog.Info($"Agente en marcha en la sesión {now} (pid {agent.Id})");
                }
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { FileLog.Warn("No se pudo atender la sesión de la consola", ex); }
        }
        try { agent?.Kill(); } catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }
    }

    /// <summary>¿Está instalado en este equipo?</summary>
    public static bool IsInstalled()
    {
        using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{Name}");
        return key is not null;
    }

    private static class Native
    {
        [DllImport("kernel32.dll")] public static extern uint WTSGetActiveConsoleSessionId();
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool DuplicateTokenEx(IntPtr token, uint access, IntPtr attributes, int level, int type, out IntPtr copy);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool SetTokenInformation(IntPtr token, int kind, ref uint value, int length);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CreateProcessAsUserW(IntPtr token, string? app, char[] commandLine, IntPtr processAttributes, IntPtr threadAttributes,
            bool inherit, uint flags, IntPtr environment, string? directory, ref StartupInfo startup, out ProcessInformation process);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct StartupInfo
        {
            public int Size; public string? Reserved, Desktop, Title;
            public int X, Y, Width, Height, CharsX, CharsY, Fill, Flags; public short Show, Reserved2;
            public IntPtr Reserved3, Input, Output, Error;
        }
        [StructLayout(LayoutKind.Sequential)] private struct ProcessInformation { public IntPtr Process, Thread; public int ProcessId, ThreadId; }

        /// <summary>Lanza este ejecutable en otra sesión con la cuenta del sistema (solo puede hacerlo un servicio del sistema).</summary>
        public static Process StartInSession(uint session, string argument)
        {
            IntPtr mine = 0, copy = 0;
            try
            {
                const uint MaximumAllowed = 0x02000000;
                if (!OpenProcessToken(Process.GetCurrentProcess().Handle, 0x0002 /* DUPLICATE */, out mine)
                    || !DuplicateTokenEx(mine, MaximumAllowed, 0, 2 /* Impersonation */, 1 /* Primary */, out copy)
                    || !SetTokenInformation(copy, 12 /* SessionId */, ref session, sizeof(uint)))
                    throw new Win32Exception();
                var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Desktop = @"winsta0\default" };
                var line = $"\"{Environment.ProcessPath}\" {argument}\0".ToCharArray();
                if (!CreateProcessAsUserW(copy, null, line, 0, 0, false, 0x08000000 /* NO_WINDOW */, 0, ClientConfig.AppDir, ref startup, out var created))
                    throw new Win32Exception();
                CloseHandle(created.Thread);
                try { return Process.GetProcessById(created.ProcessId); }
                finally { CloseHandle(created.Process); }
            }
            catch (ArgumentException ex) { throw new InvalidOperationException("El agente ha terminado nada más arrancar", ex); }
            finally
            {
                if (copy != 0) CloseHandle(copy);
                if (mine != 0) CloseHandle(mine);
            }
        }
    }

    /// <summary>Si el servicio se cae, Windows cierra también el agente: no quedan dos.</summary>
    private sealed class KillOnCloseJob : IDisposable
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateJobObjectW(IntPtr attributes, string? name);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(IntPtr job, int kind, ref Limits limits, int length);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);

        [StructLayout(LayoutKind.Sequential)]
        private struct Limits
        {
            public long ProcessTime, JobTime; public uint Flags; public nuint MinSet, MaxSet; public uint Processes; public nuint Affinity; public uint Priority, Scheduling;
            public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
            public nuint ProcessMemory, JobMemory, PeakProcess, PeakJob;
        }

        private readonly IntPtr _job = CreateJobObjectW(0, null);

        public KillOnCloseJob()
        {
            var limits = new Limits { Flags = 0x2000 /* KILL_ON_JOB_CLOSE */ };
            if (!SetInformationJobObject(_job, 9 /* Extended */, ref limits, Marshal.SizeOf<Limits>())) FileLog.Warn("Sin trabajo que agrupe al agente", new Win32Exception());
        }

        public void Add(Process process)
        {
            if (!AssignProcessToJobObject(_job, process.Handle)) FileLog.Warn("El agente queda fuera del trabajo", new Win32Exception());
        }

        public void Dispose() => CloseHandle(_job);
    }
}

/// <summary>Ctrl+Alt+Supr: Windows no lo acepta de SendInput, solo de un servicio del sistema.</summary>
internal static class SecureAttention
{
    [DllImport("sas.dll")] private static extern void SendSAS(bool asUser);

    /// <summary>Lo pide el agente; lo hace el servicio.</summary>
    public static void Request()
    {
        try { using var e = EventWaitHandle.OpenExisting(AgentService.SasEventName); e.Set(); }
        catch (Exception ex) when (ex is WaitHandleCannotBeOpenedException or UnauthorizedAccessException) { FileLog.Warn("El servicio no atiende Ctrl+Alt+Supr", ex); }
    }

    /// <summary>La directiva que lo permite se activa solo un momento y se deja como estaba.</summary>
    public static void Send()
    {
        const string Value = "SoftwareSASGeneration";
        using var key = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System");
        var before = key.GetValue(Value);
        bool allowed = before is 1 or 3;
        if (!allowed) key.SetValue(Value, 1, RegistryValueKind.DWord);
        try { SendSAS(false); Thread.Sleep(300); FileLog.Info("Ctrl+Alt+Supr enviado"); }
        finally
        {
            if (!allowed) { if (before is null) key.DeleteValue(Value, false); else key.SetValue(Value, before, RegistryValueKind.DWord); }
        }
    }
}
