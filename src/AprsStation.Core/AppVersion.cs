using System.Reflection;

namespace AprsStation.Core;

/// <summary>Version de ESTA compilacion, leida del propio binario (su fuente unica es <c>Directory.Build.props</c>: VersionPrefix + VersionSuffix). Formato: <c>1.0.0-test2+a183d27abc</c>
/// (version de desarrollo «+» identificador de la compilacion: commit y «-dirty» si habia cambios sin confirmar). No hay ninguna otra cadena de version en el programa.</summary>
public static class AppVersion
{
    /// <summary>Version completa con el identificador de la compilacion, p. ej. «1.0.0-test2+a183d27abc».</summary>
    public static string Full { get; } = Of(typeof(AppVersion).Assembly);

    /// <summary>Solo la version («1.0.0-test2»).</summary>
    public static string Number => Split(Full).Number;

    /// <summary>Solo el identificador de la compilacion («a183d27abc»); vacio si el binario no lo lleva.</summary>
    public static string Build => Split(Full).Build;

    /// <summary>true mientras la version lleve sufijo de pre-version («-test2»): nunca es una version estable.</summary>
    public static bool IsDevelopment => Number.Contains('-');

    /// <summary>Nombre del producto tal como lo ve el usuario (ventana, accesos directos, Windows). Carpetas y claves internas no cambian.</summary>
    public const string Product = "APRS Station 2.0";

    /// <summary>Version legible, sin identificador de compilacion: «2.0.0 · candidata 5», «2.0.0 (definitiva)», «2.0.0 · alfa 3».</summary>
    public static string Label(string full)
    {
        var n = Split(full).Number; int dash = n.IndexOf('-');
        if (dash < 0) return n + " (definitiva)";
        var core = n.Substring(0, dash); var pre = n.Substring(dash + 1);
        foreach (var (key, name) in new[] { ("rc", "candidata"), ("alpha", "alfa"), ("beta", "beta"), ("test", "prueba") })
            if (pre.StartsWith(key, StringComparison.Ordinal) && int.TryParse(pre.Substring(key.Length).TrimStart('.'), out var i)) return core + " · " + name + " " + i;
        return core + " · " + pre;
    }

    public static string Of(Assembly a) => a.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? a.GetName().Version?.ToString() ?? "desconocida";

    public static (string Number, string Build) Split(string full) { int i = full.IndexOf('+'); return i < 0 ? (full, "") : (full.Substring(0, i), full.Substring(i + 1)); }
}
