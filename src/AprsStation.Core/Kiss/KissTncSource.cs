using System.Net;
using AprsStation.Core.Engine;
using AprsStation.Core.Model;
using AprsStation.Core.Tx;

namespace AprsStation.Core.Kiss;

public enum KissState { Disabled, NoFactory, Conflict, Disconnected, Connected, Stopped }

public sealed record KissStatus(KissState State, string Detail, string Target, long Frames, long Delivered, long Invalid, long IgnoredCommands, long IgnoredPorts, long IgnoredNonAprs, long Reconnects, long DeliverErrors, DateTimeOffset? ConnectedSince, string? LastInvalid);

public sealed record KissTncOptions
{
    /// <summary>false: solo se conecta a loopback. Un TNC en otro equipo exige activarlo de forma explicita.</summary>
    public bool AllowRemoteHosts { get; init; } = false;
    public TimeSpan ReconnectMin { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan ReconnectMax { get; init; } = TimeSpan.FromSeconds(30);
    public int MaxFrameBytes { get; init; } = 1024;
}

/// <summary>Fuente de recepcion por un TNC KISS externo (TCP o serie). SOLO RECIBE: el enlace no tiene escritura (<see cref="IKissLink"/>), no se abre ningun puerto de escucha y no hay camino hacia el controlador de TX.
/// Cada trama KISS de datos del puerto configurado se valida con el analizador AX.25 existente y se entrega, con sus bytes exactos, al mismo camino que Dire Wolf (<c>EngineHost.OnRfPacket</c>); lo malformado
/// (escape invalido, trama larga, AX.25 invalido) se descarta y se cuenta. Si el enlace se pierde reintenta con espera creciente. <b>Un TNC externo puede transmitir por su cuenta</b> (balizas, digipetidor, su propio PTT):
/// esta clase no lo controla ni lo puede impedir.</summary>
public sealed class KissTncSource : IDisposable
{
    private readonly IKissLinkFactory? _f; private readonly ExternalTncSettings _s; private readonly Action<RfPacket> _deliver; private readonly IClock _clock; private readonly KissTncOptions _o;
    private readonly string? _block; private readonly KissDecoder _dec; private readonly object _lk = new(); private readonly ManualResetEventSlim _wake = new(false);
    private Thread? _t; private volatile bool _stop;
    private KissState _state; private string _detail = ""; private DateTimeOffset? _since; private long _frames, _deliv, _inv, _cmd, _port, _nonAprs, _reconn, _derr; private string? _lastInv; private KissState _published;
    public event Action<KissStatus>? StateChanged;

    public KissTncSource(IKissLinkFactory? factory, ExternalTncSettings settings, Action<RfPacket> deliver, IClock? clock = null, KissTncOptions? options = null, string? blockedReason = null)
    {
        _f = factory; _s = settings; _deliver = deliver; _clock = clock ?? new SystemClock(); _o = options ?? new KissTncOptions(); _block = blockedReason; _dec = new KissDecoder(_o.MaxFrameBytes);
        (_state, _detail) = blockedReason != null ? (KissState.Conflict, blockedReason + ": no se abre") : factory == null ? (KissState.NoFactory, "sin fabrica de enlaces KISS inyectada: no se abre ningun puerto ni conexion") : (KissState.Stopped, "sin iniciar");
        _published = _state;
    }

    public string Target => _s.Transport == TncTransport.Tcp ? $"tcp:{_s.Host}:{_s.Port}" : $"serial:{(_s.SerialPort ?? "").ToUpperInvariant()}@{_s.BaudRate}";

    /// <summary>Crea la fuente del perfil comprobando conflictos ANTES de abrir nada: el COM del TNC no puede ser el del GPS ni el del PTT serie; un host TCP remoto exige <see cref="KissTncOptions.AllowRemoteHosts"/>.</summary>
    public static KissTncSource For(Profile p, IKissLinkFactory? factory, Action<RfPacket> deliver, IClock? clock = null, KissTncOptions? options = null)
    {
        var t = p.ExternalTnc; var o = options ?? new KissTncOptions(); string? block = null;
        if (t.Transport == TncTransport.Serial)
        {
            var com = t.SerialPort ?? "";
            if ((p.Ptt.Method == PttMethod.SerialRts || p.Ptt.Method == PttMethod.SerialDtr) && string.Equals(p.Ptt.SerialPort, com, StringComparison.OrdinalIgnoreCase)) block = $"el puerto {com} del TNC es el del PTT";
            else if (p.Gps.Enabled && string.Equals(p.Gps.SerialPort, com, StringComparison.OrdinalIgnoreCase)) block = $"el puerto {com} del TNC es el del GPS";
        }
        else if (!o.AllowRemoteHosts && !IsLoopback(t.Host)) block = $"host KISS remoto «{t.Host}» no permitido (solo loopback salvo configuracion explicita)";
        return new KissTncSource(factory, t, deliver, clock, o, block);
    }

    private static bool IsLoopback(string host) => string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) || (IPAddress.TryParse(host, out var a) && IPAddress.IsLoopback(a));

    public KissStatus Status() { lock (_lk) return new KissStatus(_state, _detail, Target, _frames, _deliv, _inv, _cmd, _port, _nonAprs, _reconn, _derr, _since, _lastInv); }

    public void Start()
    {
        lock (_lk) { if (_t != null || _f == null || _block != null) return; _stop = false; _t = new Thread(Loop) { IsBackground = true, Name = "kiss-tnc" }; _state = KissState.Disconnected; _detail = "conectando"; _t.Start(); }
    }

    public void Stop()
    {
        Thread? t; lock (_lk) { t = _t; _t = null; _stop = true; }
        _wake.Set(); if (t != null && t != Thread.CurrentThread) t.Join(3000);
        lock (_lk) { if (_f != null && _block == null) { _state = KissState.Stopped; _detail = "detenido"; _since = null; } }
    }

    public void Dispose() => Stop();

    private IKissLink Open() => _s.Transport == TncTransport.Tcp ? _f!.OpenTcp(_s.Host, _s.Port) : _f!.OpenSerial(_s.SerialPort ?? "", _s.BaudRate);

    private void Loop()
    {
        var wait = _o.ReconnectMin; IKissLink? link = null; var buf = new byte[1024];
        while (!_stop)
        {
            if (link == null)
            {
                try { link = Open(); _dec.Reset(); lock (_lk) { _state = KissState.Connected; _detail = "conectado"; _since = _clock.UtcNow; } wait = _o.ReconnectMin; }
                catch (Exception e)
                {
                    lock (_lk) { _state = KissState.Disconnected; _detail = $"no se pudo abrir {Target}: {e.Message}"; _since = null; _reconn++; }
                    Publish(); _wake.Wait(wait); _wake.Reset(); wait = TimeSpan.FromSeconds(Math.Min(_o.ReconnectMax.TotalSeconds, wait.TotalSeconds * 2)); continue;
                }
                Publish();
            }
            try
            {
                int n = link.Read(buf, 0, buf.Length);
                if (n > 0) _dec.Feed(buf, 0, n, OnFrame, OnInvalid);
            }
            catch (Exception e)
            {
                try { link.Dispose(); } catch (Exception) { }
                link = null; _dec.Reset();
                lock (_lk) { _state = KissState.Disconnected; _detail = $"enlace {Target} perdido: {e.Message}"; _since = null; _reconn++; }
                Publish(); _wake.Wait(_o.ReconnectMin); _wake.Reset();
            }
        }
        try { link?.Dispose(); } catch (Exception) { }
    }

    private void OnInvalid(string why) { lock (_lk) { _frames++; _inv++; _lastInv = "KISS: " + why; } }

    private void OnFrame(KissFrame f)
    {
        lock (_lk) _frames++;
        if (f.Command != Kiss.DataFrame) { lock (_lk) _cmd++; return; }                         // comandos del TNC (TXDELAY, RETURN...): no son tramas recibidas
        if (f.Port != _s.KissPort) { lock (_lk) _port++; return; }
        var ax = Ax25Frame.TryParse(f.Data, out var why);
        if (ax == null) { lock (_lk) { _inv++; _lastInv = "AX.25: " + why; } return; }
        if (!ax.IsAprsUi) { lock (_lk) _nonAprs++; return; }                                    // solo APRS (UI, PID 0xF0), como con Dire Wolf
        try { _deliver(RfPacket.FromAx25(ax, _clock.UtcNow, "KISS")); lock (_lk) _deliv++; }
        catch (Exception) { lock (_lk) _derr++; }
    }

    private void Publish()
    {
        KissStatus? st = null;
        lock (_lk) { if (_state != _published) { _published = _state; st = new KissStatus(_state, _detail, Target, _frames, _deliv, _inv, _cmd, _port, _nonAprs, _reconn, _derr, _since, _lastInv); } }
        if (st != null) { try { StateChanged?.Invoke(st); } catch (Exception) { } }
    }
}
