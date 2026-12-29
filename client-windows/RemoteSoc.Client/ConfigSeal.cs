using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using RemoteSoc.Protocol;

namespace RemoteSoc.Client;

/// <summary>
/// Exportación con cifrado asimétrico, para no tener que compartir ninguna frase. Cada cliente tiene un par de claves
/// (ECDH P-256) y solo enseña la pública, su «código»; el servidor cifra para ella con una clave de un solo uso y
/// AES-256-GCM, y solo ese cliente puede abrirlo. Como el código es público, cualquiera podría fabricar un fichero:
/// por eso va firmado con el certificado del servidor y al importarlo se comprueba de quién es.
/// </summary>
public static class ConfigSeal
{
    private const string Magic = "socconf2";
    private const string CodePrefix = "socpub1:";
    private sealed record Header(string EphemeralKey, string Certificate);

    /// <summary>Clave privada nueva (PKCS#8 en base64). No sale nunca del cliente.</summary>
    public static string NewPrivateKey()
    {
        using var key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        return Convert.ToBase64String(key.ExportPkcs8PrivateKey());
    }

    /// <summary>El código que se pega en la web del servidor: la clave pública.</summary>
    public static string PublicCode(string privateKey)
    {
        using var key = Private(privateKey);
        return CodePrefix + Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
    }

    /// <summary>¿Es un fichero cifrado para un cliente (y no con una frase)?</summary>
    public static bool IsSealed(string stored) => stored.StartsWith(Magic + "\n", StringComparison.Ordinal) || stored.StartsWith(Magic + "\r\n", StringComparison.Ordinal);

    /// <exception cref="CryptographicException">El código no es el de un cliente.</exception>
    public static string Encrypt(string text, string publicCode, X509Certificate2 signer)
    {
        using var recipient = Public(publicCode);
        using var once = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var ephemeral = once.ExportSubjectPublicKeyInfo();
        var header = JsonSerializer.Serialize(new Header(Convert.ToBase64String(ephemeral), Convert.ToBase64String(signer.RawData)));
        var data = Encoding.UTF8.GetBytes(text);
        var all = new byte[28 + data.Length];
        RandomNumberGenerator.Fill(all.AsSpan(0, 12));
        using (var aes = new AesGcm(Key(once, recipient, ephemeral, recipient.ExportSubjectPublicKeyInfo()), 16))
            aes.Encrypt(all.AsSpan(0, 12), data, all.AsSpan(28), all.AsSpan(12, 16), Encoding.UTF8.GetBytes(header));
        var signed = $"{Magic}\n{header}\n{Convert.ToBase64String(all)}\n";
        using var rsa = signer.GetRSAPrivateKey() ?? throw new CryptographicException("El certificado del servidor no puede firmar.");
        return signed + Convert.ToBase64String(rsa.SignData(Encoding.UTF8.GetBytes(signed), HashAlgorithmName.SHA256, RSASignaturePadding.Pss)) + "\n";
    }

    /// <summary>El contenido y la huella del certificado que lo firmó.</summary>
    /// <exception cref="CryptographicException">Es para otro cliente, está dañado o la firma no vale.</exception>
    public static (string Text, string SignedBy) Decrypt(string stored, string privateKey)
    {
        try
        {
            var lines = stored.ReplaceLineEndings("\n").Split('\n');
            if (lines.Length < 4 || lines[0] != Magic || JsonSerializer.Deserialize<Header>(lines[1]) is not { EphemeralKey: not null, Certificate: not null } header) throw new CryptographicException();
            using var certificate = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(header.Certificate));
            using var rsa = certificate.GetRSAPublicKey() ?? throw new CryptographicException();
            if (!rsa.VerifyData(Encoding.UTF8.GetBytes($"{lines[0]}\n{lines[1]}\n{lines[2]}\n"), Convert.FromBase64String(lines[3]), HashAlgorithmName.SHA256, RSASignaturePadding.Pss))
                throw new CryptographicException("La firma del fichero no es válida.");

            using var mine = Private(privateKey);
            var ephemeral = Convert.FromBase64String(header.EphemeralKey);
            using var once = Import(ephemeral);
            var all = Convert.FromBase64String(lines[2]);
            var plain = new byte[all.Length - 28];
            using var aes = new AesGcm(Key(mine, once, ephemeral, mine.ExportSubjectPublicKeyInfo()), 16);
            aes.Decrypt(all.AsSpan(0, 12), all.AsSpan(28), all.AsSpan(12, 16), plain, Encoding.UTF8.GetBytes(lines[1]));
            return (Encoding.UTF8.GetString(plain), SelfSignedCert.Fingerprint(certificate));
        }
        catch (Exception ex) when (ex is FormatException or JsonException or OverflowException or ArgumentException) { throw new CryptographicException("El fichero no es una configuración de RemoteSoc.", ex); }
    }

    // Las dos claves públicas entran en la derivación: el resultado solo sirve para este fichero y este cliente.
    private static byte[] Key(ECDiffieHellman own, ECDiffieHellman other, byte[] ephemeral, byte[] recipient)
    {
        using var peer = other.PublicKey;
        return own.DeriveKeyFromHash(peer, HashAlgorithmName.SHA256, null, [.. Encoding.UTF8.GetBytes(Magic), .. ephemeral, .. recipient]);
    }

    private static ECDiffieHellman Private(string pkcs8)
    {
        var key = ECDiffieHellman.Create();
        try { key.ImportPkcs8PrivateKey(Convert.FromBase64String(pkcs8), out _); return key; }
        catch { key.Dispose(); throw; }
    }

    private static ECDiffieHellman Public(string code)
    {
        code = string.Concat(code.Where(c => !char.IsWhiteSpace(c)));   // al pegarlo pueden colarse saltos de línea
        if (!code.StartsWith(CodePrefix, StringComparison.Ordinal)) throw new CryptographicException("No es el código de un cliente.");
        try { return Import(Convert.FromBase64String(code[CodePrefix.Length..])); }
        catch (FormatException ex) { throw new CryptographicException("No es el código de un cliente.", ex); }
    }

    private static ECDiffieHellman Import(byte[] spki)
    {
        var key = ECDiffieHellman.Create();
        try
        {
            key.ImportSubjectPublicKeyInfo(spki, out _);
            if (key.KeySize != 256) throw new CryptographicException("La clave no es P-256.");
            return key;
        }
        catch { key.Dispose(); throw; }
    }
}
