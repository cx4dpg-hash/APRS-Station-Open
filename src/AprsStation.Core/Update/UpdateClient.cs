using System.Security.Cryptography;

namespace AprsStation.Core.Update;

public enum UpdateOutcome { UpToDate, Available, NetworkError, InvalidManifest, BadSignature, NoPackage, InstalledNewer, SameNumberOtherBuild }

/// <summary>Resultado de consultar el canal. <see cref="Manifest"/> solo viene con firma VALIDA (Available, UpToDate, InstalledNewer o SameNumberOtherBuild).</summary>
public sealed record UpdateCheck(UpdateOutcome Outcome, string Current, UpdateManifest? Manifest, string Detail)
{
    public bool IsAvailable => Outcome == UpdateOutcome.Available;
    /// <summary>true cuando no se pudo saber que hay en el canal (o no es de fiar).</summary>
    public bool IsFailure => Outcome is UpdateOutcome.NetworkError or UpdateOutcome.InvalidManifest or UpdateOutcome.BadSignature or UpdateOutcome.NoPackage;
    /// <summary>Texto para el operador: distingue version nueva, misma version, instalada mas nueva que la del canal, y los fallos. Nunca llama «la misma» a dos versiones distintas.</summary>
    public string Describe()
    {
        string mine = AppVersion.Label(Current), theirs = Manifest != null ? AppVersion.Label(Manifest.Version) : "";
        return Outcome switch
        {
            UpdateOutcome.Available => "Hay una versión nueva en el canal: " + theirs + ". Instalada: " + mine + ".",
            UpdateOutcome.UpToDate => "Está al día: la versión instalada (" + mine + ") es la que ofrece el canal de actualizaciones.",
            UpdateOutcome.InstalledNewer => "La versión instalada (" + mine + ") es más nueva que la del canal de actualizaciones (" + theirs + "). No hay nada que instalar y no se ofrece volver a una versión anterior.",
            UpdateOutcome.SameNumberOtherBuild => "La versión instalada y la del canal tienen el mismo número (" + mine + ") pero son compilaciones distintas. No se instala nada.",
            UpdateOutcome.NetworkError => "No se pudo consultar el canal de actualizaciones, así que no se sabe si hay una versión nueva: " + Detail,
            UpdateOutcome.InvalidManifest => "El manifiesto del canal no es válido: " + Detail,
            UpdateOutcome.BadSignature => "La firma del manifiesto NO es válida: no se confía en esa versión. " + Detail,
            _ => "La versión del canal no incluye un paquete utilizable: " + Detail
        };
    }
}

public sealed record UpdateDownload(bool Ok, string Path, string Detail);

/// <summary>Cliente del canal: consulta <c>latest.json</c>, verifica la FIRMA con la clave publica de la aplicacion y descarga el instalador comprobando tamano y SHA-256 contra los metadatos firmados.
/// No detiene nada: la instalacion la hace el actualizador local solo cuando el operador lo confirma. Una descarga o firma invalida nunca llega a tocar el iGate.</summary>
public sealed class UpdateClient
{
    public const string DefaultManifestUrl = "https://aprs-station-updates.web.app/latest.json";
    public const long MaxBytes = 600L * 1024 * 1024;
    public const long MaxManifestBytes = 256 * 1024;

    private readonly string _url, _current; private readonly Func<HttpMessageHandler>? _handler; private readonly bool _loopback; private readonly IReadOnlyDictionary<string, byte[]> _keys;

    /// <param name="allowLoopbackHttp">Solo pruebas aisladas: permite http://localhost. En produccion el canal exige HTTPS.</param>
    public UpdateClient(string manifestUrl, string currentVersion, Func<HttpMessageHandler>? handler = null, bool allowLoopbackHttp = false, IReadOnlyDictionary<string, byte[]>? keys = null)
    { _url = manifestUrl; _current = currentVersion; _handler = handler; _loopback = allowLoopbackHttp; _keys = keys ?? UpdateKeys.All; }

    private HttpClient NewClient() { var c = _handler != null ? new HttpClient(_handler(), true) : new HttpClient(AprsStation.Core.Safety.Isolation.Wrap(new SocketsHttpHandler { UseProxy = !AprsStation.Core.Safety.Isolation.Active })); c.Timeout = TimeSpan.FromSeconds(60); c.DefaultRequestHeaders.UserAgent.ParseAdd("APRSStation-Updater/1.0"); return c; }

    private bool UrlAllowed(string url, string? mustHost)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
        bool loop = _loopback && u.Scheme == Uri.UriSchemeHttp && (u.IsLoopback);
        if (u.Scheme != Uri.UriSchemeHttps && !loop) return false;
        return mustHost == null || string.Equals(u.Host, mustHost, StringComparison.OrdinalIgnoreCase);
    }

    public async Task<UpdateCheck> CheckAsync(CancellationToken ct = default)
    {
        if (!UrlAllowed(_url, null)) return new UpdateCheck(UpdateOutcome.NetworkError, _current, null, "la dirección del canal debe ser HTTPS");
        string body;
        try
        {
            using var http = NewClient(); using var resp = await http.GetAsync(_url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return new UpdateCheck(UpdateOutcome.NetworkError, _current, null, "el servidor respondió " + (int)resp.StatusCode);
            if (resp.Content.Headers.ContentLength > MaxManifestBytes) return new UpdateCheck(UpdateOutcome.InvalidManifest, _current, null, "manifiesto demasiado grande");
            var buf = new MemoryStream(); using (var s = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false)) { var b = new byte[8192]; int n; while ((n = await s.ReadAsync(b, ct).ConfigureAwait(false)) > 0) { buf.Write(b, 0, n); if (buf.Length > MaxManifestBytes) return new UpdateCheck(UpdateOutcome.InvalidManifest, _current, null, "manifiesto demasiado grande"); } }
            body = System.Text.Encoding.UTF8.GetString(buf.ToArray());
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or OperationCanceledException) { return new UpdateCheck(UpdateOutcome.NetworkError, _current, null, e is OperationCanceledException or TaskCanceledException ? "tiempo de espera agotado" : e.Message); }
        var m = UpdateManifest.Parse(body, out var err);
        if (m == null) return new UpdateCheck(UpdateOutcome.InvalidManifest, _current, null, err);
        if (!_keys.TryGetValue(m.KeyId, out var spki)) return new UpdateCheck(UpdateOutcome.BadSignature, _current, null, "clave de firma desconocida (" + m.KeyId + ")");
        if (!m.Verify(spki)) return new UpdateCheck(UpdateOutcome.BadSignature, _current, null, "no coincide con la clave pública de APRS Station");
        if (!string.Equals(m.App, "APRS Station", StringComparison.Ordinal)) return new UpdateCheck(UpdateOutcome.InvalidManifest, _current, null, "el manifiesto es de otra aplicación («" + m.App + "»)");
        var published = UpdateVersion.Parse(m.Version); var installed = UpdateVersion.Parse(_current);
        if (published == null || installed == null) return new UpdateCheck(UpdateOutcome.InvalidManifest, _current, null, "no se pueden comparar las versiones («" + _current + "» y «" + m.Version + "»)");
        int order = published.CompareTo(installed);
        if (order < 0) return new UpdateCheck(UpdateOutcome.InstalledNewer, _current, m, "");
        if (order == 0) { string a0 = AppVersion.Split(_current).Build, b0 = AppVersion.Split(m.Version).Build; return new UpdateCheck(a0.Length > 0 && b0.Length > 0 && a0 != b0 ? UpdateOutcome.SameNumberOtherBuild : UpdateOutcome.UpToDate, _current, m, ""); }
        var host = new Uri(_url).Host;
        foreach (var a in m.Artifacts) if (!UrlAllowed(a.Url, host)) return new UpdateCheck(UpdateOutcome.NoPackage, _current, null, "la dirección del paquete «" + a.Kind + "» no es HTTPS del mismo servidor");
        return new UpdateCheck(UpdateOutcome.Available, _current, m, "");
    }

    /// <summary>Catalogo de versiones del canal (<c>versions.json</c> junto a <c>latest.json</c>). Si el canal no lo publica, se informa y no es un error.</summary>
    public async Task<Catalog> CatalogAsync(CancellationToken ct = default)
    {
        Catalog No(string why) => new(false, why, Array.Empty<CatalogEntry>());
        if (!Uri.TryCreate(_url, UriKind.Absolute, out var baseUri)) return No("La dirección del canal no es válida.");
        var url = new Uri(baseUri, VersionCatalog.FileName);
        if (!UrlAllowed(url.ToString(), null)) return No("La dirección del canal debe ser HTTPS.");
        string body;
        try
        {
            using var http = NewClient(); using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return No("El canal todavía no publica versiones anteriores.");
            if (!resp.IsSuccessStatusCode) return No("El servidor respondió " + (int)resp.StatusCode + ".");
            var buf = new MemoryStream();
            using (var s = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            {
                var b = new byte[8192]; int n;
                while ((n = await s.ReadAsync(b, ct).ConfigureAwait(false)) > 0) { buf.Write(b, 0, n); if (buf.Length > MaxManifestBytes * 20) return No("El catálogo es demasiado grande."); }
            }
            body = System.Text.Encoding.UTF8.GetString(buf.ToArray());
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or OperationCanceledException) { return No("No se pudo consultar el catálogo de versiones."); }
        var list = VersionCatalog.Parse(body, _keys, out var rejected, out var error);
        if (error.Length > 0) return No("Catálogo no válido: " + error);
        var entries = list.Where(m => m.Artifacts.All(a => UrlAllowed(a.Url, baseUri.Host))).Select(m => { var (rel, why) = VersionCatalog.Compare(m.Version, _current); return new CatalogEntry(m, rel, why); }).ToList();
        int bad = rejected + (list.Count - entries.Count);
        return new Catalog(true, entries.Count + " versiones en el canal." + (bad > 0 ? " " + bad + " se descartaron por firma o dirección no válida." : ""), entries);
    }

    /// <summary>Convierte una entrada instalable del catalogo en una comprobacion descargable (la firma ya se verifico al leerlo).</summary>
    public UpdateCheck Select(CatalogEntry e) => e.CanInstall ? new UpdateCheck(UpdateOutcome.Available, _current, e.Manifest, e.Reason) : new UpdateCheck(UpdateOutcome.NoPackage, _current, null, e.Reason);

    /// <summary>Descarga el paquete <paramref name="kind"/> («setup» o «portable») a <paramref name="dir"/>, comprueba tamano y SHA-256 firmados y solo entonces lo deja con su nombre final. Con cualquier discrepancia borra lo descargado.</summary>
    public async Task<UpdateDownload> DownloadAsync(UpdateCheck check, string kind, string dir, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (check.Manifest == null || check.Outcome != UpdateOutcome.Available) return new UpdateDownload(false, "", "no hay una versión nueva verificada");
        var a = check.Manifest.Find(kind); if (a == null) return new UpdateDownload(false, "", "el manifiesto no incluye el paquete «" + kind + "»");
        var host = new Uri(_url).Host; if (!UrlAllowed(a.Url, host)) return new UpdateDownload(false, "", "dirección del paquete no permitida");
        Directory.CreateDirectory(dir); var name = System.IO.Path.GetFileName(new Uri(a.Url).LocalPath); if (name.Length == 0 || name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0) return new UpdateDownload(false, "", "nombre de paquete no valido");
        var fin = System.IO.Path.Combine(dir, name); var part = fin + ".part";
        try
        {
            using var http = NewClient(); http.Timeout = TimeSpan.FromMinutes(30);
            using var resp = await http.GetAsync(a.Url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return new UpdateDownload(false, "", "el servidor respondió " + (int)resp.StatusCode + " al descargar");
            if (resp.RequestMessage?.RequestUri is { } fu && !UrlAllowed(fu.ToString(), host)) return new UpdateDownload(false, "", "la descarga fue redirigida a otro servidor");
            using var sha = SHA256.Create(); long total = 0;
            using (var s = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            using (var f = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var b = new byte[81920]; int n;
                while ((n = await s.ReadAsync(b, ct).ConfigureAwait(false)) > 0)
                {
                    total += n; if (total > a.Size) { f.Close(); TryDelete(part); return new UpdateDownload(false, "", "el archivo supera el tamaño firmado (" + a.Size + " bytes)"); }
                    sha.TransformBlock(b, 0, n, null, 0); f.Write(b, 0, n); progress?.Report(total / (double)a.Size);
                }
            }
            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            if (total != a.Size) { TryDelete(part); return new UpdateDownload(false, "", "tamaño distinto del firmado (" + total + " en vez de " + a.Size + " bytes)"); }
            var hex = Convert.ToHexString(sha.Hash!).ToLowerInvariant();
            if (hex != a.Sha256) { TryDelete(part); return new UpdateDownload(false, "", "el SHA-256 de lo descargado no coincide con el firmado"); }
            if (File.Exists(fin)) File.Delete(fin); File.Move(part, fin);
            if (a.Entry.Length == 0) return new UpdateDownload(true, fin, "tamaño y SHA-256 verificados contra el manifiesto firmado");
            var ex = ExtractEntry(fin, a, dir); TryDelete(fin);
            return ex.Ok ? new UpdateDownload(true, ex.Path, "ZIP y instalador (" + a.Entry + ") verificados por tamaño y SHA-256 contra el manifiesto firmado") : ex;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or OperationCanceledException or UnauthorizedAccessException)
        { TryDelete(part); return new UpdateDownload(false, "", "descarga interrumpida: " + (e is OperationCanceledException or TaskCanceledException ? "tiempo de espera agotado o cancelada" : e.Message)); }
    }

    /// <summary>Extrae del ZIP descargado el instalador firmado (nombre exacto, sin rutas; tamano declarado; SHA-256 firmado). Cualquier discrepancia lo borra todo.</summary>
    private static UpdateDownload ExtractEntry(string zip, UpdateArtifact a, string dir)
    {
        var fin = System.IO.Path.Combine(dir, a.Entry); var part = fin + ".part";
        try
        {
            using var z = System.IO.Compression.ZipFile.OpenRead(zip);
            var e = z.Entries.Where(x => x.FullName == a.Entry).ToList(); if (e.Count != 1) return new UpdateDownload(false, "", "el ZIP no contiene exactamente un «" + a.Entry + "»");
            if (e[0].Length != a.EntrySize) return new UpdateDownload(false, "", "el instalador dentro del ZIP no tiene el tamaño firmado");
            using var sha = SHA256.Create(); long total = 0;
            using (var s = e[0].Open()) using (var f = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var b = new byte[81920]; int n;
                while ((n = s.Read(b, 0, b.Length)) > 0) { total += n; if (total > a.EntrySize) { f.Close(); TryDelete(part); return new UpdateDownload(false, "", "el instalador supera el tamaño firmado"); } sha.TransformBlock(b, 0, n, null, 0); f.Write(b, 0, n); }
            }
            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            if (total != a.EntrySize || Convert.ToHexString(sha.Hash!).ToLowerInvariant() != a.EntrySha256) { TryDelete(part); return new UpdateDownload(false, "", "el instalador extraído no coincide con el SHA-256 firmado"); }
            if (File.Exists(fin)) File.Delete(fin); File.Move(part, fin);
            return new UpdateDownload(true, fin, "");
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { TryDelete(part); return new UpdateDownload(false, "", "no se pudo extraer el instalador: " + e.Message); }
    }

    /// <summary>Vuelve a comprobar el archivo que se va a instalar (el instalador extraido, o el propio archivo si no va en ZIP) justo antes de instalar, por si cambio en disco.</summary>
    public static bool VerifyFile(string path, UpdateArtifact a)
    {
        try { var fi = new FileInfo(path); if (!fi.Exists || fi.Length != a.FinalSize) return false; using var s = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant() == a.FinalSha256; }
        catch (IOException) { return false; }
    }

    private static void TryDelete(string p) { try { File.Delete(p); } catch (IOException) { } }
}
