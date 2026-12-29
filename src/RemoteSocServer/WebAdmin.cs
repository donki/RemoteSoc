using System.Security.Cryptography;
using System.Text.Json;

namespace RemoteSocServer;

/// <summary>
/// La cuenta «admin» de la web de gestión. Su contraseña se genera al azar, se enseña una sola vez y solo se
/// guarda derivada (PBKDF2) en un fichero junto al servidor. Mientras no se haya creado, la web solo contesta
/// a la red propia y se entra con la cuenta de gestión.
/// </summary>
internal sealed class WebAdmin(string path)
{
    public const string User = "admin";
    public const string FileName = "remotesoc-web-admin.json";
    private const int Rounds = 210_000, HashSize = 64;
    private const string Alphabet = "abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";   // sin las que se confunden

    private sealed record Stored(string Salt, string Hash, int Rounds);

    /// <summary>Junto al servidor, o donde diga Web:AdminFile.</summary>
    public static WebAdmin From(IConfiguration config) =>
        new(config["Web:AdminFile"] is { Length: > 0 } other ? other : Path.Combine(AppContext.BaseDirectory, FileName));

    /// <summary>¿Hay contraseña de admin?</summary>
    public bool Exists => File.Exists(path);

    /// <summary>Cambia con cada contraseña nueva: las sesiones abiertas con la anterior dejan de valer.</summary>
    public string Stamp => Load()?.Salt ?? "";

    /// <summary>Crea (o renueva) la contraseña, unos 116 bits al azar, y la devuelve: no se puede volver a leer.</summary>
    public string NewPassword()
    {
        var password = RandomNumberGenerator.GetString(Alphabet, 20);
        var salt = RandomNumberGenerator.GetBytes(16);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(new Stored(Convert.ToBase64String(salt), Convert.ToBase64String(Derive(password, salt, Rounds)), Rounds)));
        File.Move(temp, path, overwrite: true);
        return password;
    }

    public bool IsValid(string? user, string? password)
    {
        if (Load() is not { } s) return false;
        // Se deriva siempre: lo que tarda no dice si el usuario era el bueno.
        bool same = CryptographicOperations.FixedTimeEquals(Derive(password ?? "", Convert.FromBase64String(s.Salt), s.Rounds), Convert.FromBase64String(s.Hash));
        return same & string.Equals(user, User, StringComparison.OrdinalIgnoreCase);
    }

    private static byte[] Derive(string password, byte[] salt, int rounds) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, rounds, HashAlgorithmName.SHA512, HashSize);

    // Un fichero dañado no deja entrar a nadie: se arregla creando otra contraseña.
    private Stored? Load()
    {
        try { return JsonSerializer.Deserialize<Stored>(File.ReadAllText(path)) is { Salt: not null, Hash: not null, Rounds: > 0 } s ? s : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
}
