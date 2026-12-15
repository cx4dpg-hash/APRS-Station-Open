using AprsStation.Core.Model;

namespace AprsStation.Core.Tx;

/// <summary>Estados del controlador de TX. El inicio es SIEMPRE <see cref="Disabled"/>; ningun estado se guarda ni se recupera tras un reinicio.</summary>
public enum TxState { Disabled, Ready, Enabled, Transmitting, Blocked }

public enum TxKind { Beacon, Message, Digipeat, IgateToRf, Manual }

/// <summary>Solicitud de transmision. <see cref="DurationSeconds"/> es la duracion TOTAL con el PTT activo (lead + audio + tail), que el controlador
/// compara con sus limites. <see cref="Payload"/> es la carga que solo el transporte interpreta (el controlador no la toca).</summary>
public sealed record TxRequest(TxKind Kind, double DurationSeconds, string Description)
{
    public object? Payload { get; init; }
    /// <summary>Identificador de la operacion si ya existe (la cola unica lo asigna al encolar para que el historial siga UNA sola operacion). null = el controlador genera uno.</summary>
    public Guid? OperationId { get; init; }
    /// <summary>Margen EXTRA para el perro guardian: tiempo que el transporte puede esperar canal libre ANTES de activar el PTT (sin emitir). Acotado por el controlador.</summary>
    public double WaitAllowanceSeconds { get; init; }
}

public enum TxRejectCode { None, NotEnabled, Disabling, Busy, TooLong, TooSoon, HourlyLimit, InvalidRequest, TransportFailed, AuthorizationExpired, DigipeaterOff, DigipeatLimit }

public sealed record TxDecision(bool Accepted, TxRejectCode Code, string Message, Guid? RequestId = null, TimeSpan? RetryAfter = null);

public enum TxOutcome { Completed, Aborted, Failed }

/// <summary>Resultado de una orden de parada. Una SOLICITUD de parada no es una liberacion fisica del PTT:
/// <see cref="PhysicalReleaseConfirmed"/> solo es true si un transporte REAL lo confirma.</summary>
public sealed record StopReport(bool Requested, bool Simulated, bool PhysicalReleaseConfirmed, string Text);

public sealed record TxAuditEntry(DateTimeOffset At, string Event, string Detail);

public sealed record TxStatus(
    TxState State, string Reason, DateTimeOffset? AuthorizedUntil, int TransmissionsLastHour, DateTimeOffset? NextAllowedAt,
    bool TransportSimulated, StopReport? LastStop, bool PttReleasePending);

public interface IClock { DateTimeOffset UtcNow { get; } }

public sealed class SystemClock : IClock { public DateTimeOffset UtcNow => DateTimeOffset.UtcNow; }

/// <summary>Un transporte que avanza su secuencia con el <c>Tick</c> del controlador. Solo el controlador lo invoca (no hay otra via de avance).</summary>
internal interface ITxTickable { void Tick(); }

/// <summary>Un transporte que puede retirar una transmision entregada que todavia no activo el PTT (cancelacion de retransmisiones pendientes).</summary>
internal interface ITxCancellable { bool CancelUnkeyed(Guid requestId, string reason); }

/// <summary>Un transporte con hardware que debe quedar en estado seguro ANTES de autorizar (PTT inactivo verificado) y soltarse al desautorizar.</summary>
internal interface ITxPreparable
{
    /// <summary>null si esta listo; si no, el motivo por el que no se puede preparar.</summary>
    string? PrepareForTx(Profile profile);
    bool IsReadyForTx { get; }
    /// <summary>Lanza si no pudo dejar el PTT inactivo con lectura del controlador.</summary>
    void Disarm();
}
