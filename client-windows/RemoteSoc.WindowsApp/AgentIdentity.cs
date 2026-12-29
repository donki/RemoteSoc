using System.Security.Cryptography.X509Certificates;
using RemoteSoc.Protocol;

namespace RemoteSoc.Client;

/// <summary>
/// Certificado con el que este equipo cifra las sesiones en las que lo controlan. Su huella se publica
/// al registrarse y el servidor se la da a quien vaya a conectar, que solo acepta ese certificado.
/// </summary>
public static class AgentIdentity
{
    private static readonly Lazy<X509Certificate2> Lazy = new(() =>
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RemoteSoc");
        try { Directory.CreateDirectory(dir); } catch (IOException) { }
        return SelfSignedCert.LoadOrCreate(Path.Combine(dir, "agent.pfx"), "RemoteSoc Agent");
    });

    public static X509Certificate2 Certificate => Lazy.Value;
    public static string Fingerprint => SelfSignedCert.Fingerprint(Certificate);
}
