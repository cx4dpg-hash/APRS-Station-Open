using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace AprsStation.Core.Radio;

/// <summary>Un puerto serie presente en el sistema. La descripcion es la que da el sistema operativo: NO indica que haya un transceptor conectado.</summary>
public sealed record ComPortInfo(string Name, string Description);

public interface IComPortEnumerator
{
    IReadOnlyList<ComPortInfo> List();
}

/// <summary>Lista los puertos COM leyendo el Registro de Windows (HKLM\HARDWARE\DEVICEMAP\SERIALCOMM y nombres amigables de Enum).
/// NO abre ningun puerto, no cambia lineas de control ni envia datos.</summary>
public sealed class RegistryComPortEnumerator : IComPortEnumerator
{
    private static readonly Regex ComRx = new("^COM[1-9][0-9]{0,2}$", RegexOptions.Compiled);
    private static readonly Regex FriendlyRx = new(@"\((COM[1-9][0-9]{0,2})\)\s*$", RegexOptions.Compiled);

    public IReadOnlyList<ComPortInfo> List()
    {
        var names = new SortedSet<string>(Comparer<string>.Create((a, b) => int.Parse(a.Substring(3)).CompareTo(int.Parse(b.Substring(3)))));
        using (var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\SERIALCOMM"))
        {
            if (k != null) foreach (var v in k.GetValueNames()) if (k.GetValue(v) is string s && ComRx.IsMatch(s.Trim())) names.Add(s.Trim().ToUpperInvariant());
        }
        var friendly = FriendlyNames();
        return names.Select(n => new ComPortInfo(n, friendly.TryGetValue(n, out var d) ? d : "(sin descripción del sistema)")).ToList();
    }

    /// <summary>Descripcion «xxx (COMn)» desde HKLM\SYSTEM\CurrentControlSet\Enum (solo lectura de nombres).</summary>
    private static Dictionary<string, string> FriendlyNames()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum");
            if (root == null) return map;
            foreach (var bus in root.GetSubKeyNames())
            {
                using var b = root.OpenSubKey(bus); if (b == null) continue;
                foreach (var dev in b.GetSubKeyNames())
                {
                    using var d = b.OpenSubKey(dev); if (d == null) continue;
                    foreach (var inst in d.GetSubKeyNames())
                    {
                        using var i = d.OpenSubKey(inst); if (i == null) continue;
                        if (i.GetValue("FriendlyName") is string f && FriendlyRx.Match(f) is { Success: true } m) map[m.Groups[1].Value] = f;
                    }
                }
            }
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return map;
    }
}
