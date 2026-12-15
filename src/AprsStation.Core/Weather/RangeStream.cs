using System.Net;
using System.Net.Http.Headers;

namespace AprsStation.Core.Weather;

/// <summary>Archivo remoto leido por tramos (HTTP Range): solo se descargan los bloques que el lector pide, y se cuentan los bytes recibidos.</summary>
public sealed class RangeStream : Stream
{
    public const int Block = 64 * 1024;
    private readonly HttpClient _http; private readonly Uri _url; private readonly long _length; private readonly CancellationToken _ct;
    private readonly Dictionary<long, byte[]> _blocks = new();
    private long _position;
    public long Downloaded { get; private set; }
    public int Requests { get; private set; }

    public RangeStream(HttpClient http, Uri url, long length, CancellationToken ct) { _http = http; _url = url; _length = length; _ct = ct; }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => _length;
    public override long Position { get => _position; set => _position = value; }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => _position = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => _position + offset, _ => _length + offset };
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        int count = (int)Math.Max(0, Math.Min(buffer.Length, _length - _position));
        if (count == 0) return 0;
        long first = _position / Block, last = (_position + count - 1) / Block;
        for (long b = first; b <= last; b++)
        {
            if (_blocks.ContainsKey(b)) continue;
            long e = b; while (e < last && !_blocks.ContainsKey(e + 1)) e++;      // tramos contiguos en una sola solicitud
            Fetch(b, e); b = e;
        }
        int done = 0;
        while (done < count)
        {
            var data = _blocks[_position / Block]; int at = (int)(_position % Block), n = Math.Min(count - done, data.Length - at);
            data.AsSpan(at, n).CopyTo(buffer[done..]); done += n; _position += n;
        }
        return done;
    }

    private void Fetch(long first, long last)
    {
        long from = first * Block, to = Math.Min(_length, (last + 1) * Block) - 1;
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, _url); req.Headers.Range = new RangeHeaderValue(from, to);
                using var res = _http.Send(req, HttpCompletionOption.ResponseContentRead, _ct);
                // Sin respuesta parcial no se continua: descargar el archivo entero multiplicaria el consumo por diez.
                if (res.StatusCode != HttpStatusCode.PartialContent) throw new HttpRequestException("el servidor no entrego el tramo pedido (" + (int)res.StatusCode + ")");
                var bytes = new byte[to - from + 1];
                using (var s = res.Content.ReadAsStream(_ct)) s.ReadExactly(bytes);
                Downloaded += bytes.Length; Requests++;
                for (long b = first; b <= last; b++) { int at = (int)((b - first) * Block); _blocks[b] = bytes.AsSpan(at, Math.Min(Block, bytes.Length - at)).ToArray(); }
                return;
            }
            catch (Exception e) when (attempt < 4 && e is HttpRequestException or IOException) { Thread.Sleep(500 * attempt); }
        }
    }
}
