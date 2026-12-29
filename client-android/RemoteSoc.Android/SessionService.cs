using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Runtime;

namespace RemoteSoc.Android;

/// <summary>
/// Mantiene viva la sesión con la app en segundo plano. Sin él, Android corta la red de la
/// app en cuanto deja de estar delante: bastaba con abrir el selector de archivos.
/// </summary>
[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeDataSync)]
public sealed class SessionService : Service
{
    private const string Channel = "sesion";
    private const string AliasExtra = "alias";

    public static void Start(Context context, string alias)
    {
        var intent = new Intent(context, typeof(SessionService)).PutExtra(AliasExtra, alias);
        try
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(26)) context.StartForegroundService(intent);
            else context.StartService(intent);
        }
        catch (Exception ex)
        {
            // La sesión funciona igual con la app delante.
            global::Android.Util.Log.Warn("RemoteSoc", $"Sin servicio de sesión: {ex.Message}");
        }
    }

    public static void Stop(Context context) => context.StopService(new Intent(context, typeof(SessionService)));

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, [GeneratedEnum] StartCommandFlags flags, int startId)
    {
        var alias = intent?.GetStringExtra(AliasExtra) ?? "";
        // Tocar el aviso vuelve a la sesión abierta, sin crear otra.
        var open = PackageManager!.GetLaunchIntentForPackage(PackageName!)!;
        var pending = PendingIntent.GetActivity(this, 0, open, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
        Notification.Builder builder;
        if (OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            ((NotificationManager)GetSystemService(NotificationService)!).CreateNotificationChannel(
                new NotificationChannel(Channel, S.T("Sesión abierta", "Open session"), NotificationImportance.Low));
            builder = new Notification.Builder(this, Channel);
        }
        else
        {
#pragma warning disable CA1422 // Android 7: no hay canales.
            builder = new Notification.Builder(this);
#pragma warning restore CA1422
        }
        var notification = builder
            .SetSmallIcon(Resource.Drawable.ic_monitor)!
            .SetContentTitle(S.T("Sesión abierta", "Open session"))!
            .SetContentText(alias)!
            .SetContentIntent(pending)!
            .SetOngoing(true)!
            .Build()!;
        if (OperatingSystem.IsAndroidVersionAtLeast(29)) StartForeground(1, notification, ForegroundService.TypeDataSync);
        else StartForeground(1, notification);
        return StartCommandResult.NotSticky;
    }

    /// <summary>Android 15 limita las horas en segundo plano y exige parar al agotarlas.</summary>
    public override void OnTimeout(int startId, [GeneratedEnum] ForegroundService fgsType) => StopSelf();

    public override void OnTaskRemoved(Intent? rootIntent) => StopSelf();
}
