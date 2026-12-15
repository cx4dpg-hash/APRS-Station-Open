using System.Buffers.Binary;
using System.Text;

namespace AprsStation.Core.Reporting;

/// <summary>Datagrama IPFIX simplificado de PSK Reporter (https://pskreporter.info/pskdev.html): receptor con indicativo, locator y programa; por estacion escuchada indicativo, frecuencia, modo, tipo de dato, locator (vacio si no hay una posicion propia valida) y hora.
/// Se omiten los campos opcionales sNR e iMD.</summary>
public static class PskReporterEncoder
{
    public const byte Automatic = 1, TestBit = 0x80;
    public const string Mode = "PKT";

    private static readonly byte[] ReceiverDescriptor = Convert.FromHexString("00030024999200030001" + "8002FFFF0000768F" + "8004FFFF0000768F" + "8008FFFF0000768F" + "0000");
    private static readonly byte[] SenderDescriptor = Convert.FromHexString("0002003499930006" + "8001FFFF0000768F" + "800500040000768F" + "800AFFFF0000768F" + "800B00010000768F" + "8003FFFF0000768F" + "00960004");

    public static byte[] Build(PskReceiver receiver, IReadOnlyList<PskSpot> spots, DateTimeOffset sentAt, uint sequence, uint observationId, bool descriptors, bool test, string mode = Mode)
    {
        var d = new MemoryStream();
        U16(d, 0x000A); U16(d, 0); U32(d, (uint)sentAt.ToUnixTimeSeconds()); U32(d, sequence); U32(d, observationId);
        if (descriptors) { d.Write(ReceiverDescriptor); d.Write(SenderDescriptor); }
        var r = new MemoryStream(); Text(r, receiver.Callsign); Text(r, receiver.Locator); Text(r, receiver.Software); Set(d, 0x9992, r);
        if (spots.Count > 0)
        {
            var s = new MemoryStream();
            foreach (var x in spots) { Text(s, x.Callsign); U32(s, x.FrequencyHz); Text(s, mode); s.WriteByte(test ? (byte)(Automatic | TestBit) : Automatic); Text(s, x.Locator); U32(s, (uint)x.HeardAt.ToUnixTimeSeconds()); }
            Set(d, 0x9993, s);
        }
        if (d.Length > ushort.MaxValue) throw new InvalidOperationException("datagrama demasiado grande");
        var bytes = d.ToArray(); BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), (ushort)bytes.Length); return bytes;
    }

    private static void Set(MemoryStream to, int id, MemoryStream body)
    {
        while (body.Length % 4 != 0) body.WriteByte(0);
        U16(to, id); U16(to, (int)body.Length + 4); body.WriteTo(to);
    }

    private static void Text(MemoryStream to, string value)
    {
        var b = Encoding.UTF8.GetBytes(value);
        if (b.Length > 254) throw new ArgumentException("texto de más de 254 bytes");
        to.WriteByte((byte)b.Length); to.Write(b);
    }

    private static void U16(Stream s, int v) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteUInt16BigEndian(b, (ushort)v); s.Write(b); }
    private static void U32(Stream s, uint v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32BigEndian(b, v); s.Write(b); }
}
