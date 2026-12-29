using System.Collections.Concurrent;

namespace RemoteSocServer;

/// <summary>
/// Freno a quien prueba claves: tras <see cref="MaxFailures"/> fallos en <see cref="Window"/>, las
/// peticiones de esa IP que lleven una clave se rechazan (429) hasta que pase la ventana.
/// </summary>
public sealed class AttemptLimiter(TimeProvider clock)
{
    public const int MaxFailures = 10;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<string, (int Count, DateTimeOffset Since)> _failures = new();

    public bool IsBlocked(string? ip) =>
        _failures.TryGetValue(ip ?? "", out var f) && clock.GetUtcNow() - f.Since < Window && f.Count >= MaxFailures;

    public void Failed(string? ip)
    {
        var now = clock.GetUtcNow();
        if (_failures.Count > 10_000)   // no dejar crecer la tabla sin límite
            foreach (var old in _failures.Where(f => now - f.Value.Since >= Window)) _failures.TryRemove(old.Key, out _);
        _failures.AddOrUpdate(ip ?? "", (1, now), (_, f) => now - f.Since >= Window ? (1, now) : (f.Count + 1, f.Since));
    }

    public void Succeeded(string? ip) => _failures.TryRemove(ip ?? "", out _);
}
