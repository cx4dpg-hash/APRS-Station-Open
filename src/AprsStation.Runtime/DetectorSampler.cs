using AprsStation.Core.Tx;

namespace AprsStation.Runtime;

/// <summary>Muestrea el estado del detector (solo lectura) para el resumen: segundos en cada estado y transiciones.</summary>
internal sealed class DetectorSampler
{
    private readonly ChannelActivityDetector _d; private readonly double[] _secs = new double[3]; private ChannelState _last = ChannelState.Unknown; private DateTime _t = DateTime.UtcNow; private int _transitions;
    public DetectorSampler(ChannelActivityDetector d) { _d = d; }
    public void Sample()
    {
        var now = DateTime.UtcNow; var dt = (now - _t).TotalSeconds; _t = now;
        _secs[(int)_last] += dt; var s = _d.State; if (s != _last) { _transitions++; _last = s; }
    }
    public string Summary() => $"detector: Libre={_secs[(int)ChannelState.Clear]:0}s Ocupado={_secs[(int)ChannelState.Busy]:0}s Desconocido={_secs[(int)ChannelState.Unknown]:0}s transiciones={_transitions} ultimo={_last} ({_d.Reason})";
}
