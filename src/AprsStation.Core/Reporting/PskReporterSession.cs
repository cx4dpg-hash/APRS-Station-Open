using System.Net;
using System.Net.Sockets;
using AprsStation.Core.Engine;
using AprsStation.Core.Safety;

namespace AprsStation.Core.Reporting;

/// <summary>Contadores de lo informado y lo descartado.</summary>
public sealed record PskCounters(int Queued, int Repeated, int Discarded, int Datagrams, int Records, int SendErrors);

/// <summary>El servicio real. <see cref="Resolve"/> y <see cref="Sending"/> (simula un fallo del socket) solo los fijan las pruebas.</summary>
public sealed record PskService(string Host, int Port, Func<string, Task<IPAddress[]>>? Resolve = null, Action? Sending = null)
{
    public static PskService Production { get; } = new("report.pskreporter.info", 4739);
}

/// <summary>Un datagrama entregado al socket: lo necesario para buscarlo despues en el servicio.</summary>
public sealed record PskSent(DateTimeOffset At, int Number, uint Sequence, uint Observation, int SourcePort, IPEndPoint Destination, int Bytes, bool Descriptors, IReadOnlyList<PskSpot> Spots);

/// <summary>Lo que la pantalla muestra. «Enviado» significa entregado al socket UDP: UDP no confirma, asi que no consta recepcion, aceptacion ni publicacion. Sin sesion activa, <see cref="Reason"/> dice por que.
/// <see cref="Service"/> distingue el envio real (nombre y puerto del servicio) de la prueba local (<see cref="LocalTarget"/>).</summary>
public sealed record PskStatus(bool Active, string Reason, PskReceiver? Receiver, IPEndPoint? LocalTarget, PskCounters Counters, int Pending, DateTimeOffset? NextDatagram, DateTimeOffset? LastSent, string? Service = null, string Problem = "")
{
    public static PskStatus Inactive(string reason) => new(false, reason, null, null, new PskCounters(0, 0, 0, 0, 0, 0), 0, null, null);
}

/// <summary>Una sesion de informe: recibe recepciones RF en vivo, aplica reglas y limites y entrega los datagramas por UDP desde un mismo puerto de origen. Dos modos: PRUEBA LOCAL (el destino SOLO puede ser la propia maquina
/// y todo va marcado como prueba) y SERVICIO (sin marca de prueba; el aislamiento de pruebas impide cualquier destino que no sea la propia maquina). Las descripciones de formato van en los tres primeros datagramas y despues una vez por hora. La secuencia de la cabecera es la cantidad de estaciones informadas en los datagramas ANTERIORES de la sesion: empieza en 0, el registro del receptor no cuenta y un envio fallido tambien avanza (el hueco delata la perdida).</summary>
public sealed class PskReporterSession : IDisposable
{
    private readonly PskReceiver _receiver; private readonly PskReporterLimiter _limits; private readonly IPEndPoint _target; private readonly UdpClient _udp;
    private readonly uint _observation = (uint)Random.Shared.NextInt64(1, uint.MaxValue);
    private readonly object _lk = new();
    private readonly PskService? _service; private IPEndPoint? _resolved; private DateTimeOffset _resolvedAt, _retryAt; private Task<IPAddress[]>? _lookup; private string _problem = "";
    private static readonly TimeSpan ResolveEvery = TimeSpan.FromMinutes(10), ResolveRetry = TimeSpan.FromMinutes(1);
    private uint _sequence; private DateTimeOffset _describedAt; private int _queued, _repeated, _discarded, _datagrams, _records, _errors;
    private FileStream? _owner; private bool _redescribe, _disposed; private DateTimeOffset? _sentAt;

    public PskReporterSession(PskReceiver receiver, PskReporterLimiter limits, IPEndPoint loopbackTarget)
    {
        if (!IPAddress.IsLoopback(loopbackTarget.Address)) throw new ArgumentException("etapa 1: solo se admite un receptor en la propia máquina", nameof(loopbackTarget));
        _receiver = receiver; _limits = limits; _target = loopbackTarget;
        Isolation.RequireNetwork(loopbackTarget.Address.ToString(), "PSK Reporter");
        _udp = new UdpClient(new IPEndPoint(loopbackTarget.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Loopback : IPAddress.Loopback, 0));
    }

    private PskReporterSession(PskReceiver receiver, PskReporterLimiter limits, PskService service)
    {
        Isolation.RequireNetwork(service.Host, "PSK Reporter");
        _receiver = receiver; _limits = limits; _service = service; _target = new IPEndPoint(IPAddress.None, service.Port);
        _udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
    }

    /// <summary>Sesion contra el servicio (envio real). Mismo estado de limites y mismo cerrojo que la prueba local.</summary>
    public static PskReporterSession OpenService(PskReceiver receiver, string statePath, DateTimeOffset now, PskService service, Func<int, int>? random = null)
        => Locked(statePath, () => new PskReporterSession(receiver, new PskReporterLimiter(statePath, now, random), service));

    /// <summary>Abre una sesion con los limites guardados en <paramref name="statePath"/>. Mientras vive, nadie mas puede usar ese estado: dos motores no pueden saltarse los limites entre si.</summary>
    public static PskReporterSession Open(PskReceiver receiver, string statePath, DateTimeOffset now, IPEndPoint loopbackTarget, Func<int, int>? random = null)
        => Locked(statePath, () => new PskReporterSession(receiver, new PskReporterLimiter(statePath, now, random), loopbackTarget));

    private static PskReporterSession Locked(string statePath, Func<PskReporterSession> create)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(statePath)); if (dir != null) Directory.CreateDirectory(dir);
        var owner = new FileStream(statePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try { var s = create(); s._owner = owner; return s; }
        catch { owner.Dispose(); throw; }
    }

    /// <summary>Busca el locator de una estacion que va a informarse sin posicion en la trama oida (por ejemplo, un digipeater). null = no hay donde buscarlo.</summary>
    public Func<string, DateTimeOffset, string>? Locate { get; set; }

    private string LocatorOf(string call, DateTimeOffset now) { try { return Locate?.Invoke(call, now) ?? ""; } catch (Exception) { return ""; } }

    public PskReceiver Receiver => _receiver;
    public IPEndPoint Target => _target;
    public PskCounters Counters { get { lock (_lk) return new PskCounters(_queued, _repeated, _discarded, _datagrams, _records, _errors); } }
    public PskStatus Status() { lock (_lk) return new PskStatus(true, "", _receiver, _service == null ? _target : null, Counters, _limits.Pending, _limits.NextDatagram, _sentAt, _service == null ? null : _service.Host + ":" + _service.Port, _problem); }

    /// <summary>El ultimo datagrama entregado al socket (null si ninguno).</summary>
    public PskSent? LastDatagram { get; private set; }

    /// <summary>El ultimo datagrama que el socket rechazo (null si ninguno): esas estaciones no se reintentan.</summary>
    public PskSent? LastFailure { get; private set; }
    public string LastFailureText { get; private set; } = "";

    /// <summary>La direccion del servicio, resuelta sin bloquear al motor; null mientras no la haya. Si cambia, el siguiente datagrama repite las descripciones.</summary>
    private IPEndPoint? ServiceAddress(DateTimeOffset now)
    {
        if (_lookup == null && (_resolved == null || now - _resolvedAt >= ResolveEvery) && now >= _retryAt)
        {
            if (IPAddress.TryParse(_service!.Host, out var literal)) _lookup = Task.FromResult(new[] { literal });
            else if (_service.Resolve != null) _lookup = _service.Resolve(_service.Host);
            else { var host = _service.Host; _lookup = Task.Run(() => Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork)); }
        }
        if (_lookup is { IsCompleted: true } done)
        {
            _lookup = null;
            var found = done.IsCompletedSuccessfully ? done.Result.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) : null;
            if (found != null && Isolation.Active && !IPAddress.IsLoopback(found)) found = null;
            if (found != null)
            {
                var ep = new IPEndPoint(found, _service!.Port); if (_resolved != null && !_resolved.Equals(ep)) _redescribe = true;
                _resolved = ep; _resolvedAt = now; _problem = "";
            }
            else
            {
                _ = done.Exception; _retryAt = now + ResolveRetry; _problem = "no se pudo resolver " + _service!.Host;
                if (_resolved != null) _resolvedAt = now;          // se sigue con la ultima direccion conocida
            }
        }
        return _lookup == null ? _resolved : null;
    }

    /// <summary>Una recepcion RF decodificada en vivo. No se le debe pasar historial, importaciones ni trafico de APRS-IS.</summary>
    public HeardStation Heard(RfPacket packet) => Heard(packet, out _);

    /// <summary>Igual, y dice si quedo en espera del proximo datagrama.</summary>
    public HeardStation Heard(RfPacket packet, out bool queued)
    {
        var h = PskReporterRules.Select(packet, _receiver.Callsign); queued = false;
        lock (_lk)
        {
            if (_disposed) return h;
            if (h.Call == null) _discarded++;
            else if (_limits.Offer(new PskSpot(h.Call, _receiver.FrequencyHz, packet.At) { Source = packet.Source, Destination = packet.Destination, Path = string.Join(",", packet.Path), ViaDigipeater = h.ViaDigipeater,
                Locator = h.ViaDigipeater ? "" : PskSenderLocator.FromPacket(packet.Destination, packet.Info) })) { _queued++; queued = true; }
            else _repeated++;
        }
        return h;
    }

    /// <summary>Envia el datagrama que toque en <paramref name="now"/>; devuelve cuantos registros entrego al socket (0 si no toca).</summary>
    public int Tick(DateTimeOffset now)
    {
        lock (_lk)
        {
            if (_disposed) return 0;
            var to = _target;
            if (_service != null)
            {
                if (_limits.Pending == 0 || now < _limits.NextDatagram) return 0;          // sin direccion no se toman registros: siguen en espera
                var address = ServiceAddress(now); if (address == null) return 0; to = address;
            }
            var spots = _limits.TakeDue(now); if (spots.Count == 0) return 0;
            spots = spots.Select(x => x.Locator.Length > 0 ? x : x with { Locator = LocatorOf(x.Callsign, now) }).ToList();
            bool describe = _redescribe || _datagrams < 3 || now - _describedAt >= TimeSpan.FromHours(1);
            var bytes = PskReporterEncoder.Build(_receiver, spots, now, _sequence, _observation, describe, test: _service == null);
            uint sequence = _sequence; _sequence += (uint)spots.Count;
            try { _service?.Sending?.Invoke(); _udp.Send(bytes, bytes.Length, to); }
            catch (SocketException e)
            {
                _errors++; _redescribe = true; LastFailureText = "falló el envío UDP (" + e.SocketErrorCode + ")";
                LastFailure = new PskSent(now, _datagrams + 1, sequence, _observation, 0, to, bytes.Length, describe, spots);
                return 0;
            }
            if (describe) { _describedAt = now; _redescribe = false; }
            _sentAt = now; _datagrams++; _records += spots.Count;
            LastDatagram = new PskSent(now, _datagrams, sequence, _observation, ((IPEndPoint)_udp.Client.LocalEndPoint!).Port, to, bytes.Length, describe, spots);
            return spots.Count;
        }
    }

    public void Dispose() { lock (_lk) { if (_disposed) return; _disposed = true; _udp.Dispose(); _owner?.Dispose(); } }
}
