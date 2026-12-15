using System.Text;
using AprsStation.Core.Tx;

namespace AprsStation.Core.Position;

/// <summary>Puerto serie de SOLO LECTURA para un GPS. <see cref="Read"/> espera hasta ~0,2 s: devuelve 0 si no llego nada; lanza <see cref="IOException"/> si el puerto se perdio.</summary>
public interface IGpsPort : IDisposable
{
    int Read(byte[] buffer, int offset, int count);
}

public interface IGpsPortFactory
{
    bool IsSimulated { get; }
    /// <summary>Abre el puerto con acceso exclusivo (8N1 a <paramref name="baud"/>). Lanza si esta ocupado, no existe o no se puede abrir.</summary>
    IGpsPort OpenExclusive(string portName, int baud);
}

public sealed record NmeaGpsOptions
{
    /// <summary>Una posicion mas vieja que esto deja de ser «actual» (estado <see cref="PositionState.Stale"/>). Los GPS emiten cada ~1 s.</summary>
    public TimeSpan MaxAge { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>Diferencia maxima admitida entre la hora UTC del GPS y la del reloj del equipo (null = no se comprueba). Una hora lejana indica un GPS mal inicializado (p. ej. rollover de semana GPS) o un reloj mal puesto.</summary>
    public TimeSpan? MaxClockSkew { get; init; } = TimeSpan.FromMinutes(5);
    public TimeSpan ReconnectMin { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan ReconnectMax { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>Si en este tiempo no llega ninguna sentencia interpretable con el puerto abierto, se considera perdido y se reabre.</summary>
    public TimeSpan SilenceLimit { get; init; } = TimeSpan.FromSeconds(10);
}

public sealed record GpsCounters(long Sentences, long Rejected, long Valid, long NoFix, long Reconnects);

/// <summary>Fuente de posicion por GPS NMEA 0183 en un puerto serie. Un hilo lee, ensambla lineas, descarta lo invalido (suma de verificacion, formato, rangos) y mantiene la ULTIMA posicion valida; si pierde el puerto reintenta
/// con espera creciente. <see cref="Current"/> solo da una posicion (<see cref="PositionState.Available"/>) si es valida, reciente (<see cref="NmeaGpsOptions.MaxAge"/>) y coherente con el reloj; un aviso explicito de «sin fix»
/// borra la posicion anterior (no se sigue usando una posicion que el receptor ya no respalda). Cada instante llega repartido en varias sentencias (GGA: altitud; RMC o VTG: velocidad y rumbo): una posicion nueva a la que
/// le falta una parte que la vigente tiene espera a su pareja (<see cref="PartnerWait"/>) en vez de reemplazarla; nunca se mezclan datos de instantes distintos. No escribe nunca en el puerto. La instancia real de la fabrica la crea quien arranca la aplicacion: aqui no se abre hardware.</summary>
public sealed class NmeaGpsSource : IPositionSource
{
    private readonly IGpsPortFactory _f; private readonly string _com; private readonly int _baud; private readonly IClock _clock; private readonly NmeaGpsOptions _o;
    private readonly object _lk = new(); private readonly StringBuilder _line = new(); private bool _overflow;
    private Thread? _t; private volatile bool _stop; private readonly ManualResetEventSlim _wake = new(false);
    private bool _open; private string _openError = "puerto no abierto"; private DateTimeOffset? _lastSentence;
    [Flags] private enum Parts { None = 0, Gga = 1, Speed = 2 }
    private sealed record Held(GpsFix Fix, Parts Parts, string? Time);
    /// <summary>Lo que una posicion incompleta espera a las demas sentencias de su instante antes de usarse tal como llego.</summary>
    private static readonly TimeSpan PartnerWait = TimeSpan.FromSeconds(1.5);
    /// <summary>Si falta la pareja de un instante, el siguiente puede seguir esperando mientras la vigente no sea mas vieja que esto.</summary>
    private static readonly TimeSpan KeepLimit = TimeSpan.FromSeconds(2.5);
    private Parts _fixParts; private string? _fixTime; private Held? _pending;
    private GpsFix? _fix, _last; private NmeaSentence? _rmc, _gga; private DateTimeOffset _rmcAt, _ggaAt; private string _noFixReason = ""; private bool _everSentence;
    private long _sent, _rej, _valid, _nofix, _reconn; private PositionState _published = PositionState.NoData;

    public NmeaGpsSource(IGpsPortFactory factory, string portName, int baud, IClock? clock = null, NmeaGpsOptions? options = null)
    { _f = factory; _com = portName; _baud = baud; _clock = clock ?? new SystemClock(); _o = options ?? new NmeaGpsOptions(); }

    public string Name => "gps " + _com;
    public event Action<PositionResult>? Changed;
    public GpsCounters Counters { get { lock (_lk) return new GpsCounters(_sent, _rej, _valid, _nofix, _reconn); } }

    public void Start()
    {
        lock (_lk) { if (_t != null) return; _stop = false; _t = new Thread(Loop) { IsBackground = true, Name = "gps-nmea" }; _t.Start(); }
    }

    public void Stop()
    {
        Thread? t; lock (_lk) { t = _t; _t = null; _stop = true; }
        _wake.Set(); if (t != null && t != Thread.CurrentThread) t.Join(3000);
        lock (_lk) { _open = false; _openError = "detenido"; }
    }

    public void Dispose() => Stop();

    // ------------------------------------------------------------------ lectura
    private void Loop()
    {
        var wait = _o.ReconnectMin; IGpsPort? port = null; var buf = new byte[512];
        while (!_stop)
        {
            if (port == null)
            {
                try { port = _f.OpenExclusive(_com, _baud); lock (_lk) { _open = true; _openError = ""; _lastSentence = _clock.UtcNow; _line.Clear(); _overflow = false; _everSentence = false; _fix = null; _pending = null; _rmc = null; _gga = null; } wait = _o.ReconnectMin; }
                catch (Exception e)
                {
                    lock (_lk) { _open = false; _openError = $"no se pudo abrir {_com}: {e.Message}"; _reconn++; }
                    Publish(); _wake.Wait(wait); _wake.Reset(); wait = TimeSpan.FromSeconds(Math.Min(_o.ReconnectMax.TotalSeconds, wait.TotalSeconds * 2)); continue;
                }
            }
            try
            {
                int n = port.Read(buf, 0, buf.Length);
                if (n > 0) Feed(buf, n);
                var now = _clock.UtcNow;
                lock (_lk) { if (_lastSentence is DateTimeOffset ls ? now - ls > _o.SilenceLimit : false) throw new IOException("sin sentencias durante " + (int)_o.SilenceLimit.TotalSeconds + " s"); }
            }
            catch (Exception e)
            {
                try { port.Dispose(); } catch (Exception) { }
                port = null; lock (_lk) { _open = false; _openError = $"puerto {_com} perdido: {e.Message}"; _reconn++; _fix = null; _pending = null; }      // un receptor que no se verifica ya no respalda la ultima posicion
                Publish(); _wake.Wait(_o.ReconnectMin); _wake.Reset();                // espera antes de reabrir (adaptador retirado, cable suelto)
                continue;
            }
            Publish();
        }
        try { port?.Dispose(); } catch (Exception) { }
    }

    private void Feed(byte[] b, int n)
    {
        for (int i = 0; i < n; i++)
        {
            char c = (char)b[i];
            if (c == '\n' || c == '\r') { string? ln; lock (_lk) { ln = _overflow || _line.Length == 0 ? null : _line.ToString(); if (_overflow && _line.Length > 0) _rej++; _line.Clear(); _overflow = false; } if (ln != null) ProcessLine(ln); }
            else lock (_lk) { if (_line.Length >= NmeaParser.MaxLength + 8) _overflow = true; else _line.Append(c); }
        }
    }

    /// <summary>Procesa una sentencia ya ensamblada (publico para pruebas y para fuentes que reciben lineas por otro medio).</summary>
    public void ProcessLine(string line)
    {
        var s = NmeaParser.Parse(line); var now = _clock.UtcNow;
        lock (_lk)
        {
            _sent++;
            if (s.Error != null) { _rej++; _noFixReason = "sentencia descartada: " + s.Error; return; }
            if (s.Kind == NmeaKind.Unknown) return;
            _lastSentence = now; _everSentence = true;
            if (_pending is { } due && now - due.Fix.ReceivedAt >= PartnerWait) Use(due);
            switch (s.Kind)
            {
                case NmeaKind.Rmc: _rmc = s; _rmcAt = now; if (!s.Valid) { _nofix++; _fix = null; _noFixReason = "el receptor informa sin fix (RMC)"; } break;
                case NmeaKind.Gga: _gga = s; _ggaAt = now; if (!s.Valid) { _nofix++; _fix = null; _noFixReason = "el receptor informa sin fix (GGA: " + s.Quality + ")"; } break;
                case NmeaKind.Gll: if (!s.Valid) { _nofix++; _fix = null; _noFixReason = "el receptor informa sin fix (GLL)"; } break;
            }
            if (!s.Valid) { if (s.Kind != NmeaKind.Vtg) _pending = null; return; }
            _valid++;
            switch (s.Kind)
            {
                case NmeaKind.Rmc:
                    var g = _gga is { Valid: true } x && x.TimeText == s.TimeText ? x : null;
                    Offer(new Held(Build(s, now, g, s), Parts.Speed | (g != null ? Parts.Gga : Parts.None), s.TimeText), now); break;
                case NmeaKind.Gga:
                    var r = _rmc is { Valid: true } y && y.TimeText == s.TimeText ? y : null;
                    Offer(new Held(Build(s, now, s, r), Parts.Gga | (r != null ? Parts.Speed : Parts.None), s.TimeText), now); break;
                case NmeaKind.Gll:
                    if (_fix == null || (s.TimeText != _fixTime && s.TimeText != _pending?.Time)) Offer(new Held(Build(s, now, null, null), Parts.None, s.TimeText), now);       // la GLL de un instante ya visto no aporta nada
                    break;
                case NmeaKind.Vtg:                                                  // sin hora propia: completa la posicion mas reciente
                    if (s.SpeedKnots == null) break;
                    if (_pending is { } p) Offer(p with { Fix = p.Fix with { SpeedKnots = s.SpeedKnots, CourseDegrees = s.CourseDegrees }, Parts = p.Parts | Parts.Speed }, now);
                    else if (_fix != null) Use(new Held(_fix with { SpeedKnots = s.SpeedKnots, CourseDegrees = s.CourseDegrees }, _fixParts | Parts.Speed, _fixTime));
                    break;
            }
        }
    }

    private void Offer(Held next, DateTimeOffset now)
    {
        bool waits = _fix != null && (_fixParts & ~next.Parts) != 0 && next.Time != _fixTime && now - _fix.ReceivedAt <= _o.MaxAge && (_pending == null || now - _fix.ReceivedAt < KeepLimit);
        if (waits) _pending = next; else Use(next);
    }

    private void Use(Held h) { _fix = _last = h.Fix; _fixParts = h.Parts; _fixTime = h.Time; _pending = null; }

    private GpsFix Build(NmeaSentence pos, DateTimeOffset now, NmeaSentence? gga, NmeaSentence? rmc)
    {
        var prevTime = (_pending?.Fix ?? _fix)?.TimeUtc;
        return new GpsFix(pos.Lat!.Value, pos.Lon!.Value, gga?.AltitudeMeters, rmc?.SpeedKnots, rmc?.CourseDegrees, rmc?.TimeUtc ?? (pos.Kind == NmeaKind.Rmc ? pos.TimeUtc : prevTime), now,
                          gga?.Satellites, gga?.Hdop, "gps nmea", gga?.Quality ?? pos.Quality ?? "GPS");
    }

    // ------------------------------------------------------------------ estado
    public PositionResult Current(DateTimeOffset now)
    {
        lock (_lk)
        {
            if (!_open) return new PositionResult(PositionState.Disconnected, null, _openError, LastKnown: _last);
            if (!_everSentence) return new PositionResult(PositionState.NoData, null, "sin sentencias NMEA interpretables todavia");
            if (_fix == null) return new PositionResult(PositionState.NoFix, null, _noFixReason.Length > 0 ? _noFixReason : "sin posicion valida todavia", LastKnown: _last);
            var fix = _pending is { } p && now - p.Fix.ReceivedAt >= PartnerWait ? p.Fix : _fix;      // la pareja no llego: vale lo que llego
            var age = (now - fix.ReceivedAt).TotalSeconds;
            if (age < 0) age = 0;
            if (age > _o.MaxAge.TotalSeconds) return new PositionResult(PositionState.Stale, null, $"ultima posicion valida hace {age:0} s (maximo {_o.MaxAge.TotalSeconds:0})", age, fix);
            if (_o.MaxClockSkew is TimeSpan skew && fix.TimeUtc is DateTimeOffset gt)
            {
                var diff = (gt + TimeSpan.FromSeconds(age) - now).Duration();
                if (diff > skew) return new PositionResult(PositionState.Invalid, null, $"la hora UTC del GPS difiere {diff.TotalMinutes:0} min del reloj del equipo (maximo {skew.TotalMinutes:0})", age, fix);
            }
            return new PositionResult(PositionState.Available, fix, "posicion GPS valida", age, fix);
        }
    }

    private void Publish()
    {
        var r = Current(_clock.UtcNow); bool changed;
        lock (_lk) { changed = r.State != _published; _published = r.State; }
        if (changed) { try { Changed?.Invoke(r); } catch (Exception) { } }
    }
}

/// <summary>Puerto GPS simulado para pruebas: se le alimenta texto, se le corta o se le hace fallar la apertura. No toca hardware.</summary>
public sealed class SimulatedGpsPortFactory : IGpsPortFactory
{
    private readonly object _lk = new(); private readonly Queue<byte[]> _data = new(); private bool _drop; public bool FailOpen; public int Opens;
    public bool IsSimulated => true;
    public void Feed(string text) { lock (_lk) _data.Enqueue(Encoding.ASCII.GetBytes(text)); }
    public void FeedBytes(byte[] b) { lock (_lk) _data.Enqueue(b); }
    public void Disconnect() { lock (_lk) _drop = true; }
    public IGpsPort OpenExclusive(string portName, int baud)
    {
        lock (_lk) { Opens++; if (FailOpen) throw new IOException("puerto ocupado o inexistente (simulado)"); _drop = false; }
        return new Port(this);
    }
    private sealed class Port : IGpsPort
    {
        private readonly SimulatedGpsPortFactory _o; public Port(SimulatedGpsPortFactory o) { _o = o; }
        public int Read(byte[] buffer, int offset, int count)
        {
            lock (_o._lk)
            {
                if (_o._drop) throw new IOException("adaptador retirado (simulado)");
                if (_o._data.Count > 0) { var b = _o._data.Dequeue(); int n = Math.Min(count, b.Length); Buffer.BlockCopy(b, 0, buffer, offset, n); return n; }
            }
            Thread.Sleep(10); return 0;
        }
        public void Dispose() { }
    }
}
