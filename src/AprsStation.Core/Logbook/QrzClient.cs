using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace AprsStation.Core.Logbook;

/// <summary>Transporte de la API de QRZ: recibe el cuerpo ya codificado (name=value&amp;...) y devuelve el cuerpo de la respuesta. Existe para poder simular QRZ en las pruebas; el real es <see cref="QrzHttpTransport"/>.</summary>
public interface IQrzTransport { Task<string> PostAsync(string formBody, CancellationToken ct); }

public static class QrzEndpoint
{
    public static readonly Uri Default = new("https://logbook.qrz.com/api");
    public const string TestUrlEnvVar = "APRSSTATION_QRZ_URL";

    /// <summary>Destino de la API. Siempre HTTPS a logbook.qrz.com. UNICA excepcion, para pruebas aisladas: la variable <c>APRSSTATION_QRZ_URL</c> con una direccion HTTP de este mismo equipo (localhost, 127.0.0.1 o ::1), de modo que
    /// la clave nunca sale de la maquina; cualquier otro valor se ignora.</summary>
    public static Uri Resolve()
    {
        var env = Environment.GetEnvironmentVariable(TestUrlEnvVar);
        if (!string.IsNullOrWhiteSpace(env) && Uri.TryCreate(env.Trim(), UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttp && u.IsLoopback) return u;
        return Default;
    }

    public static bool IsAllowed(Uri u) => u.Scheme == Uri.UriSchemeHttps || (u.Scheme == Uri.UriSchemeHttp && u.IsLoopback);
}

/// <summary>HTTPS real. Identificacion obligatoria de QRZ: «Aplicacion/version» (sin datos del operador). Sin redirecciones, tiempo limitado.</summary>
public sealed class QrzHttpTransport : IQrzTransport, IDisposable
{
    private readonly HttpClient _http; private readonly Uri _url;

    public QrzHttpTransport(Uri? url = null, string version = "1.0", TimeSpan? timeout = null)
    {
        _url = url ?? QrzEndpoint.Resolve();
        if (!QrzEndpoint.IsAllowed(_url)) throw new ArgumentException("QRZ solo se usa por HTTPS.", nameof(url));
        AprsStation.Core.Safety.Isolation.RequireNetwork(_url, "QRZ");
        _http = new HttpClient(AprsStation.Core.Safety.Isolation.Wrap(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = !AprsStation.Core.Safety.Isolation.Active })) { Timeout = timeout ?? TimeSpan.FromSeconds(30) };
        var v = new string((version ?? "1.0").Where(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '+').ToArray()); if (v.Length > 40) v = v.Substring(0, 40);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("AprsStation/" + (v.Length == 0 ? "1.0" : v));
    }

    public async Task<string> PostAsync(string formBody, CancellationToken ct)
    {
        using var content = new StringContent(formBody, Encoding.ASCII, "application/x-www-form-urlencoded");
        using var resp = await _http.PostAsync(_url, content, ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.Moved || resp.StatusCode == HttpStatusCode.Redirect) throw new HttpRequestException("QRZ respondio con una redireccion; no se sigue.");
        return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    public void Dispose() => _http.Dispose();
}

public enum QrzOutcome
{
    Ok,
    /// <summary>QRZ respondio y rechazo la operacion (RESULT=FAIL).</summary>
    Fail,
    /// <summary>La clave no tiene permiso o no es valida (RESULT=AUTH, o FAIL por clave).</summary>
    Auth,
    /// <summary>No se puede saber si QRZ lo recibio: error de red, corte, tiempo agotado o respuesta ilegible. Para INSERT significa «verificar con FETCH antes de reintentar».</summary>
    Uncertain,
    /// <summary>No se envio nada: falta la API Key.</summary>
    NotSent,
}

public sealed record QrzReply(QrzOutcome Outcome, string Result, string Reason, IReadOnlyDictionary<string, string> Fields)
{
    public bool Ok => Outcome == QrzOutcome.Ok;
    public string Get(string key) => Fields.TryGetValue(key, out var v) ? v : "";
    internal static QrzReply Of(QrzOutcome o, string reason) => new(o, "", reason, new Dictionary<string, string>());
}

public sealed record QrzBook(bool Ok, string Reason, string Callsign, string Owner, string BookId, string Name, string Count, string Confirmed)
{
    /// <summary>Indicativo al que sirve el libro (campo CALLSIGN de STATUS; si falta, OWNER).</summary>
    public string BookCall => Callsign.Length > 0 ? Callsign : Owner;
}

/// <summary>Cliente de la API de QRZ Logbook (https://www.qrz.com/docs/logbook/QRZLogbookAPI.html): STATUS, INSERT y FETCH, por POST y HTTPS. INSERT se envia SIEMPRE sin la opcion REPLACE (que sobrescribiria QSO
/// confirmados). La clave se pide en el momento de cada llamada y solo vive en el cuerpo de la peticion: no entra en direcciones, excepciones ni textos que se guarden (<see cref="Redact"/>).</summary>
public sealed class QrzClient
{
    private readonly IQrzTransport _t; private readonly Func<string?> _key;
    // forma de la clave de acceso de QRZ (4 grupos de 4 caracteres): se oculta en cualquier texto que salga de aqui
    private static readonly Regex KeyRx = new(@"[A-Za-z0-9]{4}(?:-[A-Za-z0-9]{4}){3}", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex SplitRx = new(@"&(?=[A-Z][A-Z0-9_]*=)", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public QrzClient(IQrzTransport transport, Func<string?> keyProvider) { _t = transport; _key = keyProvider; }

    public static bool KeyLooksValid(string? k) => !string.IsNullOrEmpty(k) && KeyRx.Match(k).Success && KeyRx.Match(k).Value.Length == k.Length;

    /// <summary>Quita la clave (la conocida y todo lo que tenga su forma) de un texto antes de mostrarlo o guardarlo.</summary>
    public string Redact(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var k = _key(); if (!string.IsNullOrEmpty(k)) s = s.Replace(k, "[clave]", StringComparison.OrdinalIgnoreCase);
        return KeyRx.Replace(s, "[clave]");
    }

    private static string Enc(string v) => Uri.EscapeDataString(v);

    private static IReadOnlyDictionary<string, string> ParseBody(string body)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in SplitRx.Split(body.Trim()))
        {
            int eq = part.IndexOf('='); if (eq <= 0) continue;
            string k = part.Substring(0, eq).Trim().ToUpperInvariant(), raw = part.Substring(eq + 1);
            string v = (k == "ADIF" && (raw.Contains('<') || raw.Contains("&lt;", StringComparison.OrdinalIgnoreCase))) ? raw : Uri.UnescapeDataString(raw.Replace('+', ' '));
            if (k == "ADIF" && v.Contains("&lt;", StringComparison.OrdinalIgnoreCase)) v = WebUtility.HtmlDecode(v);
            d[k] = v;
        }
        return d;
    }

    /// <summary>Una llamada a la API. Nunca lanza por red: un fallo de transporte devuelve <see cref="QrzOutcome.Uncertain"/> (el llamador decide: STATUS y FETCH se pueden repetir; INSERT se verifica antes de reintentar).</summary>
    public async Task<QrzReply> CallAsync(string action, IEnumerable<KeyValuePair<string, string>> args, CancellationToken ct = default)
    {
        var key = _key();
        if (string.IsNullOrEmpty(key)) return QrzReply.Of(QrzOutcome.NotSent, "no hay API Key de QRZ configurada");
        var sb = new StringBuilder("KEY=").Append(Enc(key)).Append("&ACTION=").Append(Enc(action));
        foreach (var kv in args) sb.Append('&').Append(Enc(kv.Key)).Append('=').Append(Enc(kv.Value));
        string body;
        try { body = await _t.PostAsync(sb.ToString(), ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return QrzReply.Of(QrzOutcome.Uncertain, "operacion cancelada"); }
        catch (Exception e) { return QrzReply.Of(QrzOutcome.Uncertain, Redact(Describe(e)).TrimEnd('.', ' ')); }
        var f = ParseBody(body ?? "");
        string result = f.TryGetValue("RESULT", out var r) ? r.Trim().ToUpperInvariant() : "", reason = f.TryGetValue("REASON", out var rs) ? Redact(rs) : "";
        if (result.Length == 0) return new QrzReply(QrzOutcome.Uncertain, "", "respuesta de QRZ ilegible", f);
        QrzOutcome o = result switch { "OK" => QrzOutcome.Ok, "REPLACE" => QrzOutcome.Ok, "AUTH" => QrzOutcome.Auth, _ => QrzOutcome.Fail };
        if (o == QrzOutcome.Fail && reason.IndexOf("invalid api key", StringComparison.OrdinalIgnoreCase) >= 0) o = QrzOutcome.Auth;
        return new QrzReply(o, result, reason, f);
    }

    private static string Describe(Exception e) => e switch
    {
        TaskCanceledException => "tiempo de espera agotado",
        HttpRequestException h when h.InnerException != null => "error de red: " + h.InnerException.Message,
        _ => "error de red: " + e.Message,
    };

    /// <summary>STATUS: informe del libro al que da acceso la clave.</summary>
    public async Task<QrzBook> StatusAsync(CancellationToken ct = default)
    {
        var r = await CallAsync("STATUS", Array.Empty<KeyValuePair<string, string>>(), ct).ConfigureAwait(false);
        if (!r.Ok) return new QrzBook(false, r.Outcome == QrzOutcome.Auth ? "QRZ no acepta la API Key" + (r.Reason.Length > 0 ? " (" + r.Reason + ")" : "") : r.Reason.Length > 0 ? r.Reason : "STATUS fallo", "", "", "", "", "", "");
        var f = new Dictionary<string, string>(r.Fields, StringComparer.OrdinalIgnoreCase);
        if (f.TryGetValue("DATA", out var data) && data.Contains('=')) foreach (var kv in ParseBody(data.Replace(",", "&"))) f.TryAdd(kv.Key, kv.Value);       // algunos informes traen los datos anidados en DATA
        string G(string k) => f.TryGetValue(k, out var v) ? v.Trim() : "";
        return new QrzBook(true, "", G("CALLSIGN"), G("OWNER"), G("BOOKID"), G("BOOK_NAME").Length > 0 ? G("BOOK_NAME") : G("NAME"), G("COUNT"), G("CONFIRMED"));
    }

    /// <summary>INSERT de un registro ADIF. NUNCA con OPTION=REPLACE.</summary>
    public Task<QrzReply> InsertAsync(string adif, CancellationToken ct = default)
        => CallAsync("INSERT", new[] { new KeyValuePair<string, string>("ADIF", adif) }, ct);

    /// <summary>FETCH con opciones «NOMBRE:valor» (se unen con coma; los valores multiples con «+»). Devuelve la respuesta y los registros ADIF.</summary>
    public async Task<(QrzReply Reply, List<Dictionary<string, string>> Records)> FetchAsync(IEnumerable<string> options, CancellationToken ct = default)
    {
        var r = await CallAsync("FETCH", new[] { new KeyValuePair<string, string>("OPTION", string.Join(",", options)) }, ct).ConfigureAwait(false);
        return (r, r.Ok ? Adif.Parse(r.Get("ADIF")) : new List<Dictionary<string, string>>());
    }
}
