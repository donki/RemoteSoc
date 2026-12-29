using Java.Util;

namespace RemoteSoc.Android;

/// <summary>Textos en español o inglés: el idioma elegido en «Acerca de» o, si no, el del dispositivo.</summary>
internal static class S
{
    /// <summary>"es", "en" o vacío (el del dispositivo).</summary>
    public static string Chosen { get; set; } = "";
    public static bool Spanish => Chosen.Length > 0 ? Chosen == "es" : Locale.Default.Language is "es" or "ca" or "gl" or "eu";
    public static string Language => Spanish ? "es" : "en";
    public static string T(string spanish, string english) => Spanish ? spanish : english;
}
