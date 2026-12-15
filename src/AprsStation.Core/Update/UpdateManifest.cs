using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AprsStation.Core.Update;

/// <summary>Un archivo descargable de una version: direccion HTTPS, tamano y SHA-256 (hexadecimal en minusculas). Todo esto va FIRMADO dentro del manifiesto.</summary>
/// <summary>Un archivo descargable de una version. Si <see cref="Entry"/> no esta vacio, el archivo es un ZIP que contiene UN instalador con ese nombre (Firebase Hosting en plan gratuito no admite ejecutables):
/// la descarga se verifica contra <see cref="Size"/> y <see cref="Sha256"/> (del ZIP) y el instalador extraido contra <see cref="EntrySize"/> y <see cref="EntrySha256"/>; todo va firmado.</summary>
public sealed record UpdateArtifact(string Kind, string Url, long Size, string Sha256, string Entry = "", long EntrySize = 0, string EntrySha256 = "")
{
    /// <summary>Tamano y SHA-256 del archivo que se entrega al actualizador (el instalador extraido, o el propio archivo si no va en ZIP).</summary>
    public long FinalSize => Entry.Length > 0 ? EntrySize : Size;
    public string FinalSha256 => Entry.Length > 0 ? EntrySha256 : Sha256;
}

/// <summary>Manifiesto <c>latest.json</c> del canal de actualizaciones. La firma (ECDSA P-256 / SHA-256, formato IEEE P1363 en base64) cubre el TEXTO CANONICO de <see cref="Canonical"/>, no el JSON tal cual:
/// el orden de los campos o los espacios no pueden alterar lo firmado, y cualquier cambio de version, notas o de la direccion, tamano o hash de un instalador invalida la firma.
/// La clave privada NO esta en el repositorio ni en Firebase: solo la clave publica viaja en la aplicacion (<see cref="UpdateKeys"/>).</summary>
public sealed record UpdateManifest(string App, string Version, string PubDate, string Notes, IReadOnlyList<UpdateArtifact> Artifacts, string KeyId, string Signature)
{
    public const string Platform = "windows-x64";
    public const string Schema = "APRS-STATION-UPDATE-1";

    /// <summary>Texto exacto que se firma. Sin dependencia de cultura ni de saltos de linea del sistema.</summary>
    public string Canonical()
    {
        var sb = new StringBuilder();
        sb.Append(Schema).Append('\n').Append("app=").Append(App).Append('\n').Append("version=").Append(Version).Append('\n').Append("pub_date=").Append(PubDate).Append('\n')
          .Append("notes_sha256=").Append(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Notes))).ToLowerInvariant());
        foreach (var a in Artifacts.OrderBy(x => x.Kind, StringComparer.Ordinal))
            sb.Append('\n').Append(Platform).Append('.').Append(a.Kind).Append('=').Append(a.Url).Append('|').Append(a.Size.ToString(CultureInfo.InvariantCulture)).Append('|').Append(a.Sha256.ToLowerInvariant());
        foreach (var a in Artifacts.Where(x => x.Entry.Length > 0).OrderBy(x => x.Kind, StringComparer.Ordinal))
            sb.Append('\n').Append(Platform).Append('.').Append(a.Kind).Append(".entry=").Append(a.Entry).Append('|').Append(a.EntrySize.ToString(CultureInfo.InvariantCulture)).Append('|').Append(a.EntrySha256.ToLowerInvariant());
        return sb.ToString();
    }

    public UpdateArtifact? Find(string kind) => Artifacts.FirstOrDefault(a => a.Kind == kind);

    public string ToJson()
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject(); w.WriteNumber("schema", 1); w.WriteString("app", App); w.WriteString("version", Version); w.WriteString("pub_date", PubDate); w.WriteString("notes", Notes);
            w.WriteStartObject("platforms"); w.WriteStartObject(Platform);
            foreach (var a in Artifacts.OrderBy(x => x.Kind, StringComparer.Ordinal)) { w.WriteStartObject(a.Kind); w.WriteString("url", a.Url); w.WriteNumber("size", a.Size); w.WriteString("sha256", a.Sha256.ToLowerInvariant()); if (a.Entry.Length > 0) { w.WriteString("entry", a.Entry); w.WriteNumber("entry_size", a.EntrySize); w.WriteString("entry_sha256", a.EntrySha256.ToLowerInvariant()); } w.WriteEndObject(); }
            w.WriteEndObject(); w.WriteEndObject();
            w.WriteString("key_id", KeyId); w.WriteString("signature", Signature); w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray()) + "\n";
    }

    /// <summary>Lee el manifiesto. null + motivo si el JSON o su estructura no son validos (no verifica la firma).</summary>
    public static UpdateManifest? Parse(string json, out string error)
    {
        error = "";
        try
        {
            using var d = JsonDocument.Parse(json); var r = d.RootElement;
            if (r.ValueKind != JsonValueKind.Object) { error = "el manifiesto no es un objeto JSON"; return null; }
            string S(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : throw new FormatException("falta «" + n + "»");
            if (!r.TryGetProperty("schema", out var sc) || sc.ValueKind != JsonValueKind.Number || sc.GetInt32() != 1) { error = "esquema de manifiesto no soportado"; return null; }
            string app = S(r, "app"), ver = S(r, "version"), pub = S(r, "pub_date"), notes = S(r, "notes"), kid = S(r, "key_id"), sig = S(r, "signature");
            if (UpdateVersion.Parse(ver) == null) { error = "version no valida: «" + ver + "»"; return null; }
            if (!r.TryGetProperty("platforms", out var pl) || pl.ValueKind != JsonValueKind.Object || !pl.TryGetProperty(Platform, out var w) || w.ValueKind != JsonValueKind.Object) { error = "sin paquetes para " + Platform; return null; }
            var list = new List<UpdateArtifact>();
            foreach (var p in w.EnumerateObject())
            {
                var e = p.Value; if (e.ValueKind != JsonValueKind.Object) throw new FormatException("paquete «" + p.Name + "» no valido");
                long size = e.TryGetProperty("size", out var sz) && sz.ValueKind == JsonValueKind.Number ? sz.GetInt64() : throw new FormatException("falta el tamano de «" + p.Name + "»");
                string sha = S(e, "sha256").ToLowerInvariant();
                if (sha.Length != 64 || !sha.All(Uri.IsHexDigit)) throw new FormatException("SHA-256 no valido en «" + p.Name + "»");
                if (size < 1 || size > UpdateClient.MaxBytes) throw new FormatException("tamano no valido en «" + p.Name + "»");
                string entry = e.TryGetProperty("entry", out var en) && en.ValueKind == JsonValueKind.String ? en.GetString()! : ""; long esz = 0; string esha = "";
                if (entry.Length > 0)
                {
                    if (entry.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 || entry == "." || entry == "..") throw new FormatException("nombre de instalador no valido en «" + p.Name + "»");
                    esz = e.TryGetProperty("entry_size", out var es) && es.ValueKind == JsonValueKind.Number ? es.GetInt64() : throw new FormatException("falta el tamano del instalador en «" + p.Name + "»");
                    esha = S(e, "entry_sha256").ToLowerInvariant(); if (esha.Length != 64 || !esha.All(Uri.IsHexDigit)) throw new FormatException("SHA-256 del instalador no valido en «" + p.Name + "»");
                    if (esz < 1 || esz > UpdateClient.MaxBytes) throw new FormatException("tamano del instalador no valido en «" + p.Name + "»");
                }
                list.Add(new UpdateArtifact(p.Name, S(e, "url"), size, sha, entry, esz, esha));
            }
            if (list.Count == 0) { error = "el manifiesto no lista ningun paquete"; return null; }
            return new UpdateManifest(app, ver, pub, notes, list, kid, sig);
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException) { error = e.Message; return null; }
    }

    /// <summary>true si la firma es valida con la clave publica (SPKI DER) indicada.</summary>
    public bool Verify(byte[] spki)
    {
        try
        {
            byte[] sig = Convert.FromBase64String(Signature); using var k = ECDsa.Create(); k.ImportSubjectPublicKeyInfo(spki, out _);
            return k.VerifyData(Encoding.UTF8.GetBytes(Canonical()), sig, HashAlgorithmName.SHA256);
        }
        catch (Exception e) when (e is FormatException or CryptographicException or ArgumentException) { return false; }
    }

    /// <summary>Firma con una clave privada PKCS#8 (solo la usa la herramienta de publicacion, fuera de la aplicacion).</summary>
    public static string Sign(string canonical, byte[] pkcs8)
    {
        using var k = ECDsa.Create(); k.ImportPkcs8PrivateKey(pkcs8, out _);
        return Convert.ToBase64String(k.SignData(Encoding.UTF8.GetBytes(canonical), HashAlgorithmName.SHA256));
    }
}

/// <summary>Version «1.0.1-rc2» ordenable (numeros del nucleo, luego pre-version: «rc2» menor que «rc10» y que la version estable). El identificador tras «+» (commit) NO interviene en el orden.</summary>
public sealed class UpdateVersion : IComparable<UpdateVersion>
{
    public int[] Core { get; }
    public string[] Pre { get; }
    public string Text { get; }
    private UpdateVersion(int[] core, string[] pre, string text) { Core = core; Pre = pre; Text = text; }

    public static UpdateVersion? Parse(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        int plus = s.IndexOf('+'); var main = plus < 0 ? s : s.Substring(0, plus); int dash = main.IndexOf('-');
        var core = dash < 0 ? main : main.Substring(0, dash); var pre = dash < 0 ? "" : main.Substring(dash + 1);
        var parts = core.Split('.'); if (parts.Length < 2 || parts.Length > 4) return null;
        var nums = new int[parts.Length]; for (int i = 0; i < parts.Length; i++) if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out nums[i])) return null;
        var ids = pre.Length == 0 ? Array.Empty<string>() : pre.Split('.');
        if (ids.Any(x => x.Length == 0 || !x.All(c => char.IsAsciiLetterOrDigit(c)))) return null;
        return new UpdateVersion(nums, ids, main);
    }

    public int CompareTo(UpdateVersion? o)
    {
        if (o == null) return 1;
        for (int i = 0; i < Math.Max(Core.Length, o.Core.Length); i++) { int a = i < Core.Length ? Core[i] : 0, b = i < o.Core.Length ? o.Core[i] : 0; if (a != b) return a.CompareTo(b); }
        if (Pre.Length == 0 && o.Pre.Length == 0) return 0; if (Pre.Length == 0) return 1; if (o.Pre.Length == 0) return -1;      // la estable es posterior a cualquier pre-version
        for (int i = 0; i < Math.Min(Pre.Length, o.Pre.Length); i++) { int c = CompareId(Pre[i], o.Pre[i]); if (c != 0) return c; }
        return Pre.Length.CompareTo(o.Pre.Length);
    }

    /// <summary>«rc2» se separa en (rc, 2): letras primero y luego el numero (rc2 menor que rc10).</summary>
    private static int CompareId(string a, string b)
    {
        static (string L, long N) Split(string s) { int i = 0; while (i < s.Length && !char.IsAsciiDigit(s[i])) i++; return (s.Substring(0, i), i < s.Length && long.TryParse(s.Substring(i), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : -1); }
        var (la, na) = Split(a); var (lb, nb) = Split(b); int c = string.CompareOrdinal(la, lb); return c != 0 ? c : na.CompareTo(nb);
    }

    public static bool IsNewer(string candidate, string current) { var c = Parse(candidate); var n = Parse(current); return c != null && n != null && c.CompareTo(n) > 0; }
    public override string ToString() => Text;
}
