using System.Net.Sockets;
using System.Text;

namespace AprsStation.Core.AprsIs;

/// <summary>Flujo de lineas de una conexion APRS-IS.</summary>
public interface IAprsIsStream
{
    /// <summary>Siguiente linea (sin CR/LF), o null si no llego ninguna en <paramref name="timeoutMs"/>. Lanza <see cref="EndOfStreamException"/> si el servidor cerro.</summary>
    string? ReadLine(int timeoutMs);
    void WriteLine(string line);
    void Close();
}

public interface IAprsIsConnector
{
    IAprsIsStream Connect(string host, int port, TimeSpan timeout, CancellationToken ct);
}

/// <summary>Conexion TCP real (System.Net.Sockets). Los bytes se leen como Latin-1 para no alterar paquetes con caracteres no ASCII.</summary>
public sealed class TcpAprsIsConnector : IAprsIsConnector
{
    public IAprsIsStream Connect(string host, int port, TimeSpan timeout, CancellationToken ct)
    {
        AprsStation.Core.Safety.Isolation.RequireNetwork(host, "APRS-IS");
        var c = new TcpClient { NoDelay = true };
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(timeout);
            try { c.ConnectAsync(host, port, cts.Token).AsTask().GetAwaiter().GetResult(); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException("tiempo de conexion agotado"); }
            return new TcpStream(c);
        }
        catch { c.Dispose(); throw; }
    }

    private sealed class TcpStream : IAprsIsStream
    {
        private const int MaxLine = 4096;
        private readonly TcpClient _c; private readonly NetworkStream _s; private readonly StringBuilder _acc = new(); private readonly byte[] _buf = new byte[2048];
        private readonly Queue<string> _ready = new();
        public TcpStream(TcpClient c) { _c = c; _s = c.GetStream(); }

        public string? ReadLine(int timeoutMs)
        {
            if (_ready.Count > 0) return _ready.Dequeue();
            if (!_c.Client.Poll(Math.Max(1, timeoutMs) * 1000, SelectMode.SelectRead)) return null;       // nada que leer todavia (el socket no se toca)
            int n = _s.Read(_buf, 0, _buf.Length);
            if (n == 0) throw new EndOfStreamException("el servidor cerro la conexion");
            for (int i = 0; i < n; i++)
            {
                char ch = (char)_buf[i];                                  // Latin-1
                if (ch == '\n') { var l = _acc.ToString().TrimEnd('\r'); _acc.Clear(); if (l.Length > 0) _ready.Enqueue(l); }
                else if (_acc.Length < MaxLine) _acc.Append(ch);
                else throw new IOException("linea del servidor demasiado larga");
            }
            return _ready.Count > 0 ? _ready.Dequeue() : null;
        }

        public void WriteLine(string line)
        {
            var b = Encoding.Latin1.GetBytes(line + "\r\n");
            _s.Write(b, 0, b.Length); _s.Flush();
        }

        public void Close() { try { _c.Close(); } catch (Exception) { } }
    }
}
