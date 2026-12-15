using System.Text;
using AprsStation.Core.AprsIs;
using AprsStation.Core.Position;
using AprsStation.Core.Storage;

namespace AprsStation.Runtime;

/// <summary>Monitor de seguimiento TX: una conexion APRS-IS de SOLO RECEPCION (passcode -1: no verificada, el servidor no acepta paquetes de ella), en un servidor distinto del iGate y con un identificador propio distinto
/// (<c>INDICATIVO-15</c> por defecto), con filtro exacto para nuestro indicativo. Guarda en <c>monitor.db</c> (a) las copias de NUESTROS paquetes que reenvian iGates externos y (b) la posicion de los receptores que se piden
/// (filtro acotado <c>b/RECEPTOR</c>, maximo <see cref="MaxWanted"/>). NUNCA publica ni reenvia nada (ni a APRS-IS ni a RF); no toca la conexion, el filtro ni el perfil del iGate operativo.</summary>
public sealed class TxFollowMonitor : IDisposable
{
    public const int MaxWanted = 8;
    private readonly string _own, _login, _server; private readonly MonitorStore _store; private readonly AprsIsClient _client; private readonly object _lk = new(); private readonly HashSet<string> _wanted = new(StringComparer.OrdinalIgnoreCase);
    private long _reports, _positions, _lines; private DateTimeOffset? _lastReport;

    public static string DefaultLogin(string ownCall) { var b = ownCall.Trim().ToUpperInvariant(); int i = b.IndexOf('-'); if (i >= 0) b = b.Substring(0, i); return b + "-15"; }

    public TxFollowMonitor(string stationDbPath, string ownCall, string host, int port, string? login = null, IAprsIsConnector? connector = null)
    {
        _own = ownCall.Trim().ToUpperInvariant(); _login = string.IsNullOrWhiteSpace(login) ? DefaultLogin(_own) : login.Trim().ToUpperInvariant(); _server = host;
        if (string.Equals(_login, _own, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("El monitor debe usar un identificador distinto del iGate.");
        _store = new MonitorStore(MonitorStore.PathFor(stationDbPath));
        _client = new AprsIsClient(new AprsIsEndpoint(host, port, _login, _own, Filter()), () => "-1", connector, null, new AprsIsOptions { Version = "APRSStation-monitor 2.0", AllowRemoteHosts = true });
        _client.PacketReceived += OnPacket;
    }

    public string ServerName => _client.Status().ServerName ?? "";
    public bool Connected { get { var s = _client.Status().State; return s == AprsIsState.Connected || s == AprsIsState.ReadOnly; } }
    public string Login => _login; public string Host => _server; public long Reports => Interlocked.Read(ref _reports); public long Positions => Interlocked.Read(ref _positions);
    public AprsIsStatus Status() => _client.Status();
    public string CurrentFilter => _client.CurrentFilter;

    private string Filter() { lock (_lk) return "b/" + _own + (_wanted.Count > 0 ? "/" + string.Join("/", _wanted.OrderBy(x => x, StringComparer.Ordinal)) : ""); }

    public void Start() => _client.Start();
    public void Stop() => _client.Stop();

    /// <summary>Pide por APRS-IS la baliza de posicion de un receptor (filtro exacto y acotado). Devuelve false si ya estaba pedido, no es un indicativo o se alcanzo el maximo.</summary>
    public bool RequestPosition(string call)
    {
        call = (call ?? "").Trim().ToUpperInvariant(); if (!RfRoute.IsStation(call) || string.Equals(call, _own, StringComparison.OrdinalIgnoreCase)) return false;
        lock (_lk) { if (_wanted.Count >= MaxWanted || !_wanted.Add(call)) return false; }
        _client.UpdateFilter(Filter()); return true;
    }

    public bool IsWanted(string call) { lock (_lk) return _wanted.Contains(call); }

    /// <summary>Procesa un paquete del servidor (tambien lo usan las pruebas, con tramas reales y sin red).</summary>
    public void OnPacket(AprsIsPacket p)
    {
        Interlocked.Increment(ref _lines); long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); string server = _client.Status().ServerName ?? _server;
        try
        {
            if (string.Equals(p.Source, _own, StringComparison.OrdinalIgnoreCase))
            {
                _store.AddReport(p.At.ToUnixTimeMilliseconds(), p.Source, p.Destination, string.Join(",", p.Path), Encoding.Latin1.GetBytes(p.Info), server); Interlocked.Increment(ref _reports); _lastReport = p.At;
            }
            else if (IsWanted(p.Source))
            {
                var pos = AprsPositionParser.Parse(p.Destination, p.Info); if (pos == null || pos.ObjectName != null) return;
                _store.UpsertPosition(new MonitorPosition(p.Source.ToUpperInvariant(), pos.Latitude, pos.Longitude, p.At.ToUnixTimeMilliseconds(), "APRS-IS " + server + " (monitor)")); Interlocked.Increment(ref _positions);
            }
        }
        catch (Exception) { }
    }

    public string Describe()
    {
        var s = _client.Status(); string st = s.State == AprsIsState.Connected || s.State == AprsIsState.ReadOnly ? "conectado (solo recepción)" : s.State.ToString();
        return st + (s.LastError != null && s.State != AprsIsState.Connected && s.State != AprsIsState.ReadOnly ? " (" + s.LastError + ")" : "") + " · " + (s.ServerName ?? _server) + " · " + _login + " · filtro " + _client.CurrentFilter + " · " + Reports + " copias propias · " + Positions + " posiciones · " + Interlocked.Read(ref _lines) + " líneas";
    }

    public void Dispose() { try { _client.PacketReceived -= OnPacket; _client.Stop(); } catch (Exception) { } _store.Dispose(); }
}
