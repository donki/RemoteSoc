using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RemoteSocServer;

/// <summary>
/// Quién ha entrado. Cada sesión guarda de quién es y el sello de su contraseña: al cambiarla, desactivar o borrar la cuenta,
/// deja de valer.
/// <para>Las de la web están solo en memoria y caducan. Las de los programas, con <paramref name="file"/>, son dispositivos de
/// confianza: solo se entra la primera vez, y valen hasta que se cierra la sesión o se les quita la confianza en la web. El
/// fichero guarda la huella de cada una, no la sesión: con él no se puede entrar.</para>
/// </summary>
public sealed class SessionTable(TimeProvider clock, string? file = null)
{
    /// <summary>Sin usar caduca a este tiempo; cada uso la renueva.</summary>
    public static readonly TimeSpan Idle = TimeSpan.FromHours(12);
    /// <summary>Aunque se use sin parar, a los siete días hay que volver a entrar.</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromDays(7);
    /// <summary>Cada cuánto se apunta en el fichero el último uso.</summary>
    public static readonly TimeSpan SaveEvery = TimeSpan.FromHours(1);
    private const int MaxName = 64;

    private sealed record Entry(string Id, string User, string Stamp, string Device, string Address, DateTimeOffset Opened, DateTimeOffset Used);

    /// <summary>Un dispositivo de confianza, como se enseña en la web.</summary>
    public sealed record Trusted(string Id, string User, string Device, string Address, DateTimeOffset Opened, DateTimeOffset Used);

    private readonly Lock _lock = new();
    private readonly Dictionary<string, Entry> _open = Load(file);   // por la huella de la sesión

    public string Open(string user, string stamp, string? device = null, string? address = null)
    {
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        var name = new string([.. (device ?? "").Where(c => !char.IsControl(c))]).Trim();
        lock (_lock)
        {
            var now = clock.GetUtcNow();
            foreach (var old in _open.Where(s => IsOver(s.Value, now)).ToList()) _open.Remove(old.Key);
            var entry = new Entry(Guid.NewGuid().ToString("N"), user, stamp, name.Length > MaxName ? name[..MaxName] : name, address ?? "", now, now);
            _open[Print(token)] = entry;
            if (IsTrusted(entry)) Save();
        }
        return token;
    }

    /// <summary>De quién es la sesión, o null si no vale. <paramref name="stampOf"/> da el sello actual de cada cuenta (null = no puede entrar).</summary>
    public string? UserOf(string? token, Func<string, string?> stampOf)
    {
        if (string.IsNullOrEmpty(token)) return null;
        var print = Print(token);
        lock (_lock)
        {
            if (!_open.TryGetValue(print, out var s)) return null;
            var now = clock.GetUtcNow();
            if (IsOver(s, now)) { _open.Remove(print); return null; }
            var stamp = stampOf(s.User);
            if (stamp != s.Stamp)
            {
                // Sin sello puede ser que no se haya podido leer el fichero de usuarios: el dispositivo volverá a valer.
                if (stamp is null && IsTrusted(s)) return null;
                _open.Remove(print);
                if (IsTrusted(s)) Save();
                return null;
            }
            if (!IsTrusted(s)) _open[print] = s with { Used = now };
            else if (now - s.Used >= SaveEvery) { _open[print] = s with { Used = now }; Save(); }
            return s.User;
        }
    }

    public void Close(string? token)
    {
        if (string.IsNullOrEmpty(token)) return;
        lock (_lock) if (_open.Remove(Print(token), out var s) && IsTrusted(s)) Save();
    }

    /// <summary>Los dispositivos de confianza que siguen valiendo, el último usado primero.</summary>
    public IReadOnlyList<Trusted> Devices(Func<string, string?> stampOf)
    {
        lock (_lock)
            return [.. _open.Values.Where(s => IsTrusted(s) && stampOf(s.User) == s.Stamp).OrderByDescending(s => s.Used)
                .Select(s => new Trusted(s.Id, s.User, s.Device, s.Address, s.Opened, s.Used))];
    }

    /// <summary>Quita la confianza a un dispositivo: tendrá que volver a entrar. Con <paramref name="owner"/>, solo si es suyo.</summary>
    public bool Forget(string id, string? owner = null)
    {
        lock (_lock)
        {
            if (_open.FirstOrDefault(s => IsTrusted(s.Value) && s.Value.Id == id) is not { Key: { } key, Value: { } s }) return false;
            if (owner is not null && !s.User.Equals(owner, StringComparison.OrdinalIgnoreCase)) return false;
            _open.Remove(key);
            Save();
            return true;
        }
    }

    // La cuenta de la configuración no es de nadie ni pide código: esa caduca siempre.
    private bool IsTrusted(Entry s) => file is not null && s.User != RegistryStore.Shared;

    private bool IsOver(Entry s, DateTimeOffset now) => !IsTrusted(s) && (now - s.Used > Idle || now - s.Opened > Longest);

    private static string Print(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    // Si no se puede escribir, siguen valiendo hasta que se reinicie el servidor.
    private void Save()
    {
        try
        {
            File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(_open.Where(s => IsTrusted(s.Value)).ToDictionary()));
            File.Move(file + ".tmp", file!, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static Dictionary<string, Entry> Load(string? file)
    {
        try
        {
            if (file is not null && File.Exists(file) && JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(file)) is { } saved)
                return saved.Where(s => s.Value is { Id: not null, User.Length: > 0, Stamp: not null }).ToDictionary();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return [];
    }
}
