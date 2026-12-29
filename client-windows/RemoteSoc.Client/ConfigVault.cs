using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Konscious.Security.Cryptography;

namespace RemoteSoc.Client;

/// <summary>
/// Cifrado de la configuración que se guarda en la nube o se exporta a un fichero, igual que la bóveda de sOC Credentials: clave
/// por Argon2id (3 pasadas, 64 MB, 2 hilos) sobre una frase que solo sabe el usuario y AES-256-GCM. Ni
/// Google ni Microsoft pueden leerla. Los parámetros van en la cabecera, autenticada con el contenido.
/// </summary>
public static class ConfigVault
{
    private const string Magic = "socconf1";
    private sealed record Header(string Salt, int Iterations, int MemoryKb, int Parallelism);

    public static string Encrypt(string text, string passphrase)
    {
        var header = new Header(Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)), 3, 64 * 1024, 2);
        var line = JsonSerializer.Serialize(header);
        var data = Encoding.UTF8.GetBytes(text);
        var all = new byte[28 + data.Length];
        RandomNumberGenerator.Fill(all.AsSpan(0, 12));
        using var aes = new AesGcm(Key(passphrase, header), 16);
        aes.Encrypt(all.AsSpan(0, 12), data, all.AsSpan(28), all.AsSpan(12, 16), Encoding.UTF8.GetBytes(line));
        return $"{Magic}\n{line}\n{Convert.ToBase64String(all)}\n";
    }

    /// <exception cref="CryptographicException">La frase no es la buena o el fichero está dañado.</exception>
    public static string Decrypt(string stored, string passphrase)
    {
        try
        {
            var lines = stored.ReplaceLineEndings("\n").Split('\n');
            if (lines.Length < 3 || lines[0] != Magic || JsonSerializer.Deserialize<Header>(lines[1]) is not { } header) throw new CryptographicException();
            // Lo que venga de fuera no puede pedir toda la memoria del equipo antes de comprobar nada.
            if (header.MemoryKb is < 8 or > 1024 * 1024 || header.Iterations is < 1 or > 20 || header.Parallelism is < 1 or > 16) throw new CryptographicException();
            var all = Convert.FromBase64String(lines[2]);
            var plain = new byte[all.Length - 28];
            using var aes = new AesGcm(Key(passphrase, header), 16);
            aes.Decrypt(all.AsSpan(0, 12), all.AsSpan(28), all.AsSpan(12, 16), plain, Encoding.UTF8.GetBytes(lines[1]));
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception ex) when (ex is FormatException or JsonException or OverflowException or ArgumentException) { throw new CryptographicException("El fichero no es una configuración de RemoteSoc.", ex); }
    }

    private static byte[] Key(string passphrase, Header h)
    {
        using var argon = new Argon2id(Encoding.UTF8.GetBytes(passphrase))
        { Salt = Convert.FromBase64String(h.Salt), Iterations = h.Iterations, MemorySize = h.MemoryKb, DegreeOfParallelism = h.Parallelism };
        return argon.GetBytes(32);
    }
}

/// <summary>
/// Lo que exporta la web del servidor y se importa en los clientes: las contraseñas de los equipos y, si se
/// pide, los datos para llegar al servidor. Siempre cifrado: para un cliente (<see cref="ConfigSeal"/>) o con una frase (<see cref="ConfigVault"/>).
/// </summary>
public sealed class ConfigExport
{
    public string Server { get; set; } = "";
    public string AccessKey { get; set; } = "";
    public string ServerCertSha256 { get; set; } = "";
    public string ApiUser { get; set; } = "";
    public string ApiPassword { get; set; } = "";
    public Dictionary<string, string> DevicePasswords { get; set; } = [];

    /// <summary>¿Trae también los datos del servidor?</summary>
    public bool HasServer() => Server.Length > 0;

    /// <summary>Huella del servidor que lo firmó; vacía si iba cifrado con una frase. No viaja en el fichero.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string SignedBy { get; private set; } = "";

    /// <summary>¿Hay que preguntar antes de importarlo? Sí, si lo firma un servidor distinto del que ya se conoce.</summary>
    public bool NeedsConfirmation(string knownFingerprint) =>
        SignedBy.Length > 0 && !string.Equals(SignedBy, knownFingerprint.Replace(":", "").Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Cifrado para el cliente de ese código y firmado con el certificado del servidor.</summary>
    /// <exception cref="CryptographicException">El código no es el de un cliente.</exception>
    public string EncryptFor(string publicCode, System.Security.Cryptography.X509Certificates.X509Certificate2 signer) =>
        ConfigSeal.Encrypt(JsonSerializer.Serialize(this), publicCode, signer);

    /// <exception cref="CryptographicException">Es para otro cliente, está dañado o no lo firmó el servidor del que habla.</exception>
    public static ConfigExport OpenSealed(string stored, string privateKey)
    {
        var (text, signedBy) = ConfigSeal.Decrypt(stored, privateKey);
        try
        {
            var export = JsonSerializer.Deserialize<ConfigExport>(text) ?? throw new CryptographicException();
            if (export.HasServer() && export.ServerCertSha256 != signedBy) throw new CryptographicException("El fichero no lo firmó el servidor del que habla.");
            export.SignedBy = signedBy;
            return export;
        }
        catch (JsonException ex) { throw new CryptographicException("El fichero no es una configuración de RemoteSoc.", ex); }
    }

    public string Encrypt(string passphrase) => ConfigVault.Encrypt(JsonSerializer.Serialize(this), passphrase);

    /// <exception cref="CryptographicException">La frase no es la buena o el fichero no es de RemoteSoc.</exception>
    public static ConfigExport Open(string stored, string passphrase)
    {
        try { return JsonSerializer.Deserialize<ConfigExport>(ConfigVault.Decrypt(stored, passphrase)) ?? throw new CryptographicException(); }
        catch (JsonException ex) { throw new CryptographicException("El fichero no es una configuración de RemoteSoc.", ex); }
    }
}
