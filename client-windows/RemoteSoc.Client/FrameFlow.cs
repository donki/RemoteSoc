using System.Diagnostics;

namespace RemoteSoc.Client;

/// <summary>
/// Control de flujo de la imagen en el agente. No deja más de <see cref="MaxInFlight"/> fotogramas sin
/// acusar: si la línea no da más, se mandan menos fotogramas pero el que llega es reciente. Con lo que
/// tarda cada acuse se baja la calidad cuando la línea se ahoga y se recupera cuando se despeja.
/// </summary>
public sealed class FrameFlow(Func<TimeSpan>? clock = null)
{
    public const int MaxInFlight = 3;
    public const int MinQuality = 25;
    private static readonly TimeSpan Slow = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan Fast = TimeSpan.FromMilliseconds(140);

    private readonly long _start = Stopwatch.GetTimestamp();
    private readonly Lock _lock = new();
    private readonly Queue<(int Sequence, TimeSpan SentAt)> _inFlight = new();
    private readonly SemaphoreSlim _acked = new(0);
    private int _sequence;
    private int _reduction;

    private TimeSpan Now => clock?.Invoke() ?? Stopwatch.GetElapsedTime(_start);

    public int InFlight { get { lock (_lock) return _inFlight.Count; } }

    /// <summary>La calidad que toca ahora, según la pedida y el estado de la línea.</summary>
    public int Quality(int requested)
    {
        lock (_lock) return Math.Max(Math.Min(requested, MinQuality), requested - _reduction);
    }

    /// <summary>Apunta un fotograma que se va a enviar y devuelve su número.</summary>
    public int Sending()
    {
        lock (_lock)
        {
            _inFlight.Enqueue((++_sequence, Now));
            return _sequence;
        }
    }

    /// <summary>Llegó el acuse de ese fotograma (y, por tanto, de los anteriores).</summary>
    public void Acknowledged(int sequence)
    {
        lock (_lock)
        {
            TimeSpan? took = null;
            while (_inFlight.Count > 0 && _inFlight.Peek().Sequence <= sequence)
                took = Now - _inFlight.Dequeue().SentAt;
            if (took is null) return;
            if (took > Slow) _reduction = Math.Min(60, _reduction + 10);
            else if (took < Fast) _reduction = Math.Max(0, _reduction - 3);
        }
        _acked.Release();
    }

    /// <summary>Espera a que haya sitio para otro fotograma.</summary>
    public async Task WaitForRoomAsync(CancellationToken ct)
    {
        while (InFlight >= MaxInFlight) await _acked.WaitAsync(ct);
    }
}
