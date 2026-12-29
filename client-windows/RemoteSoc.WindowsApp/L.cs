using System.Globalization;

namespace RemoteSoc.WindowsApp;

/// <summary>
/// Textos de la interfaz en español e inglés (General, sección 7). La clave es el texto en español;
/// una prueba comprueba que todos los que usa el código tienen su traducción.
/// </summary>
internal static class L
{
    /// <summary>"es" o "en".</summary>
    public static string Language { get; private set; } = FromWindows();

    /// <summary>Idioma de los ajustes; vacío = el de Windows.</summary>
    public static void Use(string? language) => Language = language is "es" or "en" ? language : FromWindows();

    public static string T(string spanish, params object?[] args)
    {
        var text = Language == "en" && English.TryGetValue(spanish, out var english) ? english : spanish;
        return args.Length == 0 ? text : string.Format(CultureInfo.CurrentCulture, text, args);
    }

    private static string FromWindows() => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName is "es" or "ca" or "gl" or "eu" ? "es" : "en";

    internal static readonly IReadOnlyDictionary<string, string> English = new Dictionary<string, string>
    {
        ["Ver la contraseña"] = "Show password",
        ["Aceptar"] = "OK",
        ["Cancelar"] = "Cancel",
        ["Guardar"] = "Save",
        ["Permitir"] = "Allow",
        ["Denegar"] = "Deny",
        ["Un equipo remoto"] = "A remote computer",
        ["RemoteSoc: solicitud de control"] = "RemoteSoc: control request",
        ["«{0}» quiere controlar este equipo."] = "“{0}” wants to control this computer.",
        ["Verá la pantalla y podrá usar el teclado y el ratón. ¿Lo permites?"] = "They will see the screen and use the keyboard and mouse. Allow it?",
        ["Novedades de RemoteSoc"] = "What's new in RemoteSoc",
        ["Ajustes de RemoteSoc"] = "RemoteSoc settings",
        ["Servidor (varias direcciones separadas por «;»: se usa la primera que conteste)"] = "Server (several addresses separated by “;”: the first one that answers is used)",
        ["Clave de acceso del servidor"] = "Server access key",
        ["Huella SHA-256 del certificado del servidor"] = "Server certificate SHA-256 fingerprint",
        ["Usuario de gestión"] = "Management user",
        ["Contraseña de gestión"] = "Management password",
        ["Contraseña para controlar este equipo"] = "Password to control this computer",
        ["Nombre de este equipo"] = "Name of this computer",
        ["Grupo"] = "Group",
        ["Idioma"] = "Language",
        ["Idioma de Windows"] = "Windows language",
        ["La dirección del servidor no es válida. Escríbela como https://IP:puerto."] = "The server address is not valid. Write it as https://IP:port.",
        ["Salir de pantalla completa"] = "Exit full screen",
        ["Pantalla completa"] = "Full screen",
        ["● Conectado"] = "● Connected",
        ["● Reconectando…"] = "● Reconnecting…",
        ["Ha fallado algo que no se esperaba, pero RemoteSoc sigue abierto. Si se repite, vuelve a intentar lo que hacías o reinicia el programa; para avisar del fallo, envía el log que queda en:"] = "Something unexpected failed, but RemoteSoc is still open. If it happens again, try what you were doing once more or restart the program; to report it, send the log saved in:",
        ["RemoteSoc: algo ha fallado"] = "RemoteSoc: something went wrong",
        ["Cortar"] = "Cut",
        ["Copiar"] = "Copy",
        ["Pegar"] = "Paste",
        ["Seleccionar todo"] = "Select all",
        ["Abrir RemoteSoc"] = "Open RemoteSoc",
        ["Confirmar cuando me controlen"] = "Ask before someone controls me",
        ["Iniciar con Windows"] = "Start with Windows",
        ["Ajustes"] = "Settings",
        ["Novedades"] = "What's new",
        ["Salir"] = "Exit",
        ["Sigue activo en la bandeja del sistema."] = "Still running in the notification area.",
        ["RemoteSoc gestor: {0}"] = "RemoteSoc manager: {0}",
        ["RemoteSoc remoto: {0}"] = "RemoteSoc remote: {0}",
        ["Sin grupo"] = "No group",
        ["Nadie está controlando este equipo"] = "Nobody is controlling this computer",
        ["Controlado por: {0}"] = "Controlled by: {0}",
        ["Enviar archivo a los equipos remotos conectados"] = "Send a file to the connected remote computers",
        ["Archivo recibido: {0}"] = "File received: {0}",
        ["No se pudo enviar {0}. Comprueba que el archivo existe y que la sesión sigue abierta."] = "Could not send {0}. Check that the file exists and the session is still open.",
        ["Enviado: {0}"] = "Sent: {0}",
        ["Actualización disponible (v{0}). Descargando…"] = "Update available (v{0}). Downloading…",
        ["Instalando la actualización v{0}…"] = "Installing update v{0}…",
        ["Selecciona primero un equipo de la lista."] = "Choose a computer from the list first.",
        ["Escritorio remoto (RDP)"] = "Remote Desktop (RDP)",
        ["Dirección o nombre del equipo «{0}»:"] = "Address or name of the computer “{0}”:",
        ["No se pudo abrir Escritorio remoto. Comprueba que está instalado en este equipo."] = "Could not open Remote Desktop. Check that it is installed on this computer.",
        ["Mover a grupo"] = "Move to group",
        ["Mover a grupo…"] = "Move to group…",
        ["Grupo para «{0}» (vacío = sin grupo):"] = "Group for “{0}” (empty = no group):",
        ["No se pudo mover de grupo. Comprueba la conexión con el servidor e inténtalo otra vez."] = "Could not change the group. Check the connection to the server and try again.",
        ["Conectar con «{0}»"] = "Connect to “{0}”",
        ["Contraseña de conexión"] = "Connection password",
        ["Controlar"] = "Control",
        ["Doble clic: controlar. Clic derecho: más opciones."] = "Double-click: control. Right-click: more options.",
        ["No hay ningún equipo conectado."] = "No computers connected.",
        ["Pedir confirmación cuando alguien controle este equipo"] = "Ask me before someone controls this computer",
        ["Este equipo"] = "This computer",
        ["Equipos por grupo"] = "Computers by group",
        ["{0} (gestor)"] = "{0} (manager)",
        ["El servidor no acepta las claves. Revísalas en Ajustes."] = "The server rejects the credentials. Check them in Settings.",
        ["Demasiados intentos con claves erróneas. Espera cinco minutos."] = "Too many attempts with wrong credentials. Wait five minutes.",
        ["No se llega al servidor. Comprueba la red y la dirección en Ajustes."] = "The server cannot be reached. Check the network and the address in Settings.",
        ["No se pudo conectar: la contraseña de conexión no es correcta o el equipo se ha desconectado."] = "Could not connect: the connection password is wrong or the computer has gone offline.",
        ["No se pudo conectar: no se llega al servidor. Comprueba la red e inténtalo otra vez."] = "Could not connect: the server cannot be reached. Check the network and try again.",
        ["Te están controlando (1 sesión)"] = "You are being controlled (1 session)",
        ["Te están controlando ({0} sesiones)"] = "You are being controlled ({0} sessions)",
        ["Sin contraseña"] = "No password",
        ["Puesta"] = "Set",
        ["ID de este equipo"] = "ID of this computer",
        ["Este equipo se puede controlar en remoto"] = "This computer can be controlled remotely",
        ["● Conectando…"] = "● Connecting…",
        ["Enviar archivo"] = "Send file",
        ["Calidad de la imagen"] = "Image quality",
        ["Elegir pantalla"] = "Choose screen",
        ["● Archivo recibido: {0}"] = "● File received: {0}",
        ["● Esperando al equipo remoto…"] = "● Waiting for the remote computer…",
        ["● El equipo remoto cerró la sesión"] = "● The remote computer closed the session",
        ["● El equipo remoto no ha aceptado el control"] = "● The remote computer did not allow the control",
        ["● La sesión se ha cortado"] = "● The session was interrupted",
        ["Pantalla {0}"] = "Screen {0}",
        ["Blanco y negro"] = "Black and white",
        ["Alta"] = "High",
        ["Media"] = "Medium",
        ["Baja"] = "Low",
        ["Mínima"] = "Minimum",
        ["Enviar archivo al equipo remoto"] = "Send a file to the remote computer",
        ["● Enviando {0}: {1} %"] = "● Sending {0}: {1}%",
        ["● Enviado: {0}"] = "● Sent: {0}",
        ["● No se pudo enviar {0}"] = "● Could not send {0}",
    };
}
