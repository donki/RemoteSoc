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
    /// <summary>Con qué usuario se entró la última vez. La contraseña no se guarda.</summary>
    public string User { get; set; } = "";
    /// <summary>La sesión abierta. Vale hasta que se cierra o se quita la confianza a este dispositivo en la web.</summary>
    public string Session { get; set; } = "";

    /// <summary>La contraseña de conexión de cada equipo ya controlado, por identificador.</summary>
    public Dictionary<string, string> DevicePasswords { get; set; } = [];

    /// <summary>Clave privada de este dispositivo: abre lo que la web del servidor exporta para él.</summary>
    public string ImportKey { get; set; } = "";

    /// <summary>El código de este dispositivo para la web del servidor. El par de claves se crea la primera vez.</summary>
    public string ImportCode(Context c)
    {
        if (ImportKey.Length == 0) { ImportKey = RemoteSoc.Client.ConfigSeal.NewPrivateKey(); Save(c); }
        return RemoteSoc.Client.ConfigSeal.PublicCode(ImportKey);
    }

    /// <summary>Aceptar certificados autofirmados cuando no hay huella puesta.</summary>
    public bool AcceptSelfSignedCerts { get; set; } = true;

    /// <summary>Lo suelto que no son claves: idioma, última versión vista, si ya salió la guía…</summary>
    public static string Get(Context c, string name) => c.GetSharedPreferences(Prefs, FileCreationMode.Private)!.GetString(name, "")!;
    public static void Set(Context c, string name, string value) => c.GetSharedPreferences(Prefs, FileCreationMode.Private)!.Edit()!.PutString(name, value)!.Apply();

    public static AndroidConfig Load(Context c)
    {
        var p = c.GetSharedPreferences(Prefs, FileCreationMode.Private)!;
        var cfg = new AndroidConfig
        {
            Server = p.GetString("server", "")!,
            AccessKey = p.GetString("key", "")!,
            ServerCertSha256 = p.GetString("cert", "")!,
            User = p.GetString("person", "")!,
            Session = p.GetString("session", "")!,
            DevicePasswords = ParsePasswords(p.GetString("passwords", "")),
            ImportKey = p.GetString("importKey", "")!,
            AcceptSelfSignedCerts = p.GetBoolean("acceptSelfSigned", true),
        };
        cfg.ImportFile(c);
        return cfg;
    }

    /// <summary>Preparar un dispositivo sin teclear nada: se deja el JSON en la carpeta de la app (por cable
    /// o adb) y se recoge al abrirla. El servidor solo se toma si aún no hay; las contraseñas de los equipos, siempre.
    /// El fichero, que lleva claves, se borra.</summary>
    private void ImportFile(Context c)
    {
        if (c.GetExternalFilesDir(null)?.AbsolutePath is not { } dir) return;
        var path = System.IO.Path.Combine(dir, "remotesoc-config.json");
        try
        {
            if (!File.Exists(path)) return;
            var text = File.ReadAllText(path);
            if (Server.Length == 0 && Parse(text) is { } v)
            {
                Server = v.GetValueOrDefault("Server", "");
                AccessKey = v.GetValueOrDefault("AccessKey", "");
                ServerCertSha256 = v.GetValueOrDefault("ServerCertSha256", "");
            }
            foreach (var (id, password) in ParsePasswords(text)) DevicePasswords[id] = password;
            Save(c);
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Toma lo de un archivo exportado (o lo que da el servidor) y guarda. La dirección del servidor solo
    /// se pone si no hay: la de aquí puede tener varias.</summary>
    public void Import(Context c, RemoteSoc.Client.ConfigExport from)
    {
        if (from.HasServer())
        {
            if (Server.Length == 0) Server = from.Server;
            (AccessKey, ServerCertSha256) = (from.AccessKey, from.ServerCertSha256);
            Session = "";   // era del servidor de antes
        }
        foreach (var (id, password) in from.DevicePasswords) DevicePasswords[id] = password;
        Save(c);
    }

    public void Save(Context c)
    {
        var e = c.GetSharedPreferences(Prefs, FileCreationMode.Private)!.Edit()!;
        e.PutString("server", Server);
        e.PutString("key", AccessKey);
        e.PutString("cert", ServerCertSha256);
        e.PutString("person", User);
        e.PutString("session", Session);
        e.Remove("user");   // la cuenta que compartían todos, de antes de que cada persona tuviera la suya
        e.Remove("pass");
        e.PutString("passwords", JsonSerializer.Serialize(new { DevicePasswords }));
        e.Remove("conn");   // la que valía para todos, de antes de que cada equipo tuviera la suya
        e.PutString("importKey", ImportKey);
        e.PutBoolean("acceptSelfSigned", AcceptSelfSignedCerts);
        e.Apply();
    }

    /// <summary>Las contraseñas de equipos («DevicePasswords») que haya en un JSON.</summary>
    public static Dictionary<string, string> ParsePasswords(string? text)
    {
        try
        {
            using var json = JsonDocument.Parse(text ?? "");
            return json.RootElement.TryGetProperty("DevicePasswords", out var all)
                ? all.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString() ?? "") : [];
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return []; }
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
