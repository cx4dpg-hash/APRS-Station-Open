using System.Text.Json.Serialization;

namespace AprsStation.Core.Model;

// Modelo de configuracion PERSISTENTE (un archivo JSON por perfil). No contiene secretos: el passcode de APRS-IS
// se guarda aparte y aqui solo se referencia por nombre (AprsIsSettings.SecretRef). Los archivos de Dire Wolf
// se GENERAN a partir de este modelo (ver Generation/), nunca se editan a mano.

public enum StationRole { Monitor, RxOnlyIgate, Igate, Digipeater, Tracker, BidirectionalStation }

public enum AudioApi { None, WinMM, Wasapi, Asio, Udp, Stdin }

public enum LocationMode { None, Fixed, Gps }

public enum BeaconKind { Position, Status, Object }

public enum BeaconDestination { Rf, AprsIs, Both }

public enum PttMethod { None, Vox, SerialRts, SerialDtr, Cm108, Hamlib }

public enum TncTransport { Tcp, Serial }

public sealed class Profile
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    /// <summary>Identificador estable; es el nombre del archivo. Minusculas, digitos y guiones.</summary>
    public string Id { get; set; } = "default";
    public string Name { get; set; } = "Perfil nuevo";
    public string Notes { get; set; } = "";
    public StationRole Role { get; set; } = StationRole.Monitor;
    public StationInfo Station { get; set; } = new();
    public RadioSettings Radio { get; set; } = new();
    public RxSettings Rx { get; set; } = new();
    public TxSettings Tx { get; set; } = new();
    public AudioSettings Audio { get; set; } = new();
    public PttSettings Ptt { get; set; } = new();
    public AprsIsSettings AprsIs { get; set; } = new();
    public NetworkPorts Ports { get; set; } = new();
    public GpsSettings Gps { get; set; } = new();
    public ExternalTncSettings ExternalTnc { get; set; } = new();
    /// <summary>Informes a PSK Reporter. null (de origen) = desactivado. Una version anterior rechaza campos desconocidos: al guardar, esta opcion va a un complemento aparte y nunca al archivo del perfil (<c>Storage/ProfileCompat</c>).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public PskReporterSettings? PskReporter { get; set; }
}

/// <summary>Informes a PSK Reporter de lo oido por radio. Independiente de los permisos de transmision. Con <see cref="Service"/> se informa al servicio real; sin el, solo hay prueba local (127.0.0.1, marcada como prueba),
/// que es lo que guardaban las versiones anteriores: por eso una opcion activada con ellas NO empieza a publicar sola.</summary>
public sealed class PskReporterSettings
{
    public const int DefaultLocalPort = 14739;
    public bool Enabled { get; set; }
    /// <summary>Informar al servicio real (report.pskreporter.info).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Service { get; set; }
    /// <summary>Puerto UDP de la propia maquina que recibe la prueba. null = <see cref="DefaultLocalPort"/>. La pantalla no lo edita.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? LocalTestPort { get; set; }
    public int EffectiveLocalPort() => LocalTestPort ?? DefaultLocalPort;
}

public sealed class StationInfo
{
    public string Callsign { get; set; } = "";
    public int Ssid { get; set; }
    public SymbolInfo Symbol { get; set; } = new();
    public string Comment { get; set; } = "";
    public LocationInfo Location { get; set; } = new();
    public List<Beacon> Beacons { get; set; } = new();

    [JsonIgnore]
    public string FullCallsign => Ssid == 0 ? Callsign : Callsign + "-" + Ssid;
}

public sealed class SymbolInfo
{
    /// <summary>"/" tabla primaria, "\" alternativa, o una letra/digito = superposicion (overlay) sobre la alternativa.</summary>
    public string Table { get; set; } = "/";
    /// <summary>Un caracter ASCII imprimible (33-126).</summary>
    public string Code { get; set; } = "-";
}

public sealed class LocationInfo
{
    public LocationMode Mode { get; set; } = LocationMode.None;
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public double? AltitudeMeters { get; set; }
    /// <summary>Ambiguedad APRS 0-4 (cifras ocultas de la posicion publicada).</summary>
    public int Ambiguity { get; set; }
}

public sealed class Beacon
{
    public string Id { get; set; } = "pos1";
    public bool Enabled { get; set; }
    public BeaconKind Kind { get; set; } = BeaconKind.Position;
    public BeaconDestination SendTo { get; set; } = BeaconDestination.Rf;
    public int DelaySeconds { get; set; } = 30;
    public int IntervalSeconds { get; set; } = 1800;
    /// <summary>Ruta de digipetidores, p. ej. "WIDE1-1" (vacio = directo).</summary>
    public string Via { get; set; } = "WIDE1-1";
    public string Comment { get; set; } = "";
    /// <summary>Simbolo propio de esta baliza (null = el de la estacion). No aplica a las de estado.</summary>
    public SymbolInfo? Symbol { get; set; }
    /// <summary>Solo balizas de objeto: nombre del objeto (1-9 caracteres A-Z, a-z, 0-9, espacio o guion).</summary>
    public string ObjectName { get; set; } = "";
    /// <summary>Solo balizas de objeto: posicion del objeto (modo Fixed). La de la estacion no se usa.</summary>
    public LocationInfo? ObjectLocation { get; set; }
    /// <summary>Solo balizas de objeto: true = «objeto eliminado» (marca «_»).</summary>
    public bool ObjectKilled { get; set; }
}

/// <summary>Datos INFORMATIVOS del transceptor: no se conecta al equipo ni se presume compatibilidad.</summary>
public sealed class RadioSettings
{
    /// <summary>Nombre o modelo, texto libre.</summary>
    public string Name { get; set; } = "";
    /// <summary>Frecuencia de operacion en MHz (0 = sin indicar).</summary>
    public double FrequencyMhz { get; set; }
}

public sealed class RxSettings
{
    public bool Enabled { get; set; } = true;
    public int ModemBaud { get; set; } = 1200;
    /// <summary>FIX_BITS de Dire Wolf (0 = no corregir). Valor inicial 0 por decision del usuario.</summary>
    public int FixBits { get; set; }
}

public sealed class TxSettings
{
    /// <summary>La transmision esta DESACTIVADA por defecto y exige las comprobaciones de ProfileValidator.</summary>
    public bool Enabled { get; set; }
    public bool LicenseAcknowledged { get; set; }
    public DateTime? LicenseAcknowledgedUtc { get; set; }
    public int TxDelayMs { get; set; } = 300;
    public int TxTailMs { get; set; } = 100;
    /// <summary>Nivel del audio AFSK de salida (porcentaje de la amplitud maxima que pide el modulador). Lo fija el operador segun la interfaz; 50 por defecto.</summary>
    public int AudioLevelPercent { get; set; } = 50;
    /// <summary>Segundos CONTINUOS de silencio APRS que se exigen tras el fin de la actividad (DCD de Dire Wolf) antes de transmitir. Politica comun a TX manual, automatico e iGate APRS-IS → RF. 5 por defecto.</summary>
    public int QuietSeconds { get; set; } = 5;
    public TxSafety Safety { get; set; } = new();
    public DigipeaterSettings Digipeater { get; set; } = new();
    public IgateToRfSettings IgateToRf { get; set; } = new();
}

public sealed class TxSafety
{
    /// <summary>Tope de duracion de UNA transmision (perro guardian de PTT).</summary>
    public int MaxTransmitSeconds { get; set; } = 10;
    public int MinSecondsBetweenTransmissions { get; set; } = 30;
    public int MaxTransmissionsPerHour { get; set; } = 30;
}

/// <summary>Modalidad del digipeater: relleno (solo WIDE1-1) o regional (WIDEn-N dentro de las rutas admitidas).</summary>
public enum DigipeaterMode { FillIn, Regional }

/// <summary>Ajustes del digipeater. Los campos anadidos despues de la RC13 son anulables y no se escriben mientras valen su valor por omision: una version anterior sigue leyendo el perfil (rechaza campos desconocidos).
/// Los valores efectivos se leen SIEMPRE con los metodos «Effective…».</summary>
public sealed class DigipeaterSettings
{
    public const int DefaultPerMinute = 6, DefaultPerHour = 60, DefaultExpirySeconds = 5, DefaultMaxHops = 3;
    public static readonly string[] DefaultRegionalAliases = { "WIDE1-1", "WIDE2-2" };

    public bool Enabled { get; set; }
    /// <summary>Rutas admitidas en la modalidad regional, p. ej. "WIDE1-1" y "WIDE2-2" (en relleno solo rige WIDE1-1).</summary>
    public List<string> Aliases { get; set; } = new();
    /// <summary>Retransmisiones por minuto como maximo (el controlador de TX tambien las impone).</summary>
    public int MaxPerMinute { get; set; } = DefaultPerMinute;
    /// <summary>null = se deduce de las rutas (perfiles anteriores): solo WIDE1-1 o ninguna es relleno.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public DigipeaterMode? Mode { get; set; }
    /// <summary>Indicativos de origen que nunca se retransmiten: «QX1HH» excluye todos sus SSID; «QX1HH-2», solo ese.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public List<string>? Excluded { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public int? MaxPerHour { get; set; }
    /// <summary>Segundos desde la recepcion tras los que una retransmision pendiente se descarta.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public int? ExpirySeconds { get; set; }
    /// <summary>Saltos pendientes que como maximo puede pedir una ruta completa (WIDE1-1,WIDE2-2 pide 3).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public int? MaxHops { get; set; }

    public DigipeaterSettings Copy() => new() { Enabled = Enabled, Aliases = Aliases?.ToList() ?? new(), MaxPerMinute = MaxPerMinute, Mode = Mode, Excluded = Excluded?.ToList(), MaxPerHour = MaxPerHour, ExpirySeconds = ExpirySeconds, MaxHops = MaxHops };
    public DigipeaterMode EffectiveMode() => Mode ?? ((Aliases ?? new()).All(a => string.Equals(a, "WIDE1-1", StringComparison.OrdinalIgnoreCase)) ? DigipeaterMode.FillIn : DigipeaterMode.Regional);
    public IReadOnlyList<string> EffectiveAliases() => EffectiveMode() == DigipeaterMode.FillIn ? new[] { "WIDE1-1" } : Aliases is { Count: > 0 } a ? a.ToList() : DefaultRegionalAliases;
    public IReadOnlyList<string> EffectiveExcluded() => Excluded?.ToList() ?? new List<string>();
    public int EffectivePerHour() => MaxPerHour ?? DefaultPerHour;
    public int EffectiveExpirySeconds() => ExpirySeconds ?? DefaultExpirySeconds;
    public int EffectiveMaxHops() => MaxHops ?? DefaultMaxHops;
}

public sealed class IgateToRfSettings
{
    public bool Enabled { get; set; }
    public int MaxPerMinute { get; set; } = 2;
}

public sealed class AudioSettings
{
    public AudioEndpoint Input { get; set; } = new();
    public AudioEndpoint Output { get; set; } = new();
    /// <summary>Resultado de «Detectar canales ASIO» por driver, para no inicializar el driver en cada apertura.</summary>
    public List<AsioDriverSnapshot> AsioDrivers { get; set; } = new();
}

/// <summary>Canales y capacidades de un driver ASIO detectados en un momento dado (puede quedar obsoleto si cambia el equipo).</summary>
public sealed class AsioDriverSnapshot
{
    public string DriverId { get; set; } = "";
    public string DriverName { get; set; } = "";
    public int Inputs { get; set; }
    public int Outputs { get; set; }
    public List<string> InputNames { get; set; } = new();
    public List<string> OutputNames { get; set; } = new();
    public double SampleRate { get; set; }
    public int BufferSize { get; set; }
    public int BufferMin { get; set; }
    public int BufferMax { get; set; }
    public int BufferGranularity { get; set; }
    public int LatencyInSamples { get; set; }
    public int LatencyOutSamples { get; set; }
    public List<double> SupportedRates { get; set; } = new();
    public string InputSampleType { get; set; } = "";
    public string OutputSampleType { get; set; } = "";
    public DateTime DetectedAtUtc { get; set; }
}

/// <summary>Un extremo de audio (entrada o salida). Los dispositivos se identifican por API + id/nombre, no por posicion.</summary>
public sealed class AudioEndpoint
{
    public AudioApi Api { get; set; } = AudioApi.None;
    /// <summary>ID estable del dispositivo en su API (WASAPI endpoint id, nombre de driver ASIO...).</summary>
    public string DeviceId { get; set; } = "";
    /// <summary>Nombre visible. Para WinMM es lo que usa Dire Wolf (subcadena del nombre WinMM, max. 31 caracteres).</summary>
    public string DeviceName { get; set; } = "";
    /// <summary>Canales del dispositivo usados (indices desde 0). Un modem APRS usa uno.</summary>
    public List<int> Channels { get; set; } = new();
    public int SampleRate { get; set; } = 48000;
    /// <summary>Tamaño de buffer en muestras (0 = el del driver).</summary>
    public int BufferSize { get; set; }
}

public sealed class PttSettings
{
    public PttMethod Method { get; set; } = PttMethod.None;
    /// <summary>Puerto serie ("COM3") para SerialRts / SerialDtr.</summary>
    public string SerialPort { get; set; } = "";
    public bool Invert { get; set; }
    /// <summary>Dispositivo HID CM108/CM119 (vacio = deteccion automatica).</summary>
    public string HidDevice { get; set; } = "";
}

public sealed class AprsIsSettings
{
    public bool Enabled { get; set; }
    public string Host { get; set; } = "rotate.aprs2.net";
    public int Port { get; set; } = 14580;
    /// <summary>Nombre del secreto (passcode) en el almacen de secretos. NUNCA el passcode.</summary>
    public string SecretRef { get; set; } = "";
    public string Filter { get; set; } = "";
    /// <summary>Recibir de vuelta los paquetes con el indicativo PROPIO que otros iGates suben a APRS-IS (filtro <c>b/INDICATIVO</c>), para poder correlacionar nuestras transmisiones con su recepcion externa. Se SUMA al filtro de mensajes
    /// (y a sus actualizaciones dinamicas); con un filtro explicito en <see cref="Filter"/> no hace nada (ahi manda el operador). Desactivado por defecto; solo cambia lo que se recibe, no lo que se transmite.</summary>
    public bool TrackOwnPackets { get; set; }
}

public sealed class NetworkPorts
{
    /// <summary>Puerto UDP en el que Dire Wolf recibe audio del puente (0 = automatico al arrancar).</summary>
    public int AudioUdp { get; set; }
    public bool KissEnabled { get; set; }
    /// <summary>0 = automatico al arrancar.</summary>
    public int Kiss { get; set; }
}

public sealed class GpsSettings
{
    public bool Enabled { get; set; }
    public string SerialPort { get; set; } = "";
    public int BaudRate { get; set; } = 4800;
}

public sealed class ExternalTncSettings
{
    public bool Enabled { get; set; }
    public TncTransport Transport { get; set; } = TncTransport.Tcp;
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 8001;
    public string SerialPort { get; set; } = "";
    public int BaudRate { get; set; } = 9600;
    /// <summary>Puerto KISS (0-15) de cuyas tramas de datos se reciben; las de otros puertos se ignoran. La recepcion es lo unico soportado: NO hay transmision por KISS.</summary>
    public int KissPort { get; set; }
}
