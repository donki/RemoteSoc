namespace RemoteSoc.Protocol;

/// <summary>Un apartado de texto: su título y un párrafo por línea.</summary>
public sealed record TextSection(string Title, IReadOnlyList<string> Lines);

/// <summary>
/// Novedades y textos legales, en español e inglés, comunes a la web del servidor, Windows y Android. Van
/// incrustados desde Textos\: una línea «# título» y debajo un párrafo por línea.
/// </summary>
public static class AppTexts
{
    /// <summary>Cuántas versiones se cuentan en Novedades (constitución general, 6.7).</summary>
    public const int NewsVersions = 5;
    public const string SourceUrl = "https://github.com/donki/RemoteSoc";
    public const string ContactEmail = "jsoladelarosa@gmail.com";

    /// <summary>Las últimas versiones, de la más nueva a la más antigua; el título es el número de versión.</summary>
    public static IReadOnlyList<TextSection> News(string language) => Read("novedades", language).Take(NewsVersions).ToList();

    /// <summary>Privacidad, licencia y aviso legal.</summary>
    public static IReadOnlyList<TextSection> Legal(string language) => Read("legal", language);

    private static List<TextSection> Read(string name, string language)
    {
        using var stream = typeof(AppTexts).Assembly.GetManifestResourceStream($"{name}.{(language == "es" ? "es" : "en")}.txt")!;
        using var reader = new StreamReader(stream);
        var list = new List<TextSection>();
        while (reader.ReadLine() is { } line)
        {
            if (line.StartsWith("# ", StringComparison.Ordinal)) list.Add(new(line[2..].Trim(), new List<string>()));
            else if (line.Trim().Length > 0) ((List<string>)list[^1].Lines).Add(line.Trim());
        }
        return list;
    }
}
