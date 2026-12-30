using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace RemoteSocServer;

/// <summary>
/// Sesiones abiertas, solo en memoria: al reiniciar el servidor hay que volver a entrar. Cada una guarda de quién es y el
/// sello de su contraseña: al cambiarla, desactivar o borrar la cuenta, dejan de valer.
/// </summary>
public sealed class SessionTable(TimeProvider clock)
{
    /// <summary>Sin usar caduca a este tiempo; cada uso la renueva.</summary>
    public static readonly TimeSpan Idle = TimeSpan.FromHours(12);
    /// <summary>Aunque se use sin parar, a los siete días hay que volver a entrar.</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromDays(7);

    private readonly ConcurrentDictionary<string, (string User, string Stamp, DateTimeOffset Opened, DateTimeOffset Used)> _open = new();

    public string Open(string user, string stamp)
    {
        var now = clock.GetUtcNow();
        foreach (var old in _open.Where(s => IsOver(s.Value.Opened, s.Value.Used, now))) _open.TryRemove(old.Key, out _);
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        _open[token] = (user, stamp, now, now);
        return token;
    }

    /// <summary>De quién es la sesión, o null si no vale. <paramref name="stampOf"/> da el sello actual de cada cuenta (null = no puede entrar).</summary>
    public string? UserOf(string? token, Func<string, string?> stampOf)
    {
        if (string.IsNullOrEmpty(token) || !_open.TryGetValue(token, out var s)) return null;
        var now = clock.GetUtcNow();
        if (IsOver(s.Opened, s.Used, now) || stampOf(s.User) != s.Stamp) { _open.TryRemove(token, out _); return null; }
        _open.TryUpdate(token, s with { Used = now }, s);   // si se ha cerrado mientras tanto, no se reabre
        return s.User;
    }

    public void Close(string? token) { if (token is not null) _open.TryRemove(token, out _); }

    private static bool IsOver(DateTimeOffset opened, DateTimeOffset used, DateTimeOffset now) => now - used > Idle || now - opened > Longest;
}
