using System.Net;
using System.Net.Sockets;
using AprsStation.Core.Position;

namespace AprsStation.Core.Kiss;

/// <summary>Enlace con un TNC KISS de SOLO LECTURA: la interfaz no tiene ningun metodo de escritura, de modo que APRS Station no puede enviar nada (ni tramas, ni comandos como TXDELAY) al TNC.
/// <see cref="Read"/> espera ~0,2 s y devuelve 0 si no llego nada; lanza <see cref="IOException"/> si el enlace se perdio.</summary>
public interface IKissLink : IDisposable
{
    int Read(byte[] buffer, int offset, int count);
}

public interface IKissLinkFactory
{
    bool IsSimulated { get; }
    /// <summary>Conecta COMO CLIENTE (nunca escucha) con el servidor KISS del TNC.</summary>
    IKissLink OpenTcp(string host, int port);
    /// <summary>Abre el puerto serie con acceso exclusivo, solo lectura, 8N1.</summary>
    IKissLink OpenSerial(string portName, int baud);
}

/// <summary>Fabrica real: TCP (cliente) y serie (el mismo lector de solo lectura del GPS). En esta etapa NADA la instancia en el motor; las pruebas usan <see cref="SimulatedKissLinkFactory"/> y, para TCP, un servidor local falso.</summary>
public sealed class SystemKissLinkFactory : IKissLinkFactory
{
    private readonly IGpsPortFactory _serial;
    public SystemKissLinkFactory(IGpsPortFactory? serial = null) { _serial = serial ?? new Win32GpsPortFactory(); }
    public bool IsSimulated => false;
    public IKissLink OpenTcp(string host, int port) => TcpKissLink.Connect(host, port, TimeSpan.FromSeconds(3));
    public IKissLink OpenSerial(string portName, int baud) => new SerialKissLink(_serial.OpenExclusive(portName, baud));
}

internal sealed class SerialKissLink : IKissLink
{
    private readonly IGpsPort _p; public SerialKissLink(IGpsPort p) { _p = p; }
    public int Read(byte[] buffer, int offset, int count) => _p.Read(buffer, offset, count);
    public void Dispose() => _p.Dispose();
}

/// <summary>Cliente TCP que solo lee. No usa <c>Send</c> en ningun punto.</summary>
internal sealed class TcpKissLink : IKissLink
{
    private Socket? _s; private TcpKissLink(Socket s) { _s = s; }

    internal static TcpKissLink Connect(string host, int port, TimeSpan timeout)
    {
        AprsStation.Core.Safety.Isolation.RequireNetwork(host, "KISS TCP");
        var s = new Socket(SocketType.Stream, ProtocolType.Tcp);
        try
        {
            var addrs = Dns.GetHostAddresses(host); if (addrs.Length == 0) throw new IOException("host sin direccion");
            var ar = s.BeginConnect(new IPEndPoint(addrs.First(a => a.AddressFamily == AddressFamily.InterNetwork || a.AddressFamily == AddressFamily.InterNetworkV6), port), null, null);
            if (!ar.AsyncWaitHandle.WaitOne(timeout)) throw new IOException("tiempo de conexion agotado");
            s.EndConnect(ar);
        }
        catch (Exception e) when (e is SocketException or InvalidOperationException) { s.Dispose(); throw new IOException(e.Message); }
        catch { s.Dispose(); throw; }
        return new TcpKissLink(s);
    }

    public int Read(byte[] buffer, int offset, int count)
    {
        var s = _s ?? throw new ObjectDisposedException(nameof(TcpKissLink));
        try
        {
            if (!s.Poll(200_000, SelectMode.SelectRead)) return 0;
            int n = s.Receive(buffer, offset, count, SocketFlags.None);
            if (n == 0) throw new IOException("conexion cerrada por el TNC");
            return n;
        }
        catch (SocketException e) { throw new IOException(e.Message); }
    }

    public void Dispose() { var s = _s; _s = null; try { s?.Dispose(); } catch (Exception) { } }
}

/// <summary>TNC KISS simulado para pruebas: se le alimentan bytes, se corta el enlace o se le hace fallar la apertura. Registra a que se conecto. No hay forma de escribirle.</summary>
public sealed class SimulatedKissLinkFactory : IKissLinkFactory
{
    private readonly object _lk = new(); private readonly Queue<byte[]> _data = new(); private bool _drop;
    public bool FailOpen; public int Opens; public readonly List<string> Targets = new();
    public bool IsSimulated => true;
    public void Feed(byte[] b) { lock (_lk) _data.Enqueue(b); }
    public void Disconnect() { lock (_lk) _drop = true; }
    public IKissLink OpenTcp(string host, int port) => Open($"tcp:{host}:{port}");
    public IKissLink OpenSerial(string portName, int baud) => Open($"serial:{portName.ToUpperInvariant()}@{baud}");
    private IKissLink Open(string target)
    {
        lock (_lk) { Opens++; Targets.Add(target); if (FailOpen) throw new IOException("no se pudo abrir (simulado)"); _drop = false; }
        return new Link(this);
    }
    private sealed class Link : IKissLink
    {
        private readonly SimulatedKissLinkFactory _o; public Link(SimulatedKissLinkFactory o) { _o = o; }
        public int Read(byte[] buffer, int offset, int count)
        {
            lock (_o._lk)
            {
                if (_o._drop) throw new IOException("TNC desconectado (simulado)");
                if (_o._data.Count > 0) { var b = _o._data.Dequeue(); int n = Math.Min(count, b.Length); Buffer.BlockCopy(b, 0, buffer, offset, n); if (n < b.Length) { var rest = new byte[b.Length - n]; Buffer.BlockCopy(b, n, rest, 0, rest.Length); var q = _o._data.ToArray(); _o._data.Clear(); _o._data.Enqueue(rest); foreach (var x in q) _o._data.Enqueue(x); } return n; }
            }
            Thread.Sleep(10); return 0;
        }
        public void Dispose() { }
    }
}
