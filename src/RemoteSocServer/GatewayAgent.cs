using System.Security.Cryptography.X509Certificates;
using RemoteSoc.Client;
using RemoteSoc.Protocol;

namespace RemoteSocServer;

/// <summary>
/// El propio servidor como salida de túneles: se ofrece en la lista de equipos y presta su red, aunque
/// nadie haya iniciado sesión en ningún PC de allí. Apagado de fábrica (Gateway:Enabled) y con contraseña
/// propia; sin contraseña no arranca. Va por su relay como cualquier equipo, así que el cifrado es el mismo.
/// </summary>
public sealed class GatewayAgent(RegistryStore store, IConfiguration config, X509Certificate2 certificate, ILogger<GatewayAgent> log)
    : BackgroundService
{
    private static readonly TimeSpan Poll = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Refresh = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!config.GetValue("Gateway:Enabled", false)) return;
        var password = config["Gateway:Password"];
        if (string.IsNullOrEmpty(password))
        {
            log.LogWarning("Gateway:Enabled está puesto, pero sin Gateway:Password: el servidor no se ofrece para túneles");
            return;
        }
        var id = $"{Environment.MachineName.ToUpperInvariant()}-RED";
        var alias = config["Gateway:Alias"] is { Length: > 0 } a ? a : Environment.MachineName;
        var registration = new RegisterRequest(id, alias, RegistryStore.HashPassword(password),
            SelfSignedCert.Fingerprint(certificate), config["Gateway:Group"] ?? "", ClientKind.Gateway);
        FileLog.Init(Path.Combine(AppContext.BaseDirectory, "logs"), "Tuneles.log");   // quién fue a dónde
        log.LogInformation("El servidor se ofrece como salida de túneles ({Id})", id);

        var next = DateTimeOffset.MinValue;
        try
        {
            while (true)
            {
                if (DateTimeOffset.UtcNow >= next) { store.Register(registration); next = DateTimeOffset.UtcNow + Refresh; }
                while (store.TakePendingSession(id) is { } ticket) _ = ServeAsync(ticket, ct);
                await Task.Delay(Poll, ct);
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task ServeAsync(SessionTicket ticket, CancellationToken ct)
    {
        try
        {
            using var relay = await RelayConnection.OpenAsync(ticket with { RelayHost = "127.0.0.1" }, ct);
            bool allowed = ticket.Mode == SessionMode.Tunnel;   // aquí no hay pantalla que enseñar
            log.LogInformation("Túneles de '{Peer}' {Result} (sesión {Session})", ticket.Peer, allowed ? "aceptados" : "denegados", ticket.SessionId);
            await TunnelLink.ServeAsync(relay.Stream, certificate, ticket.SessionKey, allowed, ct, ticket.Peer);
            log.LogInformation("Túneles de '{Peer}' finalizados (sesión {Session})", ticket.Peer, ticket.SessionId);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { log.LogWarning(ex, "Túneles de '{Peer}' terminados con error (sesión {Session})", ticket.Peer, ticket.SessionId); }
    }
}
