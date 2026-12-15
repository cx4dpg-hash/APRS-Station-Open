using System.Text.Json;
using AprsStation.Core.Model;

namespace AprsStation.Core.Storage;

/// <summary>Compatibilidad del archivo de perfil con versiones anteriores (reversion). Las versiones hasta la RC13 rechazan campos desconocidos, un digipetidor activo con la transmision apagada y un perfil «digipeater» con TX
/// sin digipetidor activo. Por eso el ARCHIVO del perfil se escribe siempre en la forma que ellas admiten (digipeater apagado, sin campos nuevos) y lo que no cabe va a un complemento aparte
/// (<c>config\digipeater\&lt;id&gt;.json</c>) que ellas ignoran. El complemento solo se aplica si el archivo sigue como esta version lo dejo (mismo indicativo, funcion y seccion del digipeater): si una version anterior
/// los cambio, o el perfil se recreo, manda el archivo del perfil (digipeater apagado). La opcion de PSK Reporter va por la misma razon a su propio complemento (<c>config\psk-reporter\&lt;id&gt;.json</c>), ligado al
/// indicativo: el archivo del perfil no la lleva nunca, ni activada ni apagada.</summary>
internal static class ProfileCompat
{
    private sealed class Extra
    {
        public string Callsign { get; set; } = "";
        /// <summary>Huella de lo escrito en el archivo del perfil.</summary>
        public string Written { get; set; } = "";
        public StationRole Role { get; set; }
        public DigipeaterSettings Digipeater { get; set; } = new();
    }

    private static readonly JsonSerializerOptions Opts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } };

    private sealed class PskExtra
    {
        public string Callsign { get; set; } = "";
        public PskReporterSettings? PskReporter { get; set; }
    }

    public static string PathFor(AppPaths paths, string id) => Path.Combine(paths.Root, "config", "digipeater", id + ".json");

    public static string PskPathFor(AppPaths paths, string id) => Path.Combine(paths.Root, "config", "psk-reporter", id + ".json");

    /// <summary>Copia del perfil tal como debe quedar en su archivo.</summary>
    public static Profile ForFile(Profile p)
    {
        var f = ProfileSerializer.Deserialize(ProfileSerializer.Serialize(p)).Profile!;
        f.PskReporter = null;
        var d = f.Tx.Digipeater;
        f.Tx.Digipeater = new DigipeaterSettings { Enabled = false, Aliases = d.Aliases ?? new(), MaxPerMinute = d.MaxPerMinute };
        if (f.Role == StationRole.Digipeater && f.Tx.Enabled) f.Role = StationRole.BidirectionalStation;          // la version anterior no opera un perfil «digipeater» sin su motor activo
        return f;
    }

    private static string Mark(Profile file) => string.Join("|", file.Role, file.Tx.Digipeater.Enabled, string.Join(",", file.Tx.Digipeater.Aliases ?? new()), file.Tx.Digipeater.MaxPerMinute);

    /// <summary>Contenido del complemento del digipeater, o null si no hace falta.</summary>
    public static string? ExtraFor(Profile actual, Profile file)
    {
        var a = ProfileSerializer.Deserialize(ProfileSerializer.Serialize(actual)).Profile!; a.PskReporter = null;
        return ProfileSerializer.Serialize(a) == ProfileSerializer.Serialize(file) ? null
            : JsonSerializer.Serialize(new Extra { Callsign = file.Station.FullCallsign, Written = Mark(file), Role = actual.Role, Digipeater = actual.Tx.Digipeater }, Opts) + "\n";
    }

    /// <summary>Contenido del complemento de PSK Reporter, o null si el perfil nunca lo activo.</summary>
    public static string? PskFor(Profile actual) => actual.PskReporter == null ? null
        : JsonSerializer.Serialize(new PskExtra { Callsign = actual.Station.FullCallsign, PskReporter = actual.PskReporter }, Opts) + "\n";

    /// <summary>Aplica los complementos sobre lo leido del archivo. Un complemento ilegible o que no corresponde se ignora.</summary>
    public static void Apply(AppPaths paths, string id, Profile p)
    {
        ApplyDigipeater(paths, id, p);
        ApplyPsk(paths, id, p);
    }

    private static void ApplyPsk(AppPaths paths, string id, Profile p)
    {
        try
        {
            var path = PskPathFor(paths, id);
            if (p.PskReporter != null || p.Station == null || !File.Exists(path)) return;
            var x = JsonSerializer.Deserialize<PskExtra>(File.ReadAllText(path), Opts);
            if (x?.PskReporter != null && x.Callsign == p.Station.FullCallsign) p.PskReporter = x.PskReporter;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { }
    }

    private static void ApplyDigipeater(AppPaths paths, string id, Profile p)
    {
        try
        {
            var path = PathFor(paths, id);
            if (p.Tx?.Digipeater == null || p.Station == null || !File.Exists(path)) return;
            var x = JsonSerializer.Deserialize<Extra>(File.ReadAllText(path), Opts);
            if (x?.Digipeater == null || x.Callsign != p.Station.FullCallsign || x.Written != Mark(p)) return;
            p.Role = x.Role; p.Tx.Digipeater = x.Digipeater;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { }
    }
}
