using Android.App;
using Android.OS;
using Android.Runtime;
using Android.Widget;
using Java.Util;

namespace RemoteSoc.Android;

/// <summary>
/// Gestor global de excepciones del cliente Android (constitución general, 6.12). Va en la clase
/// Application para quedar enganchado antes de abrir ninguna pantalla: un error que no se esperaba
/// se apunta en logcat (etiqueta «RemoteSoc») con su traza, se avisa en el idioma del usuario y la app
/// sigue abierta.
/// </summary>
[Application]
public class RemoteSocApplication : Application
{
    private const string Tag = "RemoteSoc";
    private static long _lastNotice;

    public RemoteSocApplication(IntPtr handle, JniHandleOwnership ownership) : base(handle, ownership) { }

    public override void OnCreate()
    {
        base.OnCreate();

        AndroidEnvironment.UnhandledExceptionRaiser += (_, e) =>
        {
            global::Android.Util.Log.Error(Tag, $"Excepción no controlada: {e.Exception}");
            e.Handled = true;
            ShowNotice();
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            global::Android.Util.Log.Error(Tag, $"Excepción no observada en una tarea: {e.Exception}");
            e.SetObserved();
        };
        // Un hilo propio que revienta no se puede frenar: solo queda registrarlo.
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            global::Android.Util.Log.Error(Tag, $"Excepción no controlada (se cierra: {e.IsTerminating}): {e.ExceptionObject}");
    }

    /// <summary>Un aviso breve; si el mismo fallo se repite en ráfaga, no se encadenan.</summary>
    private void ShowNotice()
    {
        var now = System.Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastNotice) < 3000) return;
        Interlocked.Exchange(ref _lastNotice, now);
        var es = Locale.Default.Language == "es";
        var text = es
            ? "Ha fallado algo que no se esperaba, pero RemoteSoc sigue abierto. Si se repite, vuelve a intentarlo o reinicia la app."
            : "Something unexpected failed, but RemoteSoc is still open. If it happens again, try once more or restart the app.";
        try
        {
            new Handler(Looper.MainLooper!).Post(() => Toast.MakeText(this, text, ToastLength.Long)?.Show());
        }
        catch (Exception ex)
        {
            global::Android.Util.Log.Error(Tag, $"No se pudo enseñar el aviso de error: {ex}");
        }
    }
}
