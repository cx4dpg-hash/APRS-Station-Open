// Simulador LOCAL de la API de QRZ Logbook para las autopruebas (nunca habla con QRZ real): escucha solo en 127.0.0.1, modela STATUS, INSERT y FETCH segun
// https://www.qrz.com/docs/logbook/QRZLogbookAPI.html y permite inyectar fallos (corte de la conexion antes o despues de registrar el QSO). Guarda las peticiones recibidas para que las pruebas
// comprueben que INSERT se envia sin OPTION=REPLACE y que la clave solo viaja en el cuerpo del POST.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using AprsStation.Core.Logbook;

namespace AprsStation.App
{
    internal sealed class SimQrzServer : IDisposable
    {
        public enum Fault { None, DropAfterStore, DropBeforeStore }
        public sealed class Req { public string Action = "", Option = "", Adif = "", Path = "", UserAgent = ""; public bool KeyOk; public bool KeyInUrl; public bool Dropped; }

        public const string ValidKey = "SIM1-2345-ABCD-9876";
        public string BookCall = "CX1TEST";
        public readonly string Url;
        public readonly List<Req> Requests = new List<Req>();
        public readonly List<Dictionary<string, string>> Book = new List<Dictionary<string, string>>();
        public readonly HashSet<string> Confirmed = new HashSet<string>();
        public Fault NextInsert = Fault.None;
        public bool ReturnLogId = true;
        /// <summary>INSERT responde «LOGIDS=» (como el ejemplo de la guia de QRZ) en vez de «LOGID=».</summary>
        public bool PluralIds;
        /// <summary>Texto del motivo de un duplicado (la guia no lo documenta).</summary>
        public string DuplicateReason = "Unable to add QSO to database: duplicate";
        private readonly HttpListener _l = new HttpListener(); private readonly Thread _th; private long _next = 130877825; private readonly object _lk = new object(); private volatile bool _stop;

        public SimQrzServer()
        {
            var t = new TcpListener(IPAddress.Loopback, 0); t.Start(); int port = ((IPEndPoint)t.LocalEndpoint).Port; t.Stop();
            Url = "http://127.0.0.1:" + port + "/api"; _l.Prefixes.Add("http://127.0.0.1:" + port + "/"); _l.Start();
            _th = new Thread(Loop) { IsBackground = true, Name = "QrzSim" }; _th.Start();
        }

        public int Count(string action) { lock (_lk) return Requests.Count(r => r.Action == action); }
        public bool AnyReplace { get { lock (_lk) return Requests.Any(r => r.Option.IndexOf("REPLACE", StringComparison.OrdinalIgnoreCase) >= 0); } }
        public bool AnyKeyInUrl { get { lock (_lk) return Requests.Any(r => r.KeyInUrl); } }
        public int BookCount { get { lock (_lk) return Book.Count; } }
        public void Confirm(string logId) { lock (_lk) Confirmed.Add(logId); }

        private void Loop()
        {
            while (!_stop)
            {
                HttpListenerContext c; try { c = _l.GetContext(); } catch (Exception) { return; }
                try { Handle(c); } catch (Exception) { try { c.Response.Abort(); } catch (Exception) { } }
            }
        }

        private static Dictionary<string, string> Form(string body)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in body.Split('&')) { int i = p.IndexOf('='); if (i <= 0) continue; d[p.Substring(0, i)] = Uri.UnescapeDataString(p.Substring(i + 1).Replace('+', ' ')); }
            return d;
        }

        private static string Esc(string v) => Uri.EscapeDataString(v);
        private static string Dedup(Dictionary<string, string> r) { string G(string k) => r.TryGetValue(k, out var v) ? v.Trim() : ""; string t = G("time_on"); return (G("call") + "|" + G("qso_date") + "|" + (t.Length >= 4 ? t.Substring(0, 4) : t) + "|" + G("band") + "|" + G("mode")).ToUpperInvariant(); }

        private void Reply(HttpListenerContext c, string body) { var b = Encoding.UTF8.GetBytes(body); c.Response.ContentType = "text/plain"; c.Response.ContentLength64 = b.Length; c.Response.OutputStream.Write(b, 0, b.Length); c.Response.OutputStream.Close(); }

        private void Handle(HttpListenerContext c)
        {
            string body; using (var sr = new StreamReader(c.Request.InputStream, Encoding.UTF8)) body = sr.ReadToEnd();
            var f = Form(body); string Gf(string k) => f.TryGetValue(k, out var v) ? v : "";
            var req = new Req { Action = Gf("ACTION").ToUpperInvariant(), Option = Gf("OPTION"), Adif = Gf("ADIF"), Path = c.Request.Url.AbsolutePath, UserAgent = c.Request.UserAgent ?? "", KeyOk = Gf("KEY") == ValidKey, KeyInUrl = (c.Request.Url.Query ?? "").IndexOf("KEY", StringComparison.OrdinalIgnoreCase) >= 0 || (c.Request.Url.AbsolutePath ?? "").IndexOf(ValidKey, StringComparison.OrdinalIgnoreCase) >= 0 };
            lock (_lk) Requests.Add(req);
            if (c.Request.HttpMethod != "POST") { Reply(c, "RESULT=FAIL&REASON=POST required"); return; }
            if (string.IsNullOrWhiteSpace(req.UserAgent)) { Reply(c, "RESULT=FAIL&REASON=missing user agent"); return; }
            if (!req.KeyOk) { Reply(c, "RESULT=AUTH&REASON=invalid api key"); return; }
            lock (_lk)
            {
                switch (req.Action)
                {
                    case "STATUS":
                        Reply(c, "RESULT=OK&BOOKID=777&BOOK_NAME=" + Esc("Libro de prueba") + "&CALLSIGN=" + Esc(BookCall) + "&OWNER=" + Esc(BookCall) + "&COUNT=" + Book.Count + "&CONFIRMED=" + Confirmed.Count + "&START_DATE=2020-01-01&END_DATE=2030-12-31"); return;
                    case "INSERT":
                    {
                        var fault = NextInsert; NextInsert = Fault.None;
                        if (req.Option.IndexOf("REPLACE", StringComparison.OrdinalIgnoreCase) >= 0) { Reply(c, "RESULT=FAIL&REASON=REPLACE not allowed in this test"); return; }
                        var recs = Adif.Parse(req.Adif); if (recs.Count != 1) { Reply(c, "RESULT=FAIL&REASON=Unable to add QSO to database: expected one record"); return; }
                        var r = recs[0].ToDictionary(k => k.Key.ToLowerInvariant(), k => k.Value);
                        foreach (var need in new[] { "station_callsign", "call", "qso_date", "time_on", "band", "mode" }) if (!r.ContainsKey(need)) { Reply(c, "RESULT=FAIL&REASON=Unable to add QSO to database: missing " + need); return; }
                        if (!string.Equals(r["station_callsign"], BookCall, StringComparison.OrdinalIgnoreCase)) { Reply(c, "RESULT=FAIL&REASON=Unable to add QSO to database: wrong station_callsign " + r["station_callsign"] + " for this logbook"); return; }
                        if (Book.Any(b => Dedup(b) == Dedup(r))) { Reply(c, "RESULT=FAIL&REASON=" + Esc(DuplicateReason)); return; }
                        if (fault == Fault.DropBeforeStore) { req.Dropped = true; c.Response.Abort(); return; }
                        string id = (_next++).ToString(CultureInfo.InvariantCulture); r["app_qrzlog_logid"] = id; Book.Add(r);
                        if (fault == Fault.DropAfterStore) { req.Dropped = true; c.Response.Abort(); return; }                      // QRZ lo guardo pero la respuesta nunca llego
                        Reply(c, "RESULT=OK&COUNT=1" + (ReturnLogId ? (PluralIds ? "&LOGIDS=" : "&LOGID=") + id : "")); return;
                    }
                    case "FETCH":
                    {
                        var opt = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var kv in req.Option.Split(',')) { int i = kv.IndexOf(':'); if (i > 0) opt[kv.Substring(0, i)] = kv.Substring(i + 1); else if (kv.Length > 0) opt[kv] = ""; }
                        IEnumerable<Dictionary<string, string>> q = Book;
                        if (opt.TryGetValue("CALL", out var call)) q = q.Where(b => string.Equals(b["call"], call, StringComparison.OrdinalIgnoreCase));
                        if (opt.TryGetValue("BAND", out var band)) q = q.Where(b => string.Equals(b["band"], band, StringComparison.OrdinalIgnoreCase));
                        if (opt.TryGetValue("BETWEEN", out var bt)) { var p = bt.Split('+', ' '); if (p.Length == 2) q = q.Where(b => string.CompareOrdinal(b["qso_date"], p[0].Replace("-", "")) >= 0 && string.CompareOrdinal(b["qso_date"], p[1].Replace("-", "")) <= 0); }
                        if (opt.TryGetValue("LOGIDS", out var ids)) { var set = new HashSet<string>(ids.Split('+', ' ')); q = q.Where(b => set.Contains(b["app_qrzlog_logid"])); }
                        if (opt.TryGetValue("STATUS", out var st) && st.Equals("CONFIRMED", StringComparison.OrdinalIgnoreCase)) q = q.Where(b => Confirmed.Contains(b["app_qrzlog_logid"]));
                        var list = q.ToList();
                        if (list.Count == 0) { Reply(c, "RESULT=FAIL&REASON=no log entries found"); return; }
                        var sb = new StringBuilder(); foreach (var b in list) { foreach (var kv in b) sb.Append('<').Append(kv.Key).Append(':').Append(kv.Value.Length).Append('>').Append(kv.Value); sb.Append("<eor>\n"); }
                        Reply(c, "RESULT=OK&LOGIDS=" + string.Join(",", list.Select(b => b["app_qrzlog_logid"])) + "&COUNT=" + list.Count + "&ADIF=" + sb.ToString().Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")); return;
                    }
                    default: Reply(c, "RESULT=FAIL&REASON=unknown action"); return;
                }
            }
        }

        /// <summary>Guarda el «libro de QRZ» simulado en un archivo, para que otro proceso (la aplicacion reabierta) vea el mismo estado.</summary>
        public void SaveBook(string path)
        {
            lock (_lk)
            {
                var sb = new StringBuilder(); sb.Append("NEXT=").Append(_next.ToString(CultureInfo.InvariantCulture)).Append('\n').Append("CONFIRMED=").Append(string.Join(",", Confirmed)).Append('\n');
                foreach (var b in Book) { foreach (var kv in b) sb.Append('<').Append(kv.Key).Append(':').Append(kv.Value.Length).Append('>').Append(kv.Value); sb.Append("<eor>\n"); }
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            }
        }

        public void LoadBook(string path)
        {
            lock (_lk)
            {
                var txt = File.ReadAllText(path, Encoding.UTF8); var lines = txt.Split('\n');
                foreach (var l in lines.Take(2)) { if (l.StartsWith("NEXT=")) _next = long.Parse(l.Substring(5), CultureInfo.InvariantCulture); else if (l.StartsWith("CONFIRMED=")) foreach (var c in l.Substring(10).Split(',')) if (c.Trim().Length > 0) Confirmed.Add(c.Trim()); }
                Book.Clear(); foreach (var r in Adif.Parse(string.Join("\n", lines.Skip(2)))) Book.Add(r.ToDictionary(k => k.Key.ToLowerInvariant(), k => k.Value));
            }
        }

        public void Dispose() { _stop = true; try { _l.Stop(); _l.Close(); } catch (Exception) { } }
    }
}
