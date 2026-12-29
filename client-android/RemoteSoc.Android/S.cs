using Java.Util;

namespace RemoteSoc.Android;

/// <summary>Textos en español o inglés según el idioma del dispositivo.</summary>
internal static class S
{
    public static bool Spanish => Locale.Default.Language is "es" or "ca" or "gl" or "eu";
    public static string T(string spanish, string english) => Spanish ? spanish : english;
}
