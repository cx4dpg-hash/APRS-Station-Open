using System.Runtime.InteropServices;
using System.Text;

namespace AprsStation.Core.Generation;

/// <summary>Codificación de <c>dw.conf</c>. Dire Wolf lee el archivo como bytes y compara el nombre de <c>ADEVICE</c> con los nombres que Windows le da en la página de códigos ANSI del sistema
/// (<c>waveInGetDevCaps</c> ANSI): un nombre con acentos («Micrófono…») escrito en UTF-8 NO coincidiría con ningún dispositivo. Por eso, si el texto no es ASCII, se escribe en la página ANSI del
/// sistema y solo si se puede ida y vuelta sin pérdida; si no, se rechaza antes de lanzar Dire Wolf. Un archivo solo ASCII es idéntico en ambas codificaciones (no cambia nada para ASIO/UDP).</summary>
public static class DirewolfConfEncoding
{
    [DllImport("kernel32.dll")] private static extern uint GetACP();

    public static Encoding? Ansi()
    {
        try { System.Text.Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); return Encoding.GetEncoding((int)GetACP()); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException) { return null; }
    }

    /// <summary>Codificación con la que escribir <paramref name="text"/>. null + motivo si Dire Wolf no podría leerlo tal cual.</summary>
    public static Encoding? For(string text, out string? problem, Encoding? ansiOverride = null)
    {
        problem = null;
        if (text.All(c => c < 0x80)) return new UTF8Encoding(false);
        var a = ansiOverride ?? Ansi();
        if (a == null) { problem = "no se pudo determinar la página de códigos ANSI de Windows"; return null; }
        if (a.GetString(a.GetBytes(text)) != text) { problem = "contiene caracteres que la página de códigos ANSI del sistema (" + a.WebName + ") no puede representar"; return null; }
        return a;
    }

    /// <summary>Texto → bytes del archivo (ASCII/ANSI según corresponda). Lanza si no es representable (no debería ocurrir: el motor lo comprueba antes de arrancar).</summary>
    public static byte[] Bytes(string text, Encoding? ansiOverride = null)
    {
        var e = For(text, out var why, ansiOverride) ?? throw new InvalidOperationException("dw.conf no se puede escribir para Dire Wolf: " + why);
        return e.GetBytes(text);
    }
}
