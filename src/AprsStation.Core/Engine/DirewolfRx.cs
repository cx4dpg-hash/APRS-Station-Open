using System.Text;

namespace AprsStation.Core.Engine;

/// <summary>Sigue la consola de Dire Wolf desde un archivo (con rotacion/truncado y lineas parciales) o desde un lector de texto (salida estandar de un proceso). Un hilo propio;
/// una linea incompleta se retiene hasta su salto de linea: nunca se entrega una trama cortada. Los bytes se leen como Latin-1 (1 byte = 1 caracter, sin alterarlos).</summary>
public sealed class DirewolfConsoleFollower : IDisposable
{
    private readonly Action<CancellationToken> _run; private readonly CancellationTokenSource _cts = new(); private Thread? _t;
    private DirewolfConsoleFollower(Action<CancellationToken> run) { _run = run; }
    public long DroppedPartial { get; private set; }

    public static DirewolfConsoleFollower FromFile(string path, DirewolfRxAdapter adapter, bool fromStart = false, int pollMs = 200)
    {
        DirewolfConsoleFollower? self = null;
        self = new DirewolfConsoleFollower(ct => self!.TailFile(path, adapter, fromStart, pollMs, ct));
        return self;
    }

    public static DirewolfConsoleFollower FromReader(TextReader reader, DirewolfRxAdapter adapter)
        => new(ct => { string? l; while (!ct.IsCancellationRequested && (l = reader.ReadLine()) != null) adapter.Feed(l); });

    public void Start() { if (_t != null) return; _t = new Thread(() => { try { _run(_cts.Token); } catch (Exception) { } }) { IsBackground = true, Name = "dw-console" }; _t.Start(); }
    public void Stop() { _cts.Cancel(); _t?.Join(2000); }
    public void Dispose() { Stop(); _cts.Dispose(); }

    private void TailFile(string path, DirewolfRxAdapter adapter, bool fromStart, int pollMs, CancellationToken ct)
    {
        long pos = -1; DateTime created = DateTime.MinValue; var carry = new StringBuilder(); var buf = new byte[8192];
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var fi = new FileInfo(path);
                if (fi.Exists)
                {
                    if (pos < 0) pos = fromStart ? 0 : fi.Length;
                    if (fi.CreationTimeUtc != created && created != DateTime.MinValue || fi.Length < pos) { pos = 0; carry.Clear(); }      // archivo nuevo o truncado (rotacion)
                    created = fi.CreationTimeUtc;
                    if (fi.Length > pos)
                    {
                        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        fs.Seek(pos, SeekOrigin.Begin); int n;
                        while ((n = fs.Read(buf, 0, buf.Length)) > 0)
                        {
                            pos += n;
                            for (int i = 0; i < n; i++)
                            {
                                char c = (char)buf[i];
                                if (c == '\n') { adapter.Feed(carry.ToString().TrimEnd('\r')); carry.Clear(); }
                                else if (carry.Length < 4096) carry.Append(c);
                                else { DroppedPartial++; carry.Clear(); }
                            }
                        }
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            ct.WaitHandle.WaitOne(pollMs);
        }
    }
}
