using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using RemoteSoc.Client;

namespace RemoteSoc.WindowsApp;

/// <summary>Lo que se guarda en la nube: lo común a todos los equipos del usuario y lo propio de cada uno.</summary>
internal sealed class CloudProfile
{
    public sealed class Machine
    {
        public string Alias { get; set; } = "";
        public string Group { get; set; } = "";
        public string ConnectionPassword { get; set; } = "";
        public bool ConfirmAccess { get; set; }
        public bool AllowTunnels { get; set; }
        public bool AutoStart { get; set; } = true;
    }

    public string Server { get; set; } = "";
    public string AccessKey { get; set; } = "";
    public string ServerCertSha256 { get; set; } = "";
    public string ApiUser { get; set; } = "";
    public string ApiPassword { get; set; } = "";
    public string Language { get; set; } = "";
    public List<TunnelRule> Tunnels { get; set; } = [];
    public Dictionary<string, Machine> Machines { get; set; } = [];

    /// <summary>Pone lo de este equipo, sin tocar lo de los demás.</summary>
    public void Take(ClientConfig c)
    {
        (Server, AccessKey, ServerCertSha256, Language) = (c.Server, c.AccessKey, c.ServerCertSha256, c.Language);
        // Un remoto no tiene usuario de gestión ni túneles: no debe borrar los que guardó un gestor.
        if (c.IsManager) (ApiUser, ApiPassword, Tunnels) = (c.ApiUser, c.ApiPassword, [.. c.Tunnels]);
        Machines[c.DeviceId] = new() { Alias = c.Alias, Group = c.Group, ConnectionPassword = c.ConnectionPassword,
            ConfirmAccess = c.ConfirmAccess, AllowTunnels = c.AllowTunnels, AutoStart = c.AutoStart };
    }

    /// <summary>Aplica lo común y, si este equipo se guardó alguna vez, lo suyo.</summary>
    public void Apply(ClientConfig c)
    {
        (c.Server, c.AccessKey, c.ServerCertSha256, c.Language) = (Server, AccessKey, ServerCertSha256, Language);
        if (c.IsManager) (c.ApiUser, c.ApiPassword, c.Tunnels) = (ApiUser, ApiPassword, [.. Tunnels]);
        if (!Machines.TryGetValue(c.DeviceId, out var m)) return;
        (c.Alias, c.Group, c.ConnectionPassword) = (m.Alias, m.Group, m.ConnectionPassword);
        (c.ConfirmAccess, c.AllowTunnels, c.AutoStart) = (m.ConfirmAccess, m.AllowTunnels, m.AutoStart);
    }
}

/// <summary>Guardar y recuperar la configuración en el Google Drive o el OneDrive del usuario, cifrada con su frase.</summary>
internal sealed class CloudConfig(ClientConfig cfg, CloudAccount account)
{
    private static string Id(string key) => typeof(CloudConfig).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == key)?.Value ?? "";

    /// <summary>Los proveedores que este programa tiene registrados (sin identificador no se ofrecen).</summary>
    public static IReadOnlyList<CloudProvider> Providers { get; } = new[]
    {
        CloudProvider.ForGoogle(Id("GoogleClientId"), Id("GoogleClientSecret")),
        CloudProvider.ForMicrosoft(Id("MicrosoftClientId")),
    }.Where(p => p.ClientId.Length > 0).ToList();

    /// <summary>La cuenta con la que ya se entró en este equipo, si hay una.</summary>
    public static CloudAccount Open(ClientConfig cfg, CloudProvider provider)
    {
        var account = UiHooks.CreateCloud(provider);
        if (cfg.CloudProvider == provider.Name && cfg.CloudTokens.Length > 0)
            try { account.Tokens = JsonSerializer.Deserialize<CloudTokens>(cfg.CloudTokens); } catch (JsonException) { }
        account.TokensChanged += t => { cfg.CloudProvider = provider.Name; cfg.CloudTokens = JsonSerializer.Serialize(t); cfg.Save(); };
        return account;
    }

    public static void Forget(ClientConfig cfg) { cfg.CloudProvider = cfg.CloudTokens = ""; cfg.Save(); }

    /// <summary>Guarda. Si ya había algo, la frase tiene que abrirlo: así no se pierde lo de los demás equipos.</summary>
    /// <exception cref="CryptographicException">La frase no es la de lo que hay guardado.</exception>
    public async Task SaveAsync(string passphrase, CancellationToken ct = default)
    {
        var profile = await ReadAsync(passphrase, ct) ?? new();
        profile.Take(cfg);
        var text = await Task.Run(() => ConfigVault.Encrypt(JsonSerializer.Serialize(profile), passphrase), ct);
        await account.UploadAsync(text, ct);
        if (await account.DownloadAsync(ct) != text) throw new CloudException(L.T("La configuración no se ha guardado bien. Inténtalo otra vez."));
        FileLog.Info("Configuración guardada en la nube");
    }

    /// <summary>Recupera; false si no hay nada guardado.</summary>
    public async Task<bool> RestoreAsync(string passphrase, CancellationToken ct = default)
    {
        if (await ReadAsync(passphrase, ct) is not { } profile) return false;
        profile.Apply(cfg);
        cfg.Save();
        FileLog.Info("Configuración recuperada de la nube");
        return true;
    }

    private async Task<CloudProfile?> ReadAsync(string passphrase, CancellationToken ct)
    {
        if (await account.DownloadAsync(ct) is not { } stored) return null;
        var json = await Task.Run(() => ConfigVault.Decrypt(stored, passphrase), ct);
        return JsonSerializer.Deserialize<CloudProfile>(json);
    }
}
