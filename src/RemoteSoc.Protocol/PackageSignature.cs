using System.Security.Cryptography;
using System.Text;

namespace RemoteSoc.Protocol;

/// <summary>
/// Firma de los paquetes que se publican en el servidor (ECDSA P-256). Quien tenga las claves del API no
/// puede, solo con ellas, hacer que el servidor ejecute un programa: hace falta la clave privada, que está
/// fuera del repositorio y del servidor. Se firma plataforma, versión y contenido, para que un paquete
/// bueno no sirva con otra versión ni para otra plataforma.
/// </summary>
public static class PackageSignature
{
    /// <summary>Clave pública de publicación (SubjectPublicKeyInfo en Base64).</summary>
    public const string PublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEogB4Rd9Y2OL1Twh6ZyVD8ZMICqA7TUFqlM/snDjs+/KA/8iXe31IfmiN8eEfWllVzzqBFsF5G6J8ndyUI+EOfw==";

    private static byte[] Statement(string platform, string version, string sha256) =>
        Encoding.UTF8.GetBytes($"RemoteSoc\n{platform}\n{version}\n{sha256.ToLowerInvariant()}");

    public static string Sign(ECDsa key, string platform, string version, string sha256) =>
        Convert.ToBase64String(key.SignData(Statement(platform, version, sha256), HashAlgorithmName.SHA256));

    public static bool IsValid(string platform, string version, string sha256, string? signature, string publicKey = PublicKey)
    {
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
            return key.VerifyData(Statement(platform, version, sha256), Convert.FromBase64String(signature ?? ""), HashAlgorithmName.SHA256);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException) { return false; }
    }
}
