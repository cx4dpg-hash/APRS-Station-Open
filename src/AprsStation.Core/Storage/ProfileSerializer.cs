using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using AprsStation.Core.Model;
using AprsStation.Core.Validation;

namespace AprsStation.Core.Storage;

public static class ProfileSerializer
{
    private static readonly JsonSerializerOptions Opts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private static readonly Regex SecretKeyRx = new("pass(code|word)|secret|token|apikey|api_key|credential", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string Serialize(Profile p) => JsonSerializer.Serialize(p, Opts) + "\n";

    /// <summary>Lee un perfil. Rechaza JSON mal formado, campos desconocidos (erratas) y cualquier campo con aspecto de credencial.
    /// El perfil devuelto es null solo si no se pudo interpretar.</summary>
    public static (Profile? Profile, List<Issue> Issues) Deserialize(string json)
    {
        var issues = new List<Issue>();
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }); }
        catch (JsonException e) { issues.Add(new Issue(Severity.Error, "", "json", "JSON mal formado: " + e.Message)); return (null, issues); }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object) { issues.Add(new Issue(Severity.Error, "", "json", "La raiz debe ser un objeto.")); return (null, issues); }
            if (doc.RootElement.TryGetProperty("schemaVersion", out var sv) && sv.ValueKind == JsonValueKind.Number && sv.TryGetInt32(out var v) && v > Profile.CurrentSchemaVersion)
            {
                issues.Add(new Issue(Severity.Error, "schemaVersion", "schema", $"El perfil es de una version mas nueva ({v}); actualice la aplicacion."));
                return (null, issues);
            }
            CheckUnknown(doc.RootElement, typeof(Profile), "", issues);
        }
        try
        {
            var p = JsonSerializer.Deserialize<Profile>(json, Opts);
            if (p == null) issues.Add(new Issue(Severity.Error, "", "json", "Perfil vacio."));
            return (p, issues);
        }
        catch (JsonException e) { issues.Add(new Issue(Severity.Error, e.Path ?? "", "json", "Valor invalido: " + e.Message)); return (null, issues); }
    }

    private static string Camel(string n) => char.ToLowerInvariant(n[0]) + n.Substring(1);

    private static void CheckUnknown(JsonElement el, Type t, string path, List<Issue> issues)
    {
        if (el.ValueKind == JsonValueKind.Array)
        {
            var et = t.IsGenericType ? t.GetGenericArguments()[0] : null;
            int i = 0;
            foreach (var item in el.EnumerateArray()) { if (et != null && !IsLeaf(et)) CheckUnknown(item, et, $"{path}[{i}]", issues); i++; }
            return;
        }
        if (el.ValueKind != JsonValueKind.Object) return;
        var props = t.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanWrite).ToDictionary(p => Camel(p.Name), p => p);
        foreach (var jp in el.EnumerateObject())
        {
            var sub = path.Length == 0 ? jp.Name : path + "." + jp.Name;
            if (!props.TryGetValue(jp.Name, out var pi))
            {
                issues.Add(SecretKeyRx.IsMatch(jp.Name)
                    ? new Issue(Severity.Error, sub, "secretInProfile", "Los perfiles no pueden contener credenciales; use un nombre en aprsIs.secretRef y el almacen de secretos.")
                    : new Issue(Severity.Error, sub, "unknownField", "Campo desconocido."));
                continue;
            }
            var pt = Nullable.GetUnderlyingType(pi.PropertyType) ?? pi.PropertyType;
            if (!IsLeaf(pt)) CheckUnknown(jp.Value, pt, sub, issues);
        }
    }

    private static bool IsLeaf(Type t) => t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(DateTime) || t == typeof(decimal);
}
