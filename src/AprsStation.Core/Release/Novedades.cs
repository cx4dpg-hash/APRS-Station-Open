using System.Text;
using System.Text.Json;
using AprsStation.Core.Update;

namespace AprsStation.Core.Release;

/// <summary>Una version y lo que trae, en lenguaje de usuario.</summary>
public sealed record ReleaseNote(string Version, string Date, string Summary, string[] Changes, string[] Fixes);

/// <summary>Historial de cambios. Fuente unica: <c>Release\novedades.json</c> (incrustado), de la version mas nueva a la mas vieja.</summary>
public static class Novedades
{
    private sealed record Doc(ReleaseNote[] Versions, string[] Features);
    private static readonly Doc Data = Load();

    public static IReadOnlyList<ReleaseNote> All => Data.Versions;
    /// <summary>Lo que ofrece la linea 2.0 instalada, independientemente de la candidata.</summary>
    public static IReadOnlyList<string> Features => Data.Features;

    private static Doc Load()
    {
        using var s = typeof(Novedades).Assembly.GetManifestResourceStream("novedades.json") ?? throw new InvalidOperationException("falta novedades.json en el binario");
        return Parse(s);
    }

    /// <summary>Lee el documento. «changes» y «fixes» son OPCIONALES en cada version: una entrada sin alguno queda con la lista vacia (desde la rc29 faltaba «fixes» y la pantalla de Actualizaciones no abria).</summary>
    private static Doc Parse(Stream s)
    {
        var d = JsonSerializer.Deserialize<Doc>(s, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? throw new InvalidOperationException("novedades.json vacio");
        return new Doc((d.Versions ?? Array.Empty<ReleaseNote>()).Select(v => v with { Version = v.Version ?? "", Date = v.Date ?? "", Summary = v.Summary ?? "", Changes = v.Changes ?? Array.Empty<string>(), Fixes = v.Fixes ?? Array.Empty<string>() }).ToArray(), d.Features ?? Array.Empty<string>());
    }

    /// <summary>Versiones de un documento dado (para las pruebas).</summary>
    public static IReadOnlyList<ReleaseNote> Read(string json) { using var s = new MemoryStream(Encoding.UTF8.GetBytes(json)); return Parse(s).Versions; }

    /// <summary>Texto para el usuario: funciones disponibles y cambios de la version <paramref name="installed"/> y de las anteriores (nunca de las posteriores).</summary>
    public static string Text(string installed)
    {
        var sb = new StringBuilder();
        sb.Append("Versión instalada: ").Append(AppVersion.Label(installed)).Append("\n\nQUÉ INCLUYE\n");
        foreach (var f in Data.Features) sb.Append("• ").Append(f).Append('\n');
        foreach (var v in Data.Versions)
        {
            if (UpdateVersion.IsNewer(v.Version, installed)) continue;
            sb.Append('\n').Append(AppVersion.Label(v.Version).ToUpperInvariant().Replace("CANDIDATA", "candidata").Replace("ALFA", "alfa")).Append("  (").Append(v.Date).Append(")\n").Append(v.Summary).Append('\n');
            if (v.Changes.Length > 0) { sb.Append("Novedades:\n"); foreach (var c in v.Changes) sb.Append("• ").Append(c).Append('\n'); }
            if (v.Fixes.Length > 0) { sb.Append("Correcciones:\n"); foreach (var c in v.Fixes) sb.Append("• ").Append(c).Append('\n'); }
        }
        return sb.ToString();
    }
}
