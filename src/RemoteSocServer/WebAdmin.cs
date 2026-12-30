using System.Security.Cryptography;
using System.Text.Json;

namespace RemoteSocServer;

/// <summary>
/// La cuenta «admin» de la web de gestión. Su contraseña se genera al azar, se enseña una sola vez y solo se
/// guarda derivada (PBKDF2) en un fichero junto al servidor. Mientras no se haya creado, la web solo contesta
/// a la red propia y se entra con la cuenta de gestión.
/// <para>Con la contraseña hace falta además un código de un solo uso. Su secreto se crea la primera vez que se entra y se
/// guarda cifrado con la contraseña: el fichero solo no sirve para calcular códigos.</para>
/// </summary>
internal sealed class WebAdmin(string path, TimeProvider? time = null)
{
    public const string User = "admin";
    public const string FileName = "remotesoc-web-admin.json";
    private const int Rounds = 210_000, HashSize = 64;
    private const string Alphabet = "abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";   // sin las que se confunden

    private static readonly TimeSpan SetupLifetime = TimeSpan.FromMinutes(10);

    private sealed record Stored(string Salt, string Hash, int Rounds, string? Totp = null);

    /// <summary>Qué pasa al intentar entrar.</summary>
    public enum SignIn { Wrong, NeedsCode, NeedsSetup, WrongCode, Ok }

    private readonly TimeProvider _clock = time ?? TimeProvider.System;
    private readonly Lock _lock = new();
    private (byte[] Secret, string Stamp, DateTimeOffset Until)? _setup;   // enseñado y aún sin confirmar
    private long _lastStep;

    /// <summary>Junto al servidor, o donde diga Web:AdminFile.</summary>
    public static WebAdmin From(IConfiguration config, TimeProvider? time = null) =>
        new(config["Web:AdminFile"] is { Length: > 0 } other ? other : Path.Combine(AppContext.BaseDirectory, FileName), time);

    /// <summary>¿Hay contraseña de admin?</summary>
    public bool Exists => File.Exists(path);

    /// <summary>Cambia con cada contraseña nueva: las sesiones abiertas con la anterior dejan de valer.</summary>
    public string Stamp => Load()?.Salt ?? "";

    /// <summary>Crea (o renueva) la contraseña, unos 116 bits al azar, y la devuelve: no se puede volver a leer.</summary>
    public string NewPassword()
    {
        var password = RandomNumberGenerator.GetString(Alphabet, 20);
        var salt = RandomNumberGenerator.GetBytes(16);
        Save(new Stored(Convert.ToBase64String(salt), Convert.ToBase64String(Derive(password, salt, Rounds)), Rounds));
        return password;
    }

    /// <summary>Comprueba la contraseña y el código. La primera vez da el secreto que hay que poner en la aplicación de
    /// códigos, y no se entra ni se guarda hasta que se escribe uno bueno.</summary>
    public (SignIn Result, byte[]? NewSecret) TryEnter(string? user, string? password, string? code)
    {
        if (!IsValid(user, password)) return (SignIn.Wrong, null);
        lock (_lock)
        {
            if (Load() is not { } s) return (SignIn.Wrong, null);
            var now = _clock.GetUtcNow();
            byte[] secret;
            if (s.Totp is null)
            {
                if (_setup is not { } pending || pending.Stamp != s.Salt || pending.Until < now)
                    _setup = pending = (RandomNumberGenerator.GetBytes(RemoteSocServer.Totp.SecretSize), s.Salt, now + SetupLifetime);
                secret = pending.Secret;
                if (string.IsNullOrWhiteSpace(code)) return (SignIn.NeedsSetup, secret);
            }
            else
            {
                if (string.IsNullOrWhiteSpace(code)) return (SignIn.NeedsCode, null);
                try { secret = OpenSecret(s, password!); }
                catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException) { return (SignIn.WrongCode, null); }
            }
            if (RemoteSocServer.Totp.Match(secret, code, now, _lastStep) is not { } step) return (SignIn.WrongCode, null);
            if (s.Totp is null) { Save(s with { Totp = SealSecret(s, password!, secret) }); _setup = null; }
            _lastStep = step;
            return (SignIn.Ok, null);
        }
    }

    private static byte[] SecretKey(Stored s, string password) =>
        Derive(password, [.. Convert.FromBase64String(s.Salt), .. "totp"u8], s.Rounds)[..32];

    private static string SealSecret(Stored s, string password, byte[] secret)
    {
        byte[] nonce = RandomNumberGenerator.GetBytes(12), sealedText = new byte[secret.Length], tag = new byte[16];
        using var aes = new AesGcm(SecretKey(s, password), 16);
        aes.Encrypt(nonce, secret, sealedText, tag);
        return Convert.ToBase64String([.. nonce, .. tag, .. sealedText]);
    }

    private static byte[] OpenSecret(Stored s, string password)
    {
        var all = Convert.FromBase64String(s.Totp!);
        var secret = new byte[Math.Max(0, all.Length - 28)];
        using var aes = new AesGcm(SecretKey(s, password), 16);
        aes.Decrypt(all.AsSpan(0, 12), all.AsSpan(28), all.AsSpan(12, 16), secret);
        return secret;
    }

    private void Save(Stored s)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(s));
        File.Move(temp, path, overwrite: true);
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
