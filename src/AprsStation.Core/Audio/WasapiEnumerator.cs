using System.Runtime.InteropServices;
using AprsStation.Core.Model;

namespace AprsStation.Core.Audio;

/// <summary>Endpoints de audio de Windows (Core Audio / MMDevice). Solo enumera y lee propiedades: NO llama a IMMDevice.Activate,
/// es decir, no crea IAudioClient ni abre ningun flujo. El id de endpoint es persistente (no cambia con el orden ni al renombrar).</summary>
public sealed class WasapiEnumerator : IAudioDeviceEnumerator
{
    public AudioApi Api => AudioApi.Wasapi;
    public IReadOnlyList<AudioDeviceInfo> ListInputs() => List(AudioDirection.Input);
    public IReadOnlyList<AudioDeviceInfo> ListOutputs() => List(AudioDirection.Output);

    private const int DEVICE_STATE_ALL = 0xF;
    private const int STGM_READ = 0;
    private const ushort VT_LPWSTR = 31, VT_BLOB = 65;

    [StructLayout(LayoutKind.Sequential)] private struct PROPERTYKEY { public Guid fmtid; public uint pid; }
    // Disposicion de PROPVARIANT: 8 bytes de cabecera + union (cbSize/ptr para BLOB, ptr para cadenas). 24 bytes en x64.
    [StructLayout(LayoutKind.Sequential)] private struct PROPVARIANT { public ushort vt, r1, r2, r3; public IntPtr a, b; }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);   // NO se usa
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
        [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT value);   // NO se usa
        [PreserveSig] int Commit();
    }

    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PROPVARIANT pv);

    private static readonly Guid DevicePkeys = new("a45c254e-df1c-4efd-8020-67d146a850e0");
    private static readonly PROPERTYKEY PkeyFriendlyName = new() { fmtid = DevicePkeys, pid = 14 };
    private static readonly PROPERTYKEY PkeyDeviceFormat = new() { fmtid = new Guid("f19f064d-082c-4e27-bc73-6882a1bb8e4c"), pid = 0 };

    private static IReadOnlyList<AudioDeviceInfo> List(AudioDirection dir)
    {
        int flow = dir == AudioDirection.Output ? 0 : 1;   // eRender = 0, eCapture = 1
        var list = new List<AudioDeviceInfo>();
        var en = (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"))!)!;
        IMMDeviceCollection? col = null;
        try
        {
            Check(en.EnumAudioEndpoints(flow, DEVICE_STATE_ALL, out col), "EnumAudioEndpoints");
            string? defaultId = null;
            if (en.GetDefaultAudioEndpoint(flow, 0, out var def) == 0 && def != null)
            {
                def.GetId(out defaultId); Marshal.ReleaseComObject(def);
            }
            col.GetCount(out var count);
            for (uint i = 0; i < count; i++)
            {
                if (col.Item(i, out var dev) != 0 || dev == null) continue;
                try
                {
                    dev.GetId(out var id); dev.GetState(out var st);
                    string name = id; int? ch = null, rate = null;
                    if (dev.OpenPropertyStore(STGM_READ, out var ps) == 0 && ps != null)
                    {
                        try
                        {
                            name = ReadString(ps, PkeyFriendlyName) ?? id;
                            var fmt = ReadBlob(ps, PkeyDeviceFormat);
                            if (fmt != null && fmt.Length >= 8) { ch = BitConverter.ToUInt16(fmt, 2); rate = (int)BitConverter.ToUInt32(fmt, 4); }
                        }
                        finally { Marshal.ReleaseComObject(ps); }
                    }
                    list.Add(new AudioDeviceInfo
                    {
                        Api = AudioApi.Wasapi, Direction = dir, Id = id, IdIsStable = true, Name = name,
                        Channels = ch, DefaultSampleRate = rate, State = MapState(st),
                        IsDefault = string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase),
                        Note = ch == null ? "Canales no declarados por el sistema." : null,
                    });
                }
                finally { Marshal.ReleaseComObject(dev); }
            }
        }
        finally
        {
            if (col != null) Marshal.ReleaseComObject(col);
            Marshal.ReleaseComObject(en);
        }
        return list;
    }

    private static void Check(int hr, string what) { if (hr < 0) throw new COMException(what + " fallo", hr); }

    private static AudioDeviceState MapState(int s) => s switch
    {
        1 => AudioDeviceState.Active, 2 => AudioDeviceState.Disabled, 4 => AudioDeviceState.NotPresent, 8 => AudioDeviceState.Unplugged,
        _ => AudioDeviceState.Unknown,
    };

    private static string? ReadString(IPropertyStore ps, PROPERTYKEY key)
    {
        if (ps.GetValue(ref key, out var pv) != 0) return null;
        try { return pv.vt == VT_LPWSTR && pv.a != IntPtr.Zero ? Marshal.PtrToStringUni(pv.a) : null; }
        finally { PropVariantClear(ref pv); }
    }

    private static byte[]? ReadBlob(IPropertyStore ps, PROPERTYKEY key)
    {
        if (ps.GetValue(ref key, out var pv) != 0) return null;
        try
        {
            if (pv.vt != VT_BLOB) return null;
            int cb = unchecked((int)(uint)((long)pv.a & 0xFFFFFFFF));
            if (cb <= 0 || cb > 4096 || pv.b == IntPtr.Zero) return null;
            var bytes = new byte[cb]; Marshal.Copy(pv.b, bytes, 0, cb); return bytes;
        }
        finally { PropVariantClear(ref pv); }
    }
}
