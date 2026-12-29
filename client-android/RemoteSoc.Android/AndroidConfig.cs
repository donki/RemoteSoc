using System.Text.Json;
using Android.Content;

namespace RemoteSoc.Android;

/// <summary>Configuración del cliente Android (SharedPreferences, privada de la app y fuera de las copias de seguridad).</summary>
internal sealed class AndroidConfig
{
    // El nombre antiguo se conserva: cambiarlo borraría los ajustes de quien actualiza.
    private const string Prefs = "rsoc";

    /// <summary>Una o varias direcciones separadas por «;»: se usa la primera que conteste.</summary>
    public string Server { get; set; } = "";
    public string AccessKey { get; set; } = "";
    public string ServerCertSha256 { get; set; } = "";
    public string ApiUser { get; set; } = "";
    public string ApiPassword { get; set; } = "";
    public string ConnectionPassword { get; set; } = "";

    /// <summary>Aceptar certificados autofirmados cuando no hay huella puesta.</summary>
    public bool AcceptSelfSignedCerts { get; set; } = true;

    public static AndroidConfig Load(Context c)
    {
        var p = c.GetSharedPreferences(Prefs, FileCreationMode.Private)!;
        return new AndroidConfig
        {
            Server = p.GetString("server", "")!,
            AccessKey = p.GetString("key", "")!,
            ServerCertSha256 = p.GetString("cert", "")!,
            ApiUser = p.GetString("user", "")!,
            ApiPassword = p.GetString("pass", "")!,
            ConnectionPassword = p.GetString("conn", "")!,
            AcceptSelfSignedCerts = p.GetBoolean("acceptSelfSigned", true),
        };
    }

    public void Save(Context c)
    {
        var e = c.GetSharedPreferences(Prefs, FileCreationMode.Private)!.Edit()!;
        e.PutString("server", Server);
        e.PutString("key", AccessKey);
        e.PutString("cert", ServerCertSha256);
        e.PutString("user", ApiUser);
        e.PutString("pass", ApiPassword);
        e.PutString("conn", ConnectionPassword);
        e.PutBoolean("acceptSelfSigned", AcceptSelfSignedCerts);
        e.Apply();
    }

    /// <summary>Datos de una configuración pegada (el mismo JSON que los paquetes privados de Windows);
    /// null si el texto no lo es.</summary>
    public static Dictionary<string, string>? Parse(string? text)
    {
        try
        {
            using var json = JsonDocument.Parse(text ?? "");
            var values = json.RootElement.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String)
                .ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.OrdinalIgnoreCase);
            return values.ContainsKey("Server") ? values : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }
    }
}
