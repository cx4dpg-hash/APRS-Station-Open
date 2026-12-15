using AprsStation.Core.Model;
using AprsStation.Core.Tx;

namespace AprsStation.Core.Position;

/// <summary>Posicion normalizada, igual para cualquier fuente (fija, GPS NMEA, futuras). Latitud/longitud en grados decimales WGS84 (N y E positivos); velocidad en nudos (la unidad de APRS); rumbo verdadero 0-360.</summary>
public sealed record GpsFix(double Latitude, double Longitude, double? AltitudeMeters, double? SpeedKnots, double? CourseDegrees, DateTimeOffset? TimeUtc, DateTimeOffset ReceivedAt,
                            int? Satellites, double? Hdop, string Source, string Quality)
{
    public double? SpeedKmh => SpeedKnots * 1.852;
}

public enum PositionState
{
    /// <summary>Posicion valida y reciente: la unica que puede usarse como actual.</summary>
    Available,
    /// <summary>La fuente no esta configurada.</summary>
    NotConfigured,
    /// <summary>El puerto no se pudo abrir o se perdio (desconexion, adaptador retirado, ocupado).</summary>
    Disconnected,
    /// <summary>Puerto abierto pero aun no llegaron sentencias interpretables.</summary>
    NoData,
    /// <summary>El receptor informa que no tiene fix (V, calidad 0...) o aun no hubo ninguna posicion valida.</summary>
    NoFix,
    /// <summary>Hubo una posicion valida pero es mas vieja que el maximo permitido.</summary>
    Stale,
    /// <summary>Datos incoherentes (coordenadas imposibles, hora del GPS lejos del reloj...).</summary>
    Invalid,
    /// <summary>El puerto del GPS coincide con el del PTT o el TNC: no se abre.</summary>
    Conflict,
}

/// <summary><see cref="Fix"/> es NO nulo SOLO si <see cref="State"/> es <see cref="PositionState.Available"/>: no hay forma de leer una posicion vencida o invalida como si fuera actual.
/// <see cref="LastKnown"/> es informativa (por ejemplo para mostrar «ultima posicion conocida») y nunca debe transmitirse como actual.</summary>
public sealed record PositionResult(PositionState State, GpsFix? Fix, string Reason, double? AgeSeconds = null, GpsFix? LastKnown = null)
{
    public bool IsCurrent => State == PositionState.Available && Fix != null;
}

/// <summary>CONTRATO de cualquier fuente de posicion. Las fuentes futuras (gpsd, API de ubicacion de Windows, etc.) solo implementan esto: el planificador de balizas y el motor no conocen mas.</summary>
public interface IPositionSource : IDisposable
{
    string Name { get; }
    /// <summary>Estado y posicion en este instante. Debe ser barato y seguro entre hilos; la vigencia se evalua con <paramref name="now"/>.</summary>
    PositionResult Current(DateTimeOffset now);
    /// <summary>Cambios de estado (no cada posicion).</summary>
    event Action<PositionResult>? Changed;
    void Start();
    void Stop();
}

/// <summary>Posicion fija del perfil (<c>Station.Location</c> con modo Fija). Siempre vigente si las coordenadas son validas.</summary>
public sealed class FixedPositionSource : IPositionSource
{
    private readonly LocationInfo _l; private readonly string _name;
    public FixedPositionSource(LocationInfo location, string name = "fija") { _l = location; _name = name; }
    public string Name => _name;
    public event Action<PositionResult>? Changed { add { } remove { } }
    public void Start() { }
    public void Stop() { }
    public void Dispose() { }

    public PositionResult Current(DateTimeOffset now)
    {
        if (_l.Mode != LocationMode.Fixed) return new PositionResult(PositionState.NotConfigured, null, "ubicacion no configurada como fija");
        if (!NmeaParser.ValidCoordinates(_l.Latitude, _l.Longitude)) return new PositionResult(PositionState.Invalid, null, "coordenadas fijas fuera de rango o (0,0)");
        var fix = new GpsFix(_l.Latitude, _l.Longitude, _l.AltitudeMeters, null, null, null, now, null, null, "fija", "fija");
        return new PositionResult(PositionState.Available, fix, "posicion fija del perfil", 0, fix);
    }
}

/// <summary>Sin ubicacion configurada: nunca hay posicion.</summary>
public sealed class NoPositionSource : IPositionSource
{
    private readonly string _why;
    public NoPositionSource(string why = "ubicacion no configurada") { _why = why; }
    public string Name => "ninguna";
    public event Action<PositionResult>? Changed { add { } remove { } }
    public void Start() { }
    public void Stop() { }
    public void Dispose() { }
    public PositionResult Current(DateTimeOffset now) => new(PositionState.NotConfigured, null, _why);
}

public static class PositionSources
{
    /// <summary>Elige la fuente segun el perfil. GPS: solo con <c>Gps.Enabled</c>, un puerto distinto del PTT y del TNC externo y una fabrica de puertos (null = nunca se abre hardware).</summary>
    public static IPositionSource For(Profile p, IGpsPortFactory? ports, IClock clock, NmeaGpsOptions? options = null)
    {
        var l = p.Station.Location;
        switch (l.Mode)
        {
            case LocationMode.Fixed: return new FixedPositionSource(l);
            case LocationMode.Gps:
                {
                    if (!p.Gps.Enabled) return new NoPositionSource("GPS desactivado en el perfil");
                    var com = p.Gps.SerialPort ?? "";
                    var conflict = Conflict(p, com);
                    if (conflict != null) return new BlockedPositionSource(conflict);
                    if (ports == null) return new NoPositionSource("sin fabrica de puertos GPS (no se abre hardware)");
                    return new NmeaGpsSource(ports, com, p.Gps.BaudRate, clock, options);
                }
            default: return new NoPositionSource();
        }
    }

    /// <summary>Un puerto COM no puede servir a dos funciones: el del GPS no puede ser el del PTT (RTS/DTR serie) ni el del TNC externo por serie.</summary>
    public static string? Conflict(Profile p, string com)
    {
        if (string.IsNullOrWhiteSpace(com)) return "GPS sin puerto";
        if ((p.Ptt.Method == PttMethod.SerialRts || p.Ptt.Method == PttMethod.SerialDtr) && string.Equals(p.Ptt.SerialPort, com, StringComparison.OrdinalIgnoreCase)) return $"el puerto {com} del GPS es el del PTT";
        if (p.ExternalTnc.Enabled && p.ExternalTnc.Transport == TncTransport.Serial && string.Equals(p.ExternalTnc.SerialPort, com, StringComparison.OrdinalIgnoreCase)) return $"el puerto {com} del GPS es el del TNC externo";
        return null;
    }
}

internal sealed class BlockedPositionSource : IPositionSource
{
    private readonly string _why;
    public BlockedPositionSource(string why) { _why = why; }
    public string Name => "gps (bloqueado)";
    public event Action<PositionResult>? Changed { add { } remove { } }
    public void Start() { }
    public void Stop() { }
    public void Dispose() { }
    public PositionResult Current(DateTimeOffset now) => new(PositionState.Conflict, null, _why + ": no se abre");
}
