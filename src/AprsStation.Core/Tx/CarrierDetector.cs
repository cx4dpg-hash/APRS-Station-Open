namespace AprsStation.Core.Tx;

/// <summary>Segunda evidencia de canal para las retransmisiones del digipeater, complementaria del DCD de Dire Wolf: ve PORTADORAS (con datos, con voz o mudas).</summary>
public interface ICarrierSense
{
    /// <summary>Busy = portadora presente o liberada hace menos de la guarda; Unknown = la medida no es fiable ahora (no se retransmite); Clear = ruido de fondo presente de forma continua.</summary>
    ChannelState State { get; }
    /// <summary>Explicacion legible del estado actual.</summary>
    string Reason { get; }
}

/// <summary>Sin copia del audio de recepcion no se pueden ver portadoras: el estado del canal no es fiable.</summary>
public sealed class UnavailableCarrierSense : ICarrierSense
{
    public UnavailableCarrierSense(string reason) { Reason = reason; }
    public ChannelState State => ChannelState.Unknown;
    public string Reason { get; }
}

public sealed record CarrierOptions
{
    /// <summary>Caida del ruido (dB bajo la referencia) que declara portadora, sostenida durante <see cref="OnsetMs"/>.</summary>
    public double BusyDropDb { get; init; } = 7;
    /// <summary>Mientras hay portadora, cualquier bloque por debajo de esta caida la mantiene (histeresis).</summary>
    public double ReleaseDropDb { get; init; } = 5;
    public int OnsetMs { get; init; } = 40;
    /// <summary>Tiempo continuo sin portadora para declarar libre.</summary>
    public int GuardMs { get; init; } = AprsActivityTracker.DigipeatGuardMs;
    public double CalibrationSeconds { get; init; } = 5;
    /// <summary>Referencia minima de ruido (dBFS en la banda medida). Por debajo no hay ruido de discriminador: silenciador cerrado o entrada sin señal.</summary>
    public double MinReferenceDb { get; init; } = -62;
    /// <summary>Por debajo, la entrada esta en silencio (radio transmitiendo, silenciada o desconectada).</summary>
    public double SilenceDb { get; init; } = -85;
    /// <summary>Una «portadora» continua mas larga que esto se trata como un cambio de nivel: se vuelve a calibrar (mientras tanto no se retransmite).</summary>
    public double StuckSeconds { get; init; } = 180;
    public double MaxAgeSeconds { get; init; } = 0.5;
    /// <summary>Confirmacion de la referencia: duracion minima de la señal oida (caida bajo la referencia).</summary>
    public int ConfirmEpisodeMs { get; init; } = 100;
    /// <summary>Confirmacion: al terminar la señal, el ruido debe volver estable (desviacion tipica maxima, dB, en una ventana igual a la guarda). Medido en reposo real: 1,3 dB tipico, 2,4 maximo.</summary>
    public double ConfirmMaxSpreadDb { get; init; } = 2.5;
    /// <summary>Confirmacion: distancia maxima entre el nivel recuperado y la referencia.</summary>
    public double ConfirmMaxOffsetDb { get; init; } = 4;
}

/// <summary>Detector de portadora por SILENCIAMIENTO DEL RUIDO: con el silenciador del receptor abierto, una portadora FM apaga el ruido del discriminador, tenga o no modulacion. Mide la potencia de 5,5 a 9 kHz
/// (por encima de la voz y de AFSK) en bloques de 10 ms sobre la COPIA del audio que ya recibe el observador, sin procesos ni decodificadores propios y sin guardar audio.
/// <list type="bullet">
/// <item><b>Confirmacion</b>: lo aprendido al calibrar puede ser una portadora que ya estaba presente. Por eso NUNCA se declara libre hasta oir una señal completa: una caida sostenida bajo la referencia seguida del regreso
/// a un ruido estable en la referencia. Si el ruido sube mas de <see cref="CarrierOptions.BusyDropDb"/> sobre ella, la referencia no era el reposo: se adopta el nivel nuevo y se vuelve a exigir confirmacion.</item>
/// <item><b>Referencia</b>: nivel del ruido en reposo, aprendido en <see cref="CarrierOptions.CalibrationSeconds"/> y seguido despues solo mientras no hay portadora (sube deprisa, baja despacio: absorbe cambios de ganancia y deriva).</item>
/// <item><b>No fiable</b>: calibrando, sin audio reciente, entrada en silencio, referencia sin ruido (silenciador cerrado) o frecuencia de muestreo distinta de 48 kHz.</item>
/// <item><b>Limites</b>: señales que caen menos de <see cref="CarrierOptions.BusyDropDb"/> no se ven; una bajada brusca de ganancia se interpreta como portadora hasta recalibrar; una referencia tomada durante una portadora
/// solo podria confirmarse si OTRA señal mas fuerte empezara y terminara mientras la primera sigue presente.</item>
/// </list></summary>
public sealed class CarrierDetector : ICarrierSense
{
    private const int Fs = 48000, Block = 480;                       // 10 ms

    private struct Biquad
    {
        public double B0, B1, B2, A1, A2, X1, X2, Y1, Y2;
        public static Biquad Make(double f, double q, bool high)
        {
            double w = 2 * Math.PI * f / Fs, c = Math.Cos(w), al = Math.Sin(w) / (2 * q), a0 = 1 + al, k = high ? (1 + c) / 2 : (1 - c) / 2;
            return new Biquad { B0 = k / a0, B1 = (high ? -(1 + c) : (1 - c)) / a0, B2 = k / a0, A1 = -2 * c / a0, A2 = (1 - al) / a0 };
        }
        public double Run(double x) { double y = B0 * x + B1 * X1 + B2 * X2 - A1 * Y1 - A2 * Y2; X2 = X1; X1 = x; Y2 = Y1; Y1 = y; return y; }
    }

    private readonly CarrierOptions _o; private readonly IClock _clock; private readonly object _lk = new();
    // paso alto Butterworth de 8.º orden a 5,5 kHz (la voz a 3 kHz queda a mas de 40 dB) y paso bajo de 4.º a 9 kHz
    private readonly Biquad[] _f = { Biquad.Make(5500, 0.5098, true), Biquad.Make(5500, 0.6013, true), Biquad.Make(5500, 0.9000, true), Biquad.Make(5500, 2.5629, true), Biquad.Make(9000, 0.5412, false), Biquad.Make(9000, 1.3066, false) };
    private readonly List<double> _cal = new();
    private double _sum, _ref = double.NaN, _level = -120; private int _n, _below, _silent; private bool _active, _closed, _badRate;
    private DateTimeOffset? _lastFeed, _lastBusy, _activeSince; private long _recalibrations, _unconfirmations;
    private bool _confirmed; private int _above, _deep, _pending, _quietCount; private readonly double[] _quiet;

    public CarrierDetector(IClock? clock = null, CarrierOptions? options = null) { _clock = clock ?? new SystemClock(); _o = options ?? new CarrierOptions(); _quiet = new double[Math.Max(2, _o.GuardMs / 10)]; }

    /// <summary>Ruido en reposo aprendido (dBFS en la banda medida); NaN mientras no hay referencia.</summary>
    public double ReferenceDb { get { lock (_lk) return _ref; } }
    public double LevelDb { get { lock (_lk) return _level; } }
    public long Recalibrations { get { lock (_lk) return _recalibrations; } }
    /// <summary>La referencia ya se confirmo con una señal completa.</summary>
    public bool Confirmed { get { lock (_lk) return _confirmed; } }
    /// <summary>Veces que el ruido subio sobre la referencia y hubo que volver a confirmarla.</summary>
    public long Unconfirmations { get { lock (_lk) return _unconfirmations; } }

    public void Feed(ReadOnlySpan<short> samples, int sampleRate)
    {
        lock (_lk)
        {
            _badRate = sampleRate != Fs; if (_badRate) return;
            var now = _clock.UtcNow;
            if (_lastFeed is DateTimeOffset prev && (now - prev).TotalSeconds > _o.MaxAgeSeconds) _lastBusy = now;          // vuelve el audio: la guarda cuenta desde ahora
            _lastFeed = now;
            foreach (var s in samples)
            {
                double y = s / 32768.0; for (int i = 0; i < _f.Length; i++) y = _f[i].Run(y);
                _sum += y * y; if (++_n < Block) continue;
                OnBlock(10 * Math.Log10(_sum / Block + 1e-12), now); _sum = 0; _n = 0;
            }
        }
    }

    /// <summary>Se perdieron datos entre el puente y el detector: la guarda vuelve a contar.</summary>
    public void NotifyGap() { lock (_lk) _lastBusy = _clock.UtcNow; }

    private void Recalibrate() { _ref = double.NaN; _cal.Clear(); _active = false; _activeSince = null; _below = 0; _confirmed = false; _above = _deep = _pending = _quietCount = 0; }

    private void OnBlock(double db, DateTimeOffset now)
    {
        _level = db;
        if (db < _o.SilenceDb)
        {
            _lastBusy = now; _below = 0; _quietCount = 0;
            if (++_silent == 1000) { Recalibrate(); _recalibrations++; }          // 10 s de silencio: al volver el audio se aprende de nuevo
            return;
        }
        _silent = 0;
        if (double.IsNaN(_ref))
        {
            _cal.Add(db); _lastBusy = now;
            if (_cal.Count < (int)(_o.CalibrationSeconds * 100)) return;
            var sorted = _cal.OrderBy(v => v).ToList(); double r = sorted[(int)(sorted.Count * 0.8)]; _cal.Clear();
            _closed = r < _o.MinReferenceDb; if (!_closed) _ref = r;
            return;
        }
        double d = db - _ref;
        _above = d > _o.BusyDropDb ? _above + 1 : 0;
        if (_above * 10 >= _o.OnsetMs)
        {   // el ruido es claramente MAYOR que la referencia: aquello no era el reposo (p. ej. una portadora presente al calibrar)
            _ref = db; _confirmed = false; _unconfirmations++; _active = false; _activeSince = null; _above = _below = _deep = _pending = _quietCount = 0; _lastBusy = now;
            return;
        }
        _below = d < -_o.BusyDropDb ? _below + 1 : 0;
        if (d < -_o.ReleaseDropDb) _quietCount = 0; else _quiet[_quietCount++ % _quiet.Length] = db;
        if (!_active && _below * 10 >= _o.OnsetMs) { _active = true; _activeSince = now; _lastBusy = now; _deep = _below; _pending = 0; }
        else if (_active && d < -_o.ReleaseDropDb) _deep++;
        if (_active)
        {
            if (d < -_o.ReleaseDropDb) _lastBusy = now;
            else if (now - _lastBusy!.Value >= TimeSpan.FromMilliseconds(_o.GuardMs)) { _active = false; _activeSince = null; if (_deep * 10 >= _o.ConfirmEpisodeMs) _pending = 10; }
            if (_active && now - _activeSince!.Value > TimeSpan.FromSeconds(_o.StuckSeconds)) { Recalibrate(); _recalibrations++; }
        }
        if (!_active && _pending > 0)
        {   // señal completa recien terminada: la referencia queda confirmada si el ruido volvio, estable, a su nivel (solo vale en los primeros 100 ms)
            _pending--;
            if (!_confirmed && _quietCount >= _quiet.Length)
            {
                double mean = _quiet.Average(), spread = Math.Sqrt(_quiet.Average(v => (v - mean) * (v - mean)));
                if (spread <= _o.ConfirmMaxSpreadDb && Math.Abs(mean - _ref) <= _o.ConfirmMaxOffsetDb) { _confirmed = true; _pending = 0; }
            }
        }
        if (!_active && !double.IsNaN(_ref) && d >= -_o.ReleaseDropDb)
        {
            _ref += (db - _ref) * (d > 0 ? 0.02 : 0.005);          // ~0,5 s al subir, ~2 s al bajar
            if (_ref < _o.MinReferenceDb) { _closed = true; Recalibrate(); }
        }
    }

    public ChannelState State { get { lock (_lk) return Evaluate().State; } }
    public string Reason { get { lock (_lk) return Evaluate().Reason; } }

    private (ChannelState State, string Reason) Evaluate()
    {
        var now = _clock.UtcNow;
        if (_badRate) return (ChannelState.Unknown, "el audio no es de 48 kHz");
        if (_lastFeed is not DateTimeOffset f || (now - f).TotalSeconds > _o.MaxAgeSeconds) return (ChannelState.Unknown, "sin audio reciente");
        if (_silent >= 10) return (ChannelState.Unknown, "la entrada de audio está en silencio");
        if (double.IsNaN(_ref)) return (ChannelState.Unknown, _closed ? "sin ruido de fondo: silenciador cerrado o nivel de entrada demasiado bajo (déjelo abierto)" : "midiendo el ruido de fondo");
        if (_active) return (ChannelState.Busy, "portadora en la frecuencia");
        if (!_confirmed) return (ChannelState.Unknown, "esperando oír una primera señal completa que confirme cuál es el ruido de fondo");
        if (_lastBusy is DateTimeOffset b && now - b < TimeSpan.FromMilliseconds(_o.GuardMs)) return (ChannelState.Busy, "canal recién liberado");
        return (ChannelState.Clear, "sin portadora");
    }
}
