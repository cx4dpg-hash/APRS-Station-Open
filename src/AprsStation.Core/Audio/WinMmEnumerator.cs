using System.Runtime.InteropServices;
using AprsStation.Core.Model;

namespace AprsStation.Core.Audio;

/// <summary>Dispositivos WinMM (los que ve Dire Wolf). Usa waveInGetDevCaps / waveOutGetDevCaps y consulta el id de endpoint
/// con DRV_QUERYFUNCTIONINSTANCEID: son consultas de metadatos, NO abren el dispositivo (waveInOpen / waveOutOpen no se llaman).
/// Los indices WinMM cambian al conectar/desconectar equipos y el nombre se trunca a 31 caracteres: por eso, cuando existe,
/// el id del endpoint es el identificador a guardar.</summary>
public sealed class WinMmEnumerator : IAudioDeviceEnumerator
{
    public AudioApi Api => AudioApi.WinMM;
    public IReadOnlyList<AudioDeviceInfo> ListInputs() => List(AudioDirection.Input);
    public IReadOnlyList<AudioDeviceInfo> ListOutputs() => List(AudioDirection.Output);

    private const uint DRV_QUERYFUNCTIONINSTANCEID = 0x0800 + 17;
    private const uint DRV_QUERYFUNCTIONINSTANCEIDSIZE = 0x0800 + 18;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WAVEINCAPS
    {
        public ushort wMid, wPid; public uint vDriverVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szPname;
        public uint dwFormats; public ushort wChannels, wReserved1;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WAVEOUTCAPS
    {
        public ushort wMid, wPid; public uint vDriverVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szPname;
        public uint dwFormats; public ushort wChannels, wReserved1; public uint dwSupport;
    }

    [DllImport("winmm.dll")] private static extern uint waveInGetNumDevs();
    [DllImport("winmm.dll")] private static extern uint waveOutGetNumDevs();
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] private static extern uint waveInGetDevCapsW(UIntPtr id, out WAVEINCAPS caps, uint size);
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] private static extern uint waveOutGetDevCapsW(UIntPtr id, out WAVEOUTCAPS caps, uint size);
    [DllImport("winmm.dll")] private static extern uint waveInMessage(UIntPtr id, uint msg, IntPtr dw1, IntPtr dw2);
    [DllImport("winmm.dll")] private static extern uint waveOutMessage(UIntPtr id, uint msg, IntPtr dw1, IntPtr dw2);

    private static IReadOnlyList<AudioDeviceInfo> List(AudioDirection dir)
    {
        var list = new List<AudioDeviceInfo>();
        uint n = dir == AudioDirection.Input ? waveInGetNumDevs() : waveOutGetNumDevs();
        var names = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (uint i = 0; i < n; i++)
        {
            string name; int channels;
            if (dir == AudioDirection.Input)
            {
                if (waveInGetDevCapsW((UIntPtr)i, out var c, (uint)Marshal.SizeOf<WAVEINCAPS>()) != 0) continue;
                name = c.szPname; channels = c.wChannels;
            }
            else
            {
                if (waveOutGetDevCapsW((UIntPtr)i, out var c, (uint)Marshal.SizeOf<WAVEOUTCAPS>()) != 0) continue;
                name = c.szPname; channels = c.wChannels;
            }
            var endpoint = QueryEndpointId(dir, i);
            names.TryGetValue(name, out var nth); names[name] = nth + 1;
            list.Add(new AudioDeviceInfo
            {
                Api = AudioApi.WinMM,
                Direction = dir,
                Id = endpoint ?? $"winmm:{name}#{nth}",
                IdIsStable = endpoint != null,
                Name = name,
                Channels = channels,      // valor heredado de WinMM (1-2): el recuento real viene de WASAPI
                WinMmIndex = (int)i,
                Note = endpoint == null ? "Sin id de endpoint: la identidad se basa en el nombre (puede repetirse o cambiar)." : null,
            });
        }
        return list;
    }

    private static string? QueryEndpointId(AudioDirection dir, uint index)
    {
        IntPtr size = Marshal.AllocHGlobal(4);
        try
        {
            Marshal.WriteInt32(size, 0);
            uint r = dir == AudioDirection.Input
                ? waveInMessage((UIntPtr)index, DRV_QUERYFUNCTIONINSTANCEIDSIZE, size, IntPtr.Zero)
                : waveOutMessage((UIntPtr)index, DRV_QUERYFUNCTIONINSTANCEIDSIZE, size, IntPtr.Zero);
            int bytes = Marshal.ReadInt32(size);
            if (r != 0 || bytes < 4 || bytes > 2048) return null;
            IntPtr buf = Marshal.AllocHGlobal(bytes);
            try
            {
                r = dir == AudioDirection.Input
                    ? waveInMessage((UIntPtr)index, DRV_QUERYFUNCTIONINSTANCEID, buf, (IntPtr)bytes)
                    : waveOutMessage((UIntPtr)index, DRV_QUERYFUNCTIONINSTANCEID, buf, (IntPtr)bytes);
                return r == 0 ? Marshal.PtrToStringUni(buf) : null;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        finally { Marshal.FreeHGlobal(size); }
    }
}
