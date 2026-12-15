using AprsStation.Core.Position;

namespace AprsStation.Core.AprsIs;

/// <summary>Fuente de observaciones meteorologicas CWOP (FireNet, <c>firenet.aprs2.net:14580</c>) de SOLO LECTURA: login sin verificar (passcode -1), filtro de area del mapa, sin enviar ninguna linea.
/// Es una conexion APRS-IS propia y APARTE de la del iGate: sus paquetes nunca pasan por el enrutador, por la pasarela IS→RF ni por la cola de reenvio RF→IS (no se retransmite nada).
/// Las estaciones CWOP llegan a FireNet como «TCPXX*,qAX,CWOP-n» (qAX = sin verificar) y los servidores APRS-IS normales no las entregan a clientes con filtro.
/// Solo se aceptan paquetes de posicion con simbolo meteorologico («_»).</summary>
public sealed class CwopFeed : IDisposable
{
    public const string DefaultHost = "firenet.aprs2.net";
    public const int DefaultPort = 14580;

    private readonly string _login; private readonly string _host; private readonly int _port; private readonly IAprsIsConnector? _connector; private readonly object _lk = new();
    private AprsIsClient? _c; private long _received, _accepted;

    public event Action<AprsIsPacket>? Observation;

    public CwopFeed(string loginCallsign, string host = DefaultHost, int port = DefaultPort, IAprsIsConnector? connector = null) { _login = loginCallsign.ToUpperInvariant(); _host = host; _port = port; _connector = connector; }

    public long Received => Interlocked.Read(ref _received);
    public long Accepted => Interlocked.Read(ref _accepted);
    public string Filter { get { lock (_lk) return _c?.CurrentFilter ?? ""; } }
    public AprsIsState State { get { lock (_lk) return _c?.State ?? AprsIsState.Stopped; } }
    public string Host => _host;

    /// <summary>Filtro de area (<c>a/…</c> separados por espacio). Vacio detiene la conexion; con zonas la abre o cambia el filtro en caliente.</summary>
    public void SetAreas(string areaFilter)
    {
        areaFilter = (areaFilter ?? "").Trim();
        lock (_lk)
        {
            if (areaFilter.Length == 0 || AprsIsFilter.Validate(areaFilter) != null) { Stop(); return; }
            if (_c == null)
            {
                var opt = new AprsIsOptions { AllowRemoteHosts = true, Version = "APRSStation 2.0 (CWOP solo lectura)" };
                var c = new AprsIsClient(new AprsIsEndpoint(_host, _port, _login, _login, areaFilter), () => "-1", _connector, null, opt);
                c.PacketReceived += OnPacket; _c = c; c.Start();
            }
            else _c.UpdateFilter(areaFilter);
        }
    }

    private void Stop() { var c = _c; _c = null; if (c != null) { try { c.PacketReceived -= OnPacket; c.Stop(); } catch (Exception) { } } }

    private void OnPacket(AprsIsPacket p)
    {
        Interlocked.Increment(ref _received);
        if (!IsWeather(p)) return;
        Interlocked.Increment(ref _accepted);
        try { Observation?.Invoke(p); } catch (Exception) { }
    }

    /// <summary>Paquete de posicion (!, =, /, @) de un simbolo meteorologico («_»). Objetos, mensajes y el resto se descartan.</summary>
    public static bool IsWeather(AprsIsPacket p)
    {
        if (p.Info.Length < 2 || "!=/@".IndexOf(p.Info[0]) < 0) return false;
        var pos = AprsPositionParser.Parse(p.Destination, p.Info);
        return pos != null && pos.SymbolCode == '_';
    }

    public void Dispose() { lock (_lk) Stop(); }
}

/// <summary>Descarta la segunda copia de una misma observacion que llega por dos conexiones distintas (APRS-IS del iGate y CWOP/FireNet). Clave: indicativo + campo de informacion (lleva la hora
/// de la observacion). Una repeticion por la MISMA conexion no se considera duplicado.</summary>
public sealed class PacketDedup
{
    private readonly Dictionary<string, (string Who, DateTime At)> _d = new(); private readonly object _lk = new(); private readonly TimeSpan _ttl; private int _n; private long _dups;
    public PacketDedup(TimeSpan? ttl = null) { _ttl = ttl ?? TimeSpan.FromMinutes(20); }
    public long Duplicates => Interlocked.Read(ref _dups);

    public bool IsDuplicate(AprsIsPacket p, string who) => IsDuplicate(p.Source, p.Info, who, DateTime.UtcNow);

    public bool IsDuplicate(string source, string info, string who, DateTime nowUtc)
    {
        var key = source.ToUpperInvariant() + "|" + info.TrimEnd('\r', '\n', ' ');
        lock (_lk)
        {
            if (++_n % 500 == 0) { foreach (var k in _d.Where(x => nowUtc - x.Value.At > _ttl).Select(x => x.Key).ToList()) _d.Remove(k); }
            if (_d.TryGetValue(key, out var e) && nowUtc - e.At <= _ttl && e.Who != who) { Interlocked.Increment(ref _dups); return true; }
            if (!_d.ContainsKey(key) || nowUtc - _d[key].At > _ttl) _d[key] = (who, nowUtc);
            return false;
        }
    }
}
