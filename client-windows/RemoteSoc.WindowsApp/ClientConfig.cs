using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RemoteSoc.WindowsApp;

/// <summary>Roles del cliente (valores de <see cref="ClientConfig.Role"/>).</summary>
public static class ClientRole
{
    public const string Manager = "Manager";
    public const string Remote = "Remote";
}

/// <summary>
/// Configuración del cliente Windows. Se lee de <c>remotesoc-client-conf.json</c> junto al ejecutable
/// si existe; si no, usa valores por defecto (LAN local). El usuario final no toca nada: el
/// JSON viene preconfigurado en el paquete.
/// </summary>
public sealed class ClientConfig
{
    /// <summary>Dirección del servidor; varias separadas por «;» (la de la VPN y la de Internet):
    /// se usa la primera que conteste y, si se corta, se pasa a la siguiente.</summary>
    public string Server { get; set; } = "";
    /// <summary>Clave que pide el servidor a todos los clientes (Server:AccessKey).</summary>
    public string AccessKey { get; set; } = "";
    /// <summary>Huella SHA-256 del certificado del servidor: con ella solo se acepta ese certificado.</summary>
    public string ServerCertSha256 { get; set; } = "";
    /// <summary>Con qué usuario se entró la última vez (solo en los gestores). La contraseña no se guarda.</summary>
    public string User { get; set; } = "";
    /// <summary>La sesión abierta. Vale hasta que se cierra o se quita la confianza a este equipo en la web.</summary>
    public string Session { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public string Alias { get; set; } = "";
    /// <summary>La que hay que saber para controlar ESTE equipo. Cada equipo tiene la suya: si falta, se inventa una.</summary>
    public string ConnectionPassword { get; set; } = "";

    /// <summary>Clave privada de este cliente: abre lo que la web del servidor exporta para él (<see cref="Client.ConfigSeal"/>).</summary>
    public string ImportKey { get; set; } = "";

    /// <summary>Las de los equipos que ya se han controlado desde aquí, por identificador.</summary>
    public Dictionary<string, string> DevicePasswords { get; set; } = [];

    /// <summary>
    /// Rol de este cliente:
    /// <list type="bullet">
    /// <item><c>"Manager"</c> (gestor): ve TODOS los dispositivos (agrupados) y puede controlarlos.</item>
    /// <item><c>"Remote"</c> (remoto): solo se ofrece para ser controlado; NO recibe la lista de los demás.</item>
    /// </list>
    /// Por defecto <c>Manager</c> para no cambiar el comportamiento de instalaciones existentes.
    /// </summary>
    public string Role { get; set; } = ClientRole.Manager;

    /// <summary>Grupo al que pertenece este equipo (lo verá el gestor). El gestor puede reasignarlo.</summary>
    public string Group { get; set; } = "";

    /// <summary>
    /// Dirección del relay que usa ESTE equipo cuando actúa de agente (controlado), por si la
    /// que el servidor entrega al controlador no es alcanzable localmente (p.ej. detrás de NAT).
    /// Vacío = usar la del ticket. Para un servidor local, "127.0.0.1".
    /// </summary>
    public string RelayHost { get; set; } = "";
    public int RelayPort { get; set; } = 0;

    /// <summary>Si está activo, pide confirmación al usuario cuando alguien intenta controlar este equipo.</summary>
    public bool ConfirmAccess { get; set; } = false;

    /// <summary>Deja que quien tenga la contraseña de este equipo llegue, a través de él, a otros de su red
    /// (túneles). Apagado de fábrica: abre más que la pantalla.</summary>
    public bool AllowTunnels { get; set; } = false;

    /// <summary>Cuenta de la nube con la que se entró para guardar la configuración (los tokens, cifrados con DPAPI).</summary>
    public string CloudProvider { get; set; } = "";
    public string CloudTokens { get; set; } = "";

    /// <summary>Túneles guardados en este gestor.</summary>
    public List<Client.TunnelRule> Tunnels { get; set; } = [];

    /// <summary>
    /// Aceptar certificados TLS autofirmados (API HTTPS y sesión cifrada sobre el relay). Activo por
    /// defecto: RemoteSoc genera certificados autofirmados. Ponlo en false solo si instalas certificados
    /// de una CA en la que el sistema confíe (si no, no podrá conectar).
    /// </summary>
    public bool AcceptSelfSignedCerts { get; set; } = true;

    /// <summary>Arrancar automáticamente con Windows (al iniciar sesión). Activo por defecto.</summary>
    public bool AutoStart { get; set; } = true;

    /// <summary>"es", "en" o vacío (el de Windows).</summary>
    public string Language { get; set; } = "";

    /// <summary>Última versión cuyas novedades se han enseñado.</summary>
    public string LastSeenVersion { get; set; } = "";

    /// <summary>La guía ya ha salido sola una vez.</summary>
    public bool GuideSeen { get; set; }

    /// <summary>true si el rol es gestor (comparación insensible a mayúsculas; cualquier valor no
    /// reconocido como "Remote" se trata como gestor por seguridad de compatibilidad).</summary>
    public bool IsManager => !string.Equals(Role, ClientRole.Remote, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Directorio del ejecutable REAL (RemoteSocGestor.exe / RemoteSocRemoto.exe), no el temporal de
    /// extracción del single-file. La config y la carpeta de logs viven aquí, junto al .exe, para
    /// que sean visibles y editables por el usuario (con <c>IncludeAllContentForSelfExtract</c> el
    /// <c>AppContext.BaseDirectory</c> apunta al temporal de extracción, que no sirve).
    /// </summary>
    public static string AppDir =>
        Path.GetDirectoryName(Environment.ProcessPath) is { Length: > 0 } d ? d : AppContext.BaseDirectory;

    internal const string FileName = "remotesoc-client-conf.json";

    public static ClientConfig Load()
    {
        var path = Path.Combine(AppDir, FileName);
        // Configuración de cuando el programa se llamaba RSoc: se lee una vez y se guarda con el nombre nuevo.
        if (!File.Exists(path)) path = Path.Combine(AppDir, "rsoc-client-conf.json");
        ClientConfig cfg;
        try
        {
            cfg = File.Exists(path)
                ? JsonSerializer.Deserialize<ClientConfig>(File.ReadAllText(path),
                      new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new()
                : new();
        }
        catch { cfg = new(); }
        cfg.Session = SecretText.Open(cfg.Session);
        cfg.ConnectionPassword = SecretText.Open(cfg.ConnectionPassword);
        cfg.AccessKey = SecretText.Open(cfg.AccessKey);
        cfg.CloudTokens = SecretText.Open(cfg.CloudTokens);
        cfg.ImportKey = SecretText.Open(cfg.ImportKey);
        cfg.DevicePasswords = cfg.DevicePasswords.Select(p => (p.Key, Value: SecretText.Open(p.Value))).Where(p => p.Value.Length > 0).ToDictionary(p => p.Key, p => p.Value);

        // Overrides por entorno (útil para lanzar varias instancias de demo en una máquina).
        cfg.Server = Env("REMOTESOC_SERVER") ?? cfg.Server;
        cfg.DeviceId = Env("REMOTESOC_DEVICE_ID") ?? cfg.DeviceId;
        cfg.Alias = Env("REMOTESOC_ALIAS") ?? cfg.Alias;
        cfg.ConnectionPassword = Env("REMOTESOC_CONN_PWD") ?? cfg.ConnectionPassword;
        cfg.Role = Env("REMOTESOC_ROLE") ?? cfg.Role;
        cfg.Group = Env("REMOTESOC_GROUP") ?? cfg.Group;

        if (string.IsNullOrWhiteSpace(cfg.DeviceId))
            cfg.DeviceId = Environment.MachineName.ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(cfg.Alias))
            cfg.Alias = Environment.MachineName;
        cfg.Role = cfg.IsManager ? ClientRole.Manager : ClientRole.Remote; // normaliza
        return cfg;

        static string? Env(string name)
        {
            var v = Environment.GetEnvironmentVariable(name);
            return string.IsNullOrWhiteSpace(v) ? null : v;
        }
    }

    /// <summary>Contraseña de conexión al azar (unos 93 bits), sin letras ni cifras que se confundan al copiarla a mano.</summary>
    internal static string NewPassword() => RandomNumberGenerator.GetString("abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789", 16);

    /// <summary>¿Se comprueba que el servidor es el que dice ser? Si no, no se le da la contraseña de este equipo.</summary>
    internal bool ChecksServer => ServerCertSha256.Length > 0 || !AcceptSelfSignedCerts;

    /// <summary>Toma lo de un archivo exportado (o lo que da el servidor) y guarda. Devuelve cuántos equipos trae, sin
    /// contar este. La dirección del servidor solo se pone si no hay: la de aquí puede tener varias.</summary>
    internal int Import(Client.ConfigExport from)
    {
        if (from.HasServer())
        {
            if (Client.ServerAddresses.Parse(Server).Count == 0) Server = from.Server;
            (AccessKey, ServerCertSha256) = (from.AccessKey, from.ServerCertSha256);
            Session = "";   // era del servidor de antes
        }
        var others = from.DevicePasswords.Where(p => p.Key != DeviceId).ToList();
        foreach (var (id, password) in others) DevicePasswords[id] = password;
        Save();
        return others.Count;
    }

    /// <summary>El código de este cliente para la web del servidor. El par de claves se crea la primera vez.</summary>
    internal string ImportCode()
    {
        if (ImportKey.Length == 0) { ImportKey = Client.ConfigSeal.NewPrivateKey(); Save(); }
        return Client.ConfigSeal.PublicCode(ImportKey);
    }

    /// <summary>Lo que necesita el servicio de Windows, y nada más (ni la nube ni los túneles del gestor). Claves en claro.</summary>
    internal ClientConfig ForService()
    {
        var copy = (ClientConfig)MemberwiseClone();
        (copy.Role, copy.AutoStart, copy.CloudProvider, copy.CloudTokens, copy.Tunnels, copy.DevicePasswords, copy.ImportKey, copy.User, copy.Session) = (ClientRole.Remote, false, "", "", [], [], "", "", "");
        return copy;
    }

    /// <summary>Persiste la configuración en remotesoc-client-conf.json (junto al ejecutable).</summary>
    public void Save()
    {
        try
        {
            var stored = (ClientConfig)MemberwiseClone();
            stored.Session = SecretText.Seal(Session);
            stored.ConnectionPassword = SecretText.Seal(ConnectionPassword);
            stored.AccessKey = SecretText.Seal(AccessKey);
            stored.CloudTokens = SecretText.Seal(CloudTokens);
            stored.ImportKey = SecretText.Seal(ImportKey);
            stored.DevicePasswords = DevicePasswords.ToDictionary(p => p.Key, p => SecretText.Seal(p.Value));
            File.WriteAllText(Path.Combine(AppDir, FileName), JsonSerializer.Serialize(stored, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* ignorar errores de escritura */ }
    }
}

/// <summary>
/// Claves de la configuración cifradas con la cuenta de Windows (DPAPI): otro usuario, u otro equipo al
/// que se copie el fichero, no las puede leer. En claro solo están en un paquete recién preparado,
/// hasta que el cliente guarda por primera vez.
/// </summary>
internal static class SecretText
{
    private const string Prefix = "dpapi:";

    public static string Seal(string value) => value.Length == 0 ? "" : Prefix + Convert.ToBase64String(
        ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser));

    public static string Open(string? stored)
    {
        if (stored is null || !stored.StartsWith(Prefix, StringComparison.Ordinal)) return stored ?? "";
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(stored[Prefix.Length..]), null, DataProtectionScope.CurrentUser)); }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            Client.FileLog.Warn("Una clave de la configuración es de otra cuenta de Windows: hay que volver a escribirla", ex);
            return "";
        }
    }
}
