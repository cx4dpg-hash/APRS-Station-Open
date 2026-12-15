namespace AprsStation.Core.Tx;

public sealed record TxStartResult(bool Started, string Detail);

public sealed record TxStopResult(bool Requested, bool PhysicalReleaseConfirmed, string Detail);

/// <summary>Interfaz de integracion con Dire Wolf (o cualquier motor de transmision). El CONTROLADOR decide si se transmite; el transporte
/// solo ejecuta. Una implementacion real:
/// <list type="bullet">
/// <item><see cref="Start"/>: entrega la trama a Dire Wolf (p. ej. por KISS) y devuelve sin esperar al fin del audio; avisa del fin con
/// <c>TxController.CompleteTransmission</c> y de cualquier fallo con <c>TxController.ReportFault</c>.</item>
/// <item><see cref="RequestStop"/>: pide detener la transmision en curso y liberar el PTT. Debe indicar con honestidad si la liberacion
/// fisica esta CONFIRMADA; si no puede confirmarla, <c>PhysicalReleaseConfirmed</c> debe ser false y el controlador exigira
/// <c>TxController.ConfirmPttReleased()</c> antes de volver a preparar TX.</item>
/// </list>
/// Hoy solo existe <see cref="SimulatedTxTransport"/>: no emite audio, no acciona PTT y no abre puertos.</summary>
public interface ITxTransport
{
    /// <summary>true si el transporte NO controla hardware real (la parada nunca puede considerarse liberacion fisica).</summary>
    bool IsSimulated { get; }
    TxStartResult Start(Guid requestId, TxRequest request);
    TxStopResult RequestStop(Guid? requestId, string reason);
}

/// <summary>Transporte simulado: registra llamadas y permite forzar fallos. NO emite audio, NO acciona PTT, NO abre puertos.</summary>
public sealed class SimulatedTxTransport : ITxTransport
{
    public bool IsSimulated { get; init; } = true;
    public int Starts { get; private set; }
    public int StopRequests { get; private set; }
    public Guid? ActiveRequest { get; private set; }
    public TxRequest? LastRequest { get; private set; }
    public bool FailOnStart { get; set; }
    public bool FailOnStop { get; set; }
    /// <summary>Solo para pruebas de un transporte «real»: hace que la parada afirme liberacion fisica confirmada.</summary>
    public bool ConfirmReleaseOnStop { get; set; }

    public TxStartResult Start(Guid requestId, TxRequest request)
    {
        if (FailOnStart) return new TxStartResult(false, "fallo simulado al iniciar");
        Starts++; ActiveRequest = requestId; LastRequest = request;
        return new TxStartResult(true, "simulado: no se emite audio ni se acciona PTT");
    }

    public TxStopResult RequestStop(Guid? requestId, string reason)
    {
        StopRequests++;
        if (FailOnStop) throw new InvalidOperationException("fallo simulado al solicitar la parada");
        ActiveRequest = null;
        return new TxStopResult(true, ConfirmReleaseOnStop && !IsSimulated, IsSimulated ? "simulado: no hay PTT físico que liberar" : "parada solicitada");
    }
}
