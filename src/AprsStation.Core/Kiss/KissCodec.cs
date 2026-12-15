namespace AprsStation.Core.Kiss;

public sealed record KissFrame(int Port, int Command, byte[] Data);

/// <summary>KISS (protocolo de TNC de Phil Karn): FEND 0xC0 delimita tramas, FESC 0xDB escapa (FESC TFEND = 0xC0, FESC TFESC = 0xDB). El primer byte de cada trama es puerto (nibble alto) + comando (bajo); comando 0 = datos
/// (una trama AX.25 sin FCS). Esta clase solo CODIFICA/DECODIFICA bytes: no abre nada ni transmite.</summary>
public static class Kiss
{
    public const byte Fend = 0xC0, Fesc = 0xDB, Tfend = 0xDC, Tfesc = 0xDD;
    public const int DataFrame = 0;

    /// <summary>Trama KISS completa (con FEND inicial y final). Lo usan las pruebas y los TNC simulados; la aplicacion NO tiene ningun camino que escriba esto en un enlace.</summary>
    public static byte[] Encode(int port, int command, byte[] data)
    {
        if (port < 0 || port > 15 || command < 0 || command > 15) throw new ArgumentOutOfRangeException(nameof(port), "puerto y comando KISS: 0-15");
        var o = new List<byte>(data.Length + 4) { Fend };
        void Put(byte b) { if (b == Fend) { o.Add(Fesc); o.Add(Tfend); } else if (b == Fesc) { o.Add(Fesc); o.Add(Tfesc); } else o.Add(b); }
        Put((byte)((port << 4) | command));
        foreach (var b in data) Put(b);
        o.Add(Fend);
        return o.ToArray();
    }
}

/// <summary>Decodificador KISS por flujo (acepta cualquier troceado). Descarta lo malformado sin perder la sincronizacion: escape invalido, trama demasiado larga, trama cortada por otra, bytes antes del primer FEND.
/// FEND consecutivos (relleno entre tramas) no producen tramas vacias. <see cref="Reset"/> al reconectar: una trama a medias no se completa con bytes de otra conexion.</summary>
public sealed class KissDecoder
{
    private readonly int _max; private readonly List<byte> _buf = new(); private bool _sync, _esc, _bad; private string _why = "";
    public long Garbage { get; private set; }

    public KissDecoder(int maxFrameBytes = 1024) { _max = maxFrameBytes; }

    public void Reset() { _buf.Clear(); _sync = false; _esc = false; _bad = false; }

    private void Bad(string why) { if (!_bad) { _bad = true; _why = why; } }

    public void Feed(byte[] data, int offset, int count, Action<KissFrame> onFrame, Action<string> onInvalid)
    {
        for (int i = offset; i < offset + count; i++)
        {
            byte b = data[i];
            if (b == Kiss.Fend)
            {
                if (_sync && (_buf.Count > 0 || _bad || _esc))
                {
                    if (_esc) Bad("FESC seguido de FEND");
                    if (_bad) onInvalid(_why);
                    else onFrame(new KissFrame(_buf[0] >> 4, _buf[0] & 0x0F, _buf.Skip(1).ToArray()));
                }
                _buf.Clear(); _esc = false; _bad = false; _sync = true; continue;
            }
            if (!_sync) { Garbage++; continue; }                                  // antes del primer delimitador no hay trama
            if (_bad) continue;                                                   // se descarta hasta el proximo FEND
            if (_esc)
            {
                _esc = false;
                if (b == Kiss.Tfend) b = Kiss.Fend; else if (b == Kiss.Tfesc) b = Kiss.Fesc; else { Bad($"escape invalido (FESC 0x{b:X2})"); continue; }
            }
            else if (b == Kiss.Fesc) { _esc = true; continue; }
            if (_buf.Count >= _max) { Bad("trama KISS demasiado larga"); _buf.Clear(); continue; }
            _buf.Add(b);
        }
    }
}
