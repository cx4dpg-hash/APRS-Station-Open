using AprsStation.Core.Storage;
using AprsStation.Core.AprsIs;
using AprsStation.Core.Messaging;
using AprsStation.Core.Model;
using AprsStation.Core.Tx;

namespace AprsStation.Core.Engine;

public enum HostState { Stopped, Starting, Running, Stopping }

public enum HostEventKind { Lifecycle, Tx, Beacon, Message, AprsIs, RfPacket, IsPacket, Gate, Error, Digipeat, Position, Kiss, GateTrace, TxActivity, IsTx, Psk }

/// <summary>Evento distribuido por el motor. <see cref="Data"/> lleva el objeto original del modulo (BeaconEvent, MessageView, AprsIsState, RfPacket, AprsIsPacket…) sin modificar.</summary>
public sealed record HostEvent(long Seq, DateTimeOffset At, HostEventKind Kind, string Text, object? Data = null);

public sealed record TxStateChange(TxState From, TxState To, string Reason);

/// <summary>Observador de TODO paquete recibido (RF y APRS-IS), sin pasar por la cola de eventos del anfitrion (que puede perder). Debe ser no bloqueante y no lanzar: el anfitrion ignora sus errores. Lo usa el almacenamiento.</summary>
public interface IRxTap { void Rf(RfPacket p); void Is(AprsIsPacket p); }

/// <summary>Paquete recibido por RF (lo entregara el adaptador de Dire Wolf). Conserva el texto TNC2 original, el origen y la ruta COMPLETA con las marcas «*» de los digipetidores
/// que lo repitieron: nada se normaliza ni se pierde, de modo que el futuro modulo RF→IS pueda decidir y construir el paquete de tercero con la informacion completa.</summary>
/// <summary>Datos que acompañan a una recepcion y que la fuente SI proporciono (null si no): canal.rebanador de Dire Wolf, hora de su consola (HH:MM:SS, sin fecha), nivel de audio
/// («27(7/5)»), a quien se oyo («Digipeater WIDE1 (probably W0DIG-2)») y la correccion de bits aplicada («SINGLE»…: la trama pudo repararse y no es de fiar sin verificar).</summary>
public sealed record RfMeta(string? Channel, string? SourceTime, string? AudioLevel, string? Heard, string? FixBits, string? ConsoleLine = null);

public sealed record RfPacket(string Raw, string Source, string Destination, IReadOnlyList<string> Path, string Info, DateTimeOffset At, string Origin)
{
    /// <summary>Metadatos de la fuente; null cuando el paquete no viene de un adaptador que los conozca.</summary>
    public RfMeta? Meta { get; init; }
    /// <summary>Trama AX.25 decodificada de los BYTES EXACTOS (volcado hexadecimal <c>-d p</c> de Dire Wolf, verificado contra la linea impresa); null si solo se dispone de la linea de consola. Cuando existe,
    /// <see cref="Raw"/> e <see cref="Info"/> se derivan de esos bytes (informacion en Latin-1, sin escapes) y es lo unico que admite el reenvio RF→IS.</summary>
    public Ax25Frame? Exact { get; init; }
    /// <summary>Paquete a partir de una trama AX.25 ya analizada (conserva los bytes exactos en <see cref="Exact"/>): lo usan las fuentes que reciben tramas binarias (TNC KISS).</summary>
    public static RfPacket FromAx25(Ax25Frame ax, DateTimeOffset at, string origin, RfMeta? meta = null)
    {
        var path = ax.Digis.Count == 0 ? new List<string>() : ax.PathText().Split(',').ToList();
        var raw = ax.Source + ">" + ax.Destination + (path.Count > 0 ? "," + string.Join(",", path) : "") + ":" + ax.InfoLatin1();
        return new RfPacket(raw, ax.Source, ax.Destination, path, ax.InfoLatin1(), at, origin) { Meta = meta, Exact = ax };
    }

    /// <summary>true si ningun digipetidor lo repitio (se oyo directamente a su origen).</summary>
    public bool Direct => !Path.Any(h => h.EndsWith('*'));
    /// <summary>Ultimo digipetidor con marca «*» (el que lo repitio hacia nosotros), o null si es directo.</summary>
    public string? HeardVia => Path.LastOrDefault(h => h.EndsWith('*'))?.TrimEnd('*');

    public static RfPacket? TryParse(string? raw, DateTimeOffset at, string origin = "RF")
    {
        if (string.IsNullOrEmpty(raw)) return null;
        int gt = raw.IndexOf('>'), colon = raw.IndexOf(':');
        if (gt <= 0 || colon < gt || colon == raw.Length - 1) return null;
        var path = raw.Substring(gt + 1, colon - gt - 1).Split(',');
        if (path[0].Length == 0) return null;
        return new RfPacket(raw, raw.Substring(0, gt), path[0], path.Skip(1).ToList(), raw.Substring(colon + 1), at, origin);
    }
}

public enum RfToIsOutcome { NotImplemented, Dropped, Forwarded }

/// <summary>Punto de enganche del FUTURO reenvio RF→IS (iGate). Recibe el paquete completo y decide; NO recibe ninguna salida de APRS-IS: cuando exista necesitara su propio canal de envio de
/// paquetes de TERCEROS con validaciones especificas (origen ajeno, ruta con «qAR», sin bucles, sin paquetes que ya vengan de Internet), distinto de las salidas de balizas y mensajes propios.</summary>
public interface IRfToIsGate { RfToIsOutcome Offer(RfPacket packet); }

public sealed class DisabledRfToIsGate : IRfToIsGate { public RfToIsOutcome Offer(RfPacket packet) => RfToIsOutcome.NotImplemented; }

/// <summary>Todo lo que el motor necesita del exterior. En esta etapa son simulaciones; despues seran el audio WinMM, el PTT serie y el detector reales.</summary>
public sealed record EngineParts(IAfskModulator Modulator, IAudioSink Audio, IPttLine Ptt, IChannelMonitor Monitor)
{
    public IClock Clock { get; init; } = new SystemClock();
    /// <summary>Por defecto SIN credenciales (vacio): sin passcode no hay autenticacion APRS-IS pero la recepcion local sigue. El motor de desarrollo usa <see cref="ForDevelopment"/> (DPAPI).</summary>
    public ISecretProvider Secrets { get; init; } = new InMemorySecretProvider();

    /// <summary>Piezas del motor de desarrollo: credenciales en <see cref="DpapiSecretStore"/> bajo la carpeta de DATOS DEL PROYECTO 1.0 (<see cref="AppPaths"/> ya rechaza la carpeta de produccion). No migra nada solo.</summary>
    public static EngineParts ForDevelopment(AppPaths paths, IAfskModulator modulator, IAudioSink audio, IPttLine ptt, IChannelMonitor monitor)
        => new(modulator, audio, ptt, monitor) { Secrets = DpapiProtector.IsAvailable ? new DpapiSecretStore(paths) : new InMemorySecretProvider() };
    /// <summary>null = TCP real (solo a servidores permitidos por <see cref="AprsIsOptions.AllowRemoteHosts"/>).</summary>
    public IAprsIsConnector? Connector { get; init; }
    /// <summary>Reloj del cliente de APRS-IS (tiempos de espera reales de red). null = reloj del sistema, aunque <see cref="Clock"/> sea simulado.</summary>
    public IClock? AprsIsClock { get; init; }
    public AprsIsOptions? AprsIsOptions { get; init; }
    /// <summary>Indicativo de inicio de sesion en APRS-IS si debe ser distinto del de la estacion.</summary>
    public string? AprsIsLoginCallsign { get; init; }
    public BeaconSchedulerOptions? BeaconOptions { get; init; }
    /// <summary>Memoria persistente de la ultima publicacion de cada baliza (para respetar el intervalo entre reinicios). null = sin memoria.</summary>
    public IBeaconHistory? BeaconHistory { get; init; }
    /// <summary>Mensajes entrantes guardados (SQLite) que se reponen al iniciar para no duplicar un reintento del remitente tras reiniciar. Solo lectura.</summary>
    public Func<IReadOnlyList<RestoredMessage>>? RestoredMessages { get; init; }
    public MessagingOptions? MessagingOptions { get; init; }
    public CsmaParams? Csma { get; init; }
    /// <summary>Seguidor de la actividad APRS (politica de silencio comun a TODA la transmision). El motor lo alimenta con los paquetes decodificados; el DCD de Dire Wolf lo alimenta el adaptador de su consola.</summary>
    public AprsActivityTracker? Activity { get; init; }
    public Func<int>? Rand { get; init; }
    /// <summary>Fabrica de puertos GPS. null (el valor por defecto) = NUNCA se abre un puerto GPS; la aplicacion real inyecta <see cref="Position.Win32GpsPortFactory"/>.</summary>
    public Position.IGpsPortFactory? GpsPorts { get; init; }
    public Position.NmeaGpsOptions? GpsOptions { get; init; }
    /// <summary>Fabrica de enlaces KISS (TNC externo). null (por defecto) = NUNCA se abre un puerto ni conexion KISS.</summary>
    public Kiss.IKissLinkFactory? KissLinks { get; init; }
    public Kiss.KissTncOptions? KissOptions { get; init; }
    public IRfToIsGate RfToIsGate { get; init; } = new DisabledRfToIsGate();
    /// <summary>Paquetes que una estacion emitio desde una hora dada (solo lectura): de ellos sale el locator que PSK Reporter lleva de ella. null = solo el de la trama oida directamente.</summary>
    public Func<string, DateTimeOffset, IReadOnlyList<Reporting.PskOwnPacket>>? PskOwnPackets { get; init; }
    /// <summary>Archivo donde PSK Reporter conserva sus limites entre reinicios. null (por defecto) = este motor no informa.</summary>
    public string? PskStatePath { get; init; }
    /// <summary>Servicio real de PSK Reporter; las pruebas lo apuntan a la propia maquina.</summary>
    public Reporting.PskService PskService { get; init; } = Reporting.PskService.Production;
    /// <summary>false cuando lo que se decodifica no es radio en vivo (un archivo de audio): entonces jamas se informa al servicio.</summary>
    public bool PskLiveInput { get; init; } = true;
    /// <summary>Solo pruebas: sustituye el desfase aleatorio de PSK Reporter.</summary>
    public Func<int, int>? PskRandom { get; init; }
    /// <summary>Periodo del reloj lento (balizas y mensajes). El reloj de TX (20 ms) lo da TxPump.</summary>
    public TimeSpan SlowTick { get; init; } = TimeSpan.FromSeconds(1);
}

public sealed record StartResult(bool Ok, string Message, IReadOnlyList<string> Problems);

public sealed record HostStatus(HostState State, string? ProfileId, TxStatus? Tx, AprsIsStatus? AprsIs, IReadOnlyList<BeaconStatus> Beacons, int OutstandingMessages,
                                long RfPackets, long RfNotForwarded, long IsPackets, long EventsLost, DateTimeOffset? StartedAt, GateCounters? Gate = null);
