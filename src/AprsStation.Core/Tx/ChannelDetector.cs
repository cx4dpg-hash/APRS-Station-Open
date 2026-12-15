namespace AprsStation.Core.Tx;

public sealed record ChannelDetectorOptions
{
    public int SampleRate { get; init; } = 48000;
    /// <summary>Calibracion inicial: segundos de audio NO nulo (no «ceros exactos») con los que se estima el piso de ruido antes de poder declarar Libre.
    /// Mientras dura, el estado es Desconocido y no se cuentan transiciones AFSK.</summary>
    public double WarmupSeconds { get; init; } = 5;
    /// <summary>Percentil de los niveles de la ventana de calibracion que se toma como piso inicial. El seguidor de piso en regimen (baja rapido, sube muy
    /// despacio) converge al envolvente inferior del ruido; medido en vivo, su piso quedo en ≈ p4 de los niveles (−26,0 dB frente a p1 −27,1 / p10 −24,1 dBFS).
    /// Se usa p10: robusto frente a que un paquete ocupe parte de la ventana y siempre del lado conservador (piso bajo).</summary>
    public double CalibrationPercentile { get; init; } = 0.10;
    /// <summary>Si no llega audio nuevo en este tiempo, el estado pasa a Desconocido (informacion desactualizada).</summary>
    public double MaxAgeSeconds { get; init; } = 1.5;
    /// <summary>Tras perder el enganche AFSK se mantiene Ocupado este tiempo (huecos entre paquetes y cola de la trama).</summary>
    public double HangoverSeconds { get; init; } = 0.4;
    /// <summary>Puntuacion (transiciones buenas − malas en los ultimos 32 simbolos) para declarar enganche / para soltarlo.
    /// 9 es el primer valor por encima del maximo medido en 140 s de ruido blanco fuerte (puerta abierta: media −3, maximo 8; con 6 hubo un enganche falso
    /// cada ≈13 s); los paquetes reales de las grabaciones llegan a 9-19 en cuanto empiezan los datos.</summary>
    public int OnScore { get; init; } = 9;
    public int OffScore { get; init; } = 2;
    /// <summary>Una transicion es «buena» si cae a menos de esta fraccion de simbolo del limite esperado por el PLL.</summary>
    public double GoodWidth { get; init; } = 0.125;
    /// <summary>Actividad sin enganche AFSK: nivel por encima del piso + este margen (dB) → Desconocido (no se sabe que es).</summary>
    public double ActivityMarginDb { get; init; } = 12;
    /// <summary>Las transiciones solo se cuentan si el nivel supera el piso en este margen (dB). Con audio casi digital (ruido de cuantizacion de ±1 LSB)
    /// el AGC amplifica ese ruido y puede dar un enganche falso (observado en una grabacion real); el piso aprendido evita contar «señal» donde no la hay.</summary>
    public double AboveFloorGateDb { get; init; } = 3;
    /// <summary>Audio exactamente a cero durante este tiempo = entrada muerta, no «canal libre».</summary>
    public double DeadZeroSeconds { get; init; } = 2;
}

/// <summary>Detector de canal ocupado para CSMA que procesa UNA COPIA del audio de recepcion (<see cref="Feed"/>). No guarda audio: solo estado de filtros.
/// <list type="bullet">
/// <item><b>Ocupado</b>: enganche AFSK 1200 Bd con el criterio de la deteccion de portadora de datos (DCD) de Dire Wolf — un PLL a 1200 Bd cuenta
/// transiciones del demodulador mark/space que caen en el limite de simbolo («buenas») frente a las que caen fuera («malas»); el ruido, la voz o un tono
/// continuo no producen transiciones coherentes con el reloj de simbolo.</item>
/// <item><b>Desconocido</b>: sin audio reciente (desactualizado), aprendizaje inicial, entrada muerta (ceros), formato inesperado, o actividad de nivel que no
/// es AFSK (puede ser voz, interferencia o ruido que sube: no se sabe).</item>
/// <item><b>Libre</b>: audio fresco, piso de ruido aprendido, sin enganche ni actividad. El ruido de fondo CONSTANTE se absorbe en el piso (sube lento, baja
/// rapido) y no se interpreta como ocupado.</item>
/// </list>
/// Limitaciones: ve el audio demodulado del receptor, no la portadora; con silenciador cerrado no ve señales en la frecuencia, y una portadora continua
/// sin modulacion pasa inadvertida. Detectar actividad AFSK NO equivale a confirmar canal libre: esa confirmacion (COS/COR) es una capacidad aparte
/// (<see cref="IFreeChannelConfirmation"/>) que hoy no existe. Este detector no es un <see cref="IChannelMonitor"/>: se usa a traves de <see cref="CsmaChannelMonitor"/>.</summary>
public sealed class ChannelActivityDetector : IAfskActivitySource
{
    private const int N = 40;                       // muestras por simbolo a 48 kHz y 1200 Bd
    private const int SpacePeriod = 240;            // 2200 Hz a 48 kHz se repite cada 240 muestras
    private const int Block = 480;                  // 10 ms

    private readonly ChannelDetectorOptions _o; private readonly IClock _clock; private readonly object _lk = new();
    private static readonly double[] MarkCos = new double[N], MarkSin = new double[N], SpCos = new double[SpacePeriod], SpSin = new double[SpacePeriod];

    static ChannelActivityDetector()
    {
        for (int i = 0; i < N; i++) { MarkCos[i] = Math.Cos(2 * Math.PI * 1200 * i / 48000.0); MarkSin[i] = Math.Sin(2 * Math.PI * 1200 * i / 48000.0); }
        for (int i = 0; i < SpacePeriod; i++) { SpCos[i] = Math.Cos(2 * Math.PI * 2200 * i / 48000.0); SpSin[i] = Math.Sin(2 * Math.PI * 2200 * i / 48000.0); }
    }

    // correlacionadores deslizantes de un simbolo
    private readonly double[] _mi = new double[N], _mq = new double[N], _si = new double[N], _sq = new double[N];
    private double _smi, _smq, _ssi, _ssq; private int _pos, _sidx; private long _n;
    private double _pkM, _pkS;                       // AGC de picos (como Dire Wolf): normaliza cada tono con su propio pico
    private bool _bit, _prevBit; private double _p = -0.5; private uint _good, _bad; private bool _gFlag, _bFlag;
    private int _score; private bool _locked; private double _busyUntil;
    // nivel y piso
    private bool _gate; private double _sumSq; private int _blkN, _blkZeros; private double _levelDb = -120, _floorDb = -120; private bool _activity, _calibrated;
    private readonly List<double> _cal = new();
    private long _zeroRun; private bool _dead, _badFormat; private DateTimeOffset? _lastFeed;

    public ChannelActivityDetector(IClock? clock = null, ChannelDetectorOptions? options = null) { _clock = clock ?? new SystemClock(); _o = options ?? new ChannelDetectorOptions(); }

    private DateTimeOffset? _unreliableUntil; private string _unreliableReason = "";

    /// <summary>Lo unico que este detector puede afirmar: si ve (o no) actividad AFSK. NO confirma que el canal este libre (eso exige COS/COR); ver <see cref="CsmaChannelMonitor"/>.</summary>
    public AfskActivity Activity => State switch { ChannelState.Busy => AfskActivity.Detected, ChannelState.Clear => AfskActivity.NotDetected, _ => AfskActivity.Unavailable };

    /// <summary>Discontinuidad en el audio (perdida de datos, ritmo anomalo): olvida el enganche AFSK y declara Desconocido durante <paramref name="holdOff"/>.</summary>
    public void NotifyGap(string reason, TimeSpan holdOff)
    {
        lock (_lk)
        {
            _unreliableUntil = _clock.UtcNow + holdOff; _unreliableReason = reason;
            _locked = false; _good = _bad = 0; _score = 0; _gFlag = _bFlag = false; _busyUntil = 0; _p = -0.5;
            Array.Clear(_mi); Array.Clear(_mq); Array.Clear(_si); Array.Clear(_sq); _smi = _smq = _ssi = _ssq = 0;
        }
    }

    public int Score { get { lock (_lk) return _score; } }
    public double LevelDb { get { lock (_lk) return _levelDb; } }
    public double FloorDb { get { lock (_lk) return _floorDb; } }
    public bool Locked { get { lock (_lk) return _locked; } }
    public double Seconds { get { lock (_lk) return _n / (double)_o.SampleRate; } }

    public ChannelState State
    {
        get
        {
            lock (_lk)
            {
                if (_unreliableUntil is DateTimeOffset u && _clock.UtcNow < u) return ChannelState.Unknown;
                if (_badFormat || _lastFeed is null || _clock.UtcNow - _lastFeed > TimeSpan.FromSeconds(_o.MaxAgeSeconds)) return ChannelState.Unknown;
                if (!_calibrated || _dead) return ChannelState.Unknown;
                if (_locked || _n / (double)_o.SampleRate < _busyUntil) return ChannelState.Busy;
                return _activity ? ChannelState.Unknown : ChannelState.Clear;
            }
        }
    }

    /// <summary>Motivo legible del estado actual (para la interfaz y los registros).</summary>
    public string Reason
    {
        get
        {
            lock (_lk)
            {
                if (_unreliableUntil is DateTimeOffset u && _clock.UtcNow < u) return "audio con pérdidas o ritmo anómalo: " + _unreliableReason;
                if (_badFormat) return "formato de audio inesperado";
                if (_lastFeed is null) return "sin audio de recepción";
                if (_clock.UtcNow - _lastFeed > TimeSpan.FromSeconds(_o.MaxAgeSeconds)) return "audio de recepción desactualizado";
                if (!_calibrated) return "aprendiendo el nivel de ruido";
                if (_dead) return "entrada sin señal (ceros)";
                if (_locked || _n / (double)_o.SampleRate < _busyUntil) return "señal AFSK de datos detectada";
                return _activity ? "actividad que no es AFSK (voz, interferencia o ruido que sube)" : "sin actividad";
            }
        }
    }

    /// <summary>Procesa un trozo de la copia del audio RX (mono, 16 bit). No retiene las muestras.</summary>
    public void Feed(ReadOnlySpan<short> samples, int sampleRate)
    {
        lock (_lk)
        {
            _lastFeed = _clock.UtcNow;
            if (sampleRate != _o.SampleRate || sampleRate != 48000) { _badFormat = true; return; }
            _badFormat = false;
            foreach (var s in samples) Step(s / 32768.0, s);
        }
    }

    private void Step(double x, short raw)
    {
        // entrada muerta
        if (raw == 0) { if (++_zeroRun >= _o.DeadZeroSeconds * _o.SampleRate) _dead = true; } else { _zeroRun = 0; _dead = false; }

        // correlacion mark/space sobre un simbolo
        double mi = x * MarkCos[_pos], mq = x * MarkSin[_pos], si = x * SpCos[_sidx], sq = x * SpSin[_sidx];
        _smi += mi - _mi[_pos]; _smq += mq - _mq[_pos]; _ssi += si - _si[_pos]; _ssq += sq - _sq[_pos];
        _mi[_pos] = mi; _mq[_pos] = mq; _si[_pos] = si; _sq[_pos] = sq;
        if (++_pos == N) _pos = 0; if (++_sidx == SpacePeriod) _sidx = 0; _n++;
        double M = Math.Sqrt(_smi * _smi + _smq * _smq) / N, S = Math.Sqrt(_ssi * _ssi + _ssq * _ssq) / N;

        // AGC de picos y decision
        _pkM = Math.Max(M, _pkM * 0.99991); _pkS = Math.Max(S, _pkS * 0.99991);
        double d = (_pkM > 1e-7 ? M / _pkM : 0) - (_pkS > 1e-7 ? S / _pkS : 0);
        _prevBit = _bit; _bit = d > 0;

        // PLL de simbolo (1200 Bd): el limite de simbolo esta en p = ±0.5
        if (_bit != _prevBit && _gate)
        {
            double dist = _p >= 0 ? 0.5 - _p : _p + 0.5;
            if (dist < _o.GoodWidth) _gFlag = true; else _bFlag = true;
            double g = _locked ? 0.5 : 0.7;
            _p = _p >= 0 ? _p + g * dist : _p - g * dist;
        }
        _p += 1200.0 / 48000.0;
        if (_p >= 0.5)
        {
            _p -= 1.0;
            _good = (_good << 1) | (_gFlag ? 1u : 0u); _bad = (_bad << 1) | (_bFlag ? 1u : 0u); _gFlag = _bFlag = false;
            _score = System.Numerics.BitOperations.PopCount(_good) - System.Numerics.BitOperations.PopCount(_bad);
            if (!_locked && _score >= _o.OnScore) _locked = true;
            else if (_locked && _score <= _o.OffScore) { _locked = false; }
            if (_locked) _busyUntil = _n / (double)_o.SampleRate + _o.HangoverSeconds;
        }

        // nivel por bloques de 10 ms y piso de ruido (baja rapido, sube muy despacio y nunca mientras hay enganche)
        _sumSq += x * x; if (raw == 0) _blkZeros++;
        if (++_blkN == Block)
        {
            _levelDb = 10 * Math.Log10(_sumSq / Block + 1e-12); bool silent = _blkZeros == Block; _sumSq = 0; _blkN = 0; _blkZeros = 0;
            if (!_calibrated)
            {
                // Calibracion: el piso NO es el primer bloque (un arranque desde silencio digital lo dejaba ≈100 dB demasiado bajo y el detector tardaba
                // ≈2 min en estabilizarse). Se reunen los niveles de una ventana de audio no nulo y se toma un percentil bajo robusto.
                _gate = false; _activity = false;
                if (!silent) _cal.Add(_levelDb);
                int need = (int)(_o.WarmupSeconds * _o.SampleRate / Block);
                if (_cal.Count >= need)
                {
                    _cal.Sort(); _floorDb = _cal[Math.Min(_cal.Count - 1, (int)(_cal.Count * _o.CalibrationPercentile))];
                    _calibrated = true; _cal.Clear(); _cal.Capacity = 0;
                }
                return;
            }
            if (_levelDb <= _floorDb) _floorDb += (_levelDb - _floorDb) * 0.2;
            else if (!_locked) _floorDb += (_levelDb - _floorDb) * 0.0002;
            _gate = _levelDb > _floorDb + _o.AboveFloorGateDb;
            _activity = _activity ? _levelDb > _floorDb + _o.ActivityMarginDb / 2 : _levelDb > _floorDb + _o.ActivityMarginDb;
        }
    }
}
