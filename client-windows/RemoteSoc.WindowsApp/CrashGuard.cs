using System.Globalization;
using RemoteSoc.Client;

namespace RemoteSoc.WindowsApp;

/// <summary>
/// Gestor global de excepciones del cliente de Windows (constitución general, 6.12): un error que no
/// se esperaba se apunta en el log con su traza, se avisa en el idioma del usuario y el cliente
/// sigue abierto (y conectado). Se instala en <c>Main</c> antes de crear ningún formulario.
/// </summary>
internal static class CrashGuard
{
    private static int _showing;

    public static void Install()
    {
        // Sin esto, WinForms enseña su diálogo de «excepción no controlada» con la traza en inglés
        // y el botón «Salir». Así pasa por ThreadException y lo decidimos aquí.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => OnUiException(e.Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            FileLog.Error("Excepción no observada en una tarea", e.Exception);
            e.SetObserved();
        };
        // Un hilo propio que revienta no se puede frenar: solo queda registrarlo.
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            FileLog.Error($"Excepción no controlada (el proceso se cierra: {e.IsTerminating})", e.ExceptionObject as Exception);
    }

    /// <summary>Un aviso cada vez: si el fallo se repite (un temporizador) no se apilan ventanas.</summary>
    /// <summary>Un error en el hilo de la interfaz: al log y un aviso; el programa sigue.</summary>
    internal static void OnUiException(Exception exception)
    {
        FileLog.Error("Excepción no controlada en el hilo de la interfaz", exception);
        ShowNotice();
    }

    private static void ShowNotice()
    {
        if (Interlocked.Exchange(ref _showing, 1) == 1) return;
        try
        {
            var es = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "es";
            var log = Path.Combine(ClientConfig.AppDir, "logs");
            var text = es
                ? "Ha fallado algo que no se esperaba, pero RemoteSoc sigue abierto. Si se repite, vuelve a intentar lo que hacías o reinicia el programa; para avisar del fallo, envía el log que queda en:\n" + log
                : "Something unexpected failed, but RemoteSoc is still open. If it happens again, try what you were doing once more or restart the program; to report it, send the log saved in:\n" + log;
            UiHooks.Message(text, es ? "RemoteSoc: algo ha fallado" : "RemoteSoc: something went wrong", MessageBoxIcon.Warning);
        }
        catch (Exception ex)
        {
            FileLog.Error("No se pudo enseñar el aviso de error", ex);
        }
        finally
        {
            Interlocked.Exchange(ref _showing, 0);
        }
    }
}
