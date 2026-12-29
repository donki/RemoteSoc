using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace RemoteSoc.Protocol;

/// <summary>
/// Genera (o carga) un certificado X.509 autofirmado con clave privada, persistido como PFX.
/// Lo usan el servidor (HTTPS de la API) y el agente (servidor TLS de la sesión sobre el relay).
/// Al ser autofirmado, la confianza está en su huella SHA-256: el cliente lleva en la configuración
/// la del servidor, y la de cada agente llega al controlador en el billete de sesión.
/// </summary>
public static class SelfSignedCert
{
    /// <summary>Huella SHA-256 del certificado, en hexadecimal y minúsculas.</summary>
    public static string Fingerprint(X509Certificate certificate) =>
        Convert.ToHexStringLower(SHA256.HashData(certificate.GetRawCertData()));

    /// <summary>¿Se acepta el certificado del otro extremo? Con huella conocida, solo ese; sin ella,
    /// cualquiera si se admiten autofirmados y, si no, solo el que valide el sistema.</summary>
    public static bool IsTrusted(X509Certificate? certificate, string? expectedFingerprint, bool acceptSelfSigned, bool systemValid)
    {
        if (!string.IsNullOrWhiteSpace(expectedFingerprint))
            return certificate is not null && string.Equals(Fingerprint(certificate),
                expectedFingerprint.Replace(":", "").Trim(), StringComparison.OrdinalIgnoreCase);
        return acceptSelfSigned || systemValid;
    }

    public static X509Certificate2 LoadOrCreate(string pfxPath, string subjectCn)
    {
        if (File.Exists(pfxPath))
        {
            try { return X509CertificateLoader.LoadPkcs12FromFile(pfxPath, null, X509KeyStorageFlags.Exportable); }
            catch { /* corrupto o ilegible: se regenera */ }
        }

        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest($"CN={subjectCn}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            [new Oid("1.3.6.1.5.5.7.3.1")], false)); // serverAuth

        var now = DateTimeOffset.UtcNow;
        using var cert = req.CreateSelfSigned(now.AddDays(-1), now.AddYears(20));
        var pfx = cert.Export(X509ContentType.Pfx);
        try { File.WriteAllBytes(pfxPath, pfx); } catch { /* sin disco: se usa en memoria */ }
        return X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.Exportable);
    }
}
