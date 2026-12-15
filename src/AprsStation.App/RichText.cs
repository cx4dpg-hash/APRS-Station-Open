// Texto con enlaces para las burbujas de Mensajes y el detalle del Libro de guardia: reparte el texto en lineas SIN recortar nada (las palabras muy largas y las URL se parten por caracteres), marca los enlaces http/https
// y resuelve el clic. Abrir un enlace es siempre una accion explicita del operador, con la direccion completa a la vista y confirmacion; solo se admiten http y https (nunca file:, javascript:, mailto: ni otros).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using AprsStation.Core.Safety;

namespace AprsStation.App
{
    /// <summary>Un trozo de texto ya colocado: su rectangulo relativo al origen del bloque, el texto y, si es parte de un enlace, la URL completa.</summary>
    internal sealed class RichRun { public Rectangle R; public string Text = ""; public string Url = ""; }

    internal static class RichText
    {
        private static readonly Regex UrlRx = new Regex(@"https?://[^\s<>""']+", RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private const TextFormatFlags Flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        private static readonly char[] TrailPunct = { '.', ',', ';', ':', '!', '?', ')', ']', '}', '»' };

        /// <summary>Trozos del texto: (texto, esEnlace). La puntuacion final pegada a una URL («…/qsl.jpg.») no forma parte del enlace.</summary>
        public static List<(string Text, bool Link)> Split(string text)
        {
            var l = new List<(string, bool)>(); text = text ?? ""; int pos = 0;
            foreach (Match m in UrlRx.Matches(text))
            {
                string u = m.Value.TrimEnd(TrailPunct); if (u.Length <= "https://".Length) continue;
                if (m.Index > pos) l.Add((text.Substring(pos, m.Index - pos), false));
                l.Add((u, true)); pos = m.Index + u.Length;
            }
            if (pos < text.Length) l.Add((text.Substring(pos), false));
            return l;
        }

        /// <summary>Todas las URL http/https del texto, sin repetir y en orden de aparicion.</summary>
        public static List<string> Urls(string text) { return Split(text).Where(p => p.Link).Select(p => p.Text).Distinct().ToList(); }

        private static int W(string s, Font f) { if (s.Length == 0) return 0; return TextRenderer.MeasureText("|" + s + "|", f, new Size(int.MaxValue, 0), Flags).Width - TextRenderer.MeasureText("||", f, new Size(int.MaxValue, 0), Flags).Width; }

        /// <summary>Reparte el texto en trozos colocados dentro de <paramref name="width"/>. Devuelve la altura total. Nada se omite: lo que no cabe en una linea pasa a la siguiente, aunque haya que partir una palabra.</summary>
        public static List<RichRun> Layout(string text, Font f, int width, out int height)
        {
            var runs = new List<RichRun>(); int lh = TextRenderer.MeasureText("Ag", f, new Size(int.MaxValue, 0), Flags).Height, x = 0, y = 0; width = Math.Max(width, 20);
            Action newline = () => { x = 0; y += lh + 1; };
            foreach (var part in Split(text))
            {
                string url = part.Link ? part.Text : "";
                foreach (var tok in Tokens(part.Text))
                {
                    if (tok == "\n") { newline(); continue; }
                    string t = tok; bool space = t.Length > 0 && t.All(c => c == ' ');
                    if (space && x == 0) continue;                                 // sin espacios al inicio de una linea
                    int w = W(t, f);
                    if (x > 0 && x + w > width && !space) newline();
                    if (space && x + w > width) { newline(); continue; }
                    while (!space && w > width)                                      // palabra o URL mas ancha que la burbuja: se parte por caracteres
                    {
                        int n = t.Length; while (n > 1 && W(t.Substring(0, n), f) > width) n--;
                        string head = t.Substring(0, n); runs.Add(new RichRun { R = new Rectangle(x, y, W(head, f), lh), Text = head, Url = url }); t = t.Substring(n); newline(); w = W(t, f);
                    }
                    if (t.Length > 0) { runs.Add(new RichRun { R = new Rectangle(x, y, w, lh), Text = t, Url = url }); x += w; }
                }
            }
            height = y + lh; return runs;
        }

        private static IEnumerable<string> Tokens(string s)
        {
            var sb = new System.Text.StringBuilder(); bool? sp = null;
            foreach (char c in (s ?? "").Replace("\r\n", "\n").Replace('\r', '\n'))
            {
                if (c == '\n') { if (sb.Length > 0) { yield return sb.ToString(); sb.Clear(); } sp = null; yield return "\n"; continue; }
                bool isSp = c == ' ' || c == '\t';
                if (sp.HasValue && sp.Value != isSp && sb.Length > 0) { yield return sb.ToString(); sb.Clear(); }
                sp = isSp; sb.Append(c == '\t' ? ' ' : c);
            }
            if (sb.Length > 0) yield return sb.ToString();
        }

        public static void Draw(Graphics g, List<RichRun> runs, Point origin, Font f, Color color, Color link)
        {
            using (var uf = new Font(f, f.Style | FontStyle.Underline))
                foreach (var r in runs)
                {
                    var rc = new Rectangle(origin.X + r.R.X, origin.Y + r.R.Y, r.R.Width + 2, r.R.Height);
                    TextRenderer.DrawText(g, r.Text, r.Url.Length > 0 ? uf : f, rc, r.Url.Length > 0 ? link : color, Flags);
                }
        }

        /// <summary>URL bajo el punto <paramref name="p"/> (coordenadas del control) o vacio.</summary>
        public static string UrlAt(List<RichRun> runs, Point origin, Point p)
        {
            if (runs == null) return "";
            foreach (var r in runs) if (r.Url.Length > 0 && new Rectangle(origin.X + r.R.X, origin.Y + r.R.Y, r.R.Width, r.R.Height).Contains(p)) return r.Url;
            return "";
        }
    }

    /// <summary>Apertura segura y copia de enlaces. El navegador se invoca solo tras mostrar la direccion completa y recibir la confirmacion del operador; las pruebas sustituyen <see cref="Launch"/> y <see cref="Confirm"/>.</summary>
    internal static class LinkSafe
    {
        /// <summary>Hook de las pruebas: abre la URL (por defecto, el navegador predeterminado de Windows).</summary>
        public static Func<string, bool> Launch = u => { Isolation.RequireNoDevice("apertura del navegador"); Process.Start(new ProcessStartInfo(u) { UseShellExecute = true }); return true; };
        /// <summary>Hook de las pruebas: pide la confirmacion con la direccion completa.</summary>
        public static Func<IWin32Window, string, string, bool> Confirm = (owner, title, msg) => Ui.Confirm(owner, title, msg, "Abrir");
        public static Action<string> SetClipboard = s => Clipboard.SetText(s);

        /// <summary>true si es una direccion absoluta http/https, con servidor y sin usuario ni contrasena embebidos (los enlaces «user:pass@host» se usan para engañar sobre el destino real).</summary>
        public static bool IsSafe(string url, out Uri uri, out string reason)
        {
            uri = null; reason = "";
            if (string.IsNullOrWhiteSpace(url) || url.Any(c => c < 32 || c == 127)) { reason = "la dirección está vacía o tiene caracteres de control"; return false; }
            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u)) { reason = "no es una dirección válida"; return false; }
            if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) { reason = "solo se abren enlaces http y https"; return false; }
            if (string.IsNullOrEmpty(u.Host)) { reason = "falta el servidor"; return false; }
            if (u.UserInfo.Length > 0) { reason = "la dirección lleva usuario o contraseña incrustados"; return false; }
            uri = u; return true;
        }

        /// <summary>Texto de la confirmacion: servidor real (en ASCII, para ver los nombres internacionales tal como son) y la direccion completa.</summary>
        public static string Describe(Uri u)
        {
            string host = u.IdnHost; bool idn = host.IndexOf("xn--", StringComparison.OrdinalIgnoreCase) >= 0;
            return "Se abrirá en su navegador:\r\n\r\nServidor: " + host + (idn ? "  (nombre internacional: compruebe que sea el esperado)" : "") + (u.Scheme == Uri.UriSchemeHttp ? "\r\nConexión sin cifrar (http)." : "") + "\r\n\r\n" + u.AbsoluteUri;
        }

        /// <summary>Abre el enlace tras confirmar. Devuelve false si no es seguro, el operador cancela o el sistema no pudo abrirlo (en ese caso se informa y la direccion se puede copiar).</summary>
        public static bool Open(IWin32Window owner, string url)
        {
            if (!IsSafe(url, out var uri, out var why)) { Ui.Info(owner, "Enlace no abierto", "No se abrió: " + why + ".\r\n\r\n" + url); return false; }
            if (!Confirm(owner, "Abrir enlace", Describe(uri))) return false;
            try { return Launch(uri.AbsoluteUri); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException) { Ui.Info(owner, "Enlace no abierto", "Windows no pudo abrirlo: " + ex.Message + "\r\nPuede copiar la dirección desde el menú."); return false; }
        }

        public static bool Copy(string text) { try { SetClipboard(text ?? ""); return true; } catch (Exception) { return false; } }

        /// <summary>Agrega al menu las acciones de enlace y copia de un texto: «Abrir enlace…» y «Copiar enlace» por cada URL, y «Copiar el texto».</summary>
        public static void AddMenu(ContextMenuStrip mn, IWin32Window owner, string text)
        {
            foreach (var u in RichText.Urls(text).Take(4)) { string uu = u, shown = u.Length > 52 ? u.Substring(0, 49) + "…" : u; mn.Items.Add("Abrir enlace: " + shown, null, (s, e) => Open(owner, uu)); mn.Items.Add("Copiar enlace: " + shown, null, (s, e) => Copy(uu)); }
            mn.Items.Add("Copiar el texto", null, (s, e) => Copy(text));
        }
    }
}
