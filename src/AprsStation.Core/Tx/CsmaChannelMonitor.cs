namespace AprsStation.Core.Tx;

/// <summary>Lo que un detector de AFSK puede afirmar. «NotDetected» NO significa «canal libre».</summary>
public enum AfskActivity { Detected, NotDetected, Unavailable }

/// <summary>Evidencia de canal libre/ocupado procedente de una señal de squelch del receptor (COS/COR) u otra fuente de portadora.</summary>
public enum FreeChannelEvidence { Free, Occupied, Unavailable }

/// <summary>Capacidad 1: detectar actividad AFSK (puede probar «ocupado», nunca «libre»).</summary>
public interface IAfskActivitySource { AfskActivity Activity { get; } string Reason { get; } }

/// <summary>Capacidad 2: confirmar canal libre con una señal de portadora (COS/COR). NO esta implementada.</summary>
public interface IFreeChannelConfirmation { FreeChannelEvidence Evidence { get; } string Reason { get; } }

public sealed class NoFreeChannelConfirmation : IFreeChannelConfirmation
{
    public FreeChannelEvidence Evidence => FreeChannelEvidence.Unavailable;
    public string Reason => "no hay confirmación de canal libre (COS/COR no implementado)";
}

/// <summary>Combina las dos capacidades para el CSMA. Ocupado si cualquiera ve ocupación; Libre SOLO si hay confirmación de canal libre Y no hay actividad AFSK;
/// en cualquier otro caso Desconocido. Con el detector AFSK solo, nunca devuelve Libre. <see cref="ValidatedForLiveRf"/> es siempre false en esta etapa.</summary>
public sealed class CsmaChannelMonitor : IChannelMonitor
{
    private readonly IAfskActivitySource _afsk; private readonly IFreeChannelConfirmation _free;
    public CsmaChannelMonitor(IAfskActivitySource afsk, IFreeChannelConfirmation free) { _afsk = afsk; _free = free; }
    public bool IsSimulated => false;
    public bool ValidatedForLiveRf => false;

    public ChannelState State
    {
        get
        {
            var a = _afsk.Activity; var f = _free.Evidence;
            if (a == AfskActivity.Detected || f == FreeChannelEvidence.Occupied) return ChannelState.Busy;
            if (f == FreeChannelEvidence.Free && a == AfskActivity.NotDetected) return ChannelState.Clear;
            return ChannelState.Unknown;
        }
    }

    public string Reason
    {
        get
        {
            var s = State;
            return s == ChannelState.Busy ? "ocupado: " + (_afsk.Activity == AfskActivity.Detected ? _afsk.Reason : _free.Reason)
                 : s == ChannelState.Clear ? "libre: confirmado por portadora y sin AFSK"
                 : "desconocido: " + (_free.Evidence == FreeChannelEvidence.Unavailable ? _free.Reason : _afsk.Reason);
        }
    }
}
