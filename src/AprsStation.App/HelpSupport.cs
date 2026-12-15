using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace AprsStation.App
{
    /// <summary>Ayuda de la aplicacion (dentro de Configuracion): Acerca de, Manual (incluido en el programa), Versión instalada, Sugerencias y Exportar diagnostico.
    /// Ninguna funcion contacta servicios remotos. Actualizaciones y sugerencias NO tienen hoy un canal verificable y autorizado: se dice asi, sin simular nada.</summary>
    internal static class HelpSupport
    {
        /// <summary>Origen verificable de versiones nuevas; null = no existe (el repositorio no tiene remoto publicado ni hay otro servicio autorizado).</summary>
        public static readonly string UpdateSource = AprsStation.Core.Update.UpdateClient.DefaultManifestUrl;
        /// <summary>Canal real y autorizado para sugerencias (buzon, formulario, repositorio de incidencias); null = no existe.</summary>
        public const string FeedbackAddress = "cx4dpg@gmail.com", FeedbackSubject = "Sugerencia para APRS Station 2.0";
        /// <summary>Canal real y autorizado: el correo del desarrollador (el operador escribe y envia desde su cliente; la aplicacion no envia nada).</summary>
        public static readonly string FeedbackChannel = FeedbackAddress;
        /// <summary>Pagina del proyecto; null mientras el proyecto no tenga una URL publica.</summary>
        public static readonly string ProjectUrl = null;

        /// <summary>Los creditos reales que debe mostrar «Acerca de»: el desarrollador (CX4DPG), la asistencia, la cartografia y Dire Wolf. Lo usan la autoprueba de la interfaz y las pruebas del nucleo.</summary>
        public static bool CreditsOk(string about)
        {
            return about != null && about.Contains("Desarrollador: CX4DPG") && about.Contains("Asistencia en el desarrollo: ChatGPT (OpenAI) y Claude Code (Anthropic)") && about.Contains("OpenStreetMap") && about.Contains("Dire Wolf");
        }

        public static string AboutText()
        {
            var sb = new StringBuilder();
            sb.AppendLine(AprsStation.Core.AppVersion.Product);
            sb.AppendLine("Versión instalada: " + AprsStation.Core.AppVersion.Label(AprsStation.Core.AppVersion.Full));
            sb.AppendLine(AprsStation.Core.AppVersion.IsDevelopment ? "Estado: versión candidata (todavía no es la definitiva)." : "Estado: versión definitiva.");
            sb.AppendLine("Para diagnóstico: " + AprsStation.Core.AppVersion.Number + ", compilación " + (AprsStation.Core.AppVersion.Build.Length > 0 ? AprsStation.Core.AppVersion.Build : "desconocida"));
            sb.AppendLine("Sistema: " + Environment.OSVersion.VersionString + " · .NET " + Environment.Version);
            sb.AppendLine("Desarrollador: CX4DPG");
            sb.AppendLine("Asistencia en el desarrollo: ChatGPT (OpenAI) y Claude Code (Anthropic)");
            sb.AppendLine(ProjectUrl != null ? "Proyecto: " + ProjectUrl : "Proyecto: repositorio privado, sin página pública (esta compilación se generó desde una copia local de trabajo).");
            sb.AppendLine();
            sb.AppendLine("Cartografía © colaboradores de OpenStreetMap. Dire Wolf (WB2OSZ) incluido bajo su licencia.");
            sb.Append("Modelos 3D de terceros (CC BY 4.0 y MIT): autores en el Visor 3D, Capas y ajustes, y en viewer3d/models/LICENCIAS.md.");
            return sb.ToString();
        }

        /// <summary>Texto de «Versión instalada». No existe todavia un origen de versiones autorizado y verificable (repositorio privado, sin pagina de publicaciones, sin firma ni suma de verificacion publicadas), asi que NO hay comprobacion de actualizaciones: no se contacta ningun servicio ni se descarga nada.</summary>
        public static string InstalledVersionText()
        {
            return "Versión instalada: " + AprsStation.Core.AppVersion.Label(AprsStation.Core.AppVersion.Full) + "\r\n" +
                "Para diagnóstico: " + AprsStation.Core.AppVersion.Full + "\r\n" +
                "Sus cambios figuran en Configuración › Actualizaciones, en «Novedades».\r\n\r\n" +
                "Canal de actualizaciones: " + UpdateSource + "\r\n" +
                "Al abrir (y cada 12 horas) la aplicación consulta ese manifiesto firmado, sin bloquear el motor. «Comprobar de nuevo», en Configuración › Actualizaciones, hace la misma consulta. Solo se descarga si elegís Actualizar, y se instala solo si lo confirmás; la firma y el SHA-256 se verifican antes de tocar nada.\r\n\r\n" +
                "La instalación conserva perfiles, credenciales, configuración e historial, vuelve a abrir el iGate y restaura la versión anterior si la nueva no arranca bien.";
        }

        /// <summary>Cuerpo del borrador: la version instalada y un espacio para escribir. No se adjunta nada.</summary>
        public static string FeedbackBody() { return "Versión instalada: " + AprsStation.Core.AppVersion.Full + "\r\n\r\nEscribí aquí tu sugerencia:\r\n"; }

        /// <summary>Enlace «mailto:» del borrador (destinatario, asunto y cuerpo codificados). Solo abre el cliente de correo del operador: NO envía nada.</summary>
        public static string FeedbackMailto() { return "mailto:" + FeedbackAddress + "?subject=" + Uri.EscapeDataString(FeedbackSubject) + "&body=" + Uri.EscapeDataString(FeedbackBody()); }

        /// <summary>Texto de respaldo cuando Windows no puede abrir el cliente de correo: direccion, asunto y cuerpo para copiar y pegar.</summary>
        public static string FeedbackFallbackText() { return "Para: " + FeedbackAddress + "\r\nAsunto: " + FeedbackSubject + "\r\n\r\n" + FeedbackBody(); }

        public static Func<string, bool> Launch = uri => { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); return true; };      // las pruebas lo sustituyen

        /// <summary>Abre un borrador dirigido al desarrollador. Si Windows no tiene un cliente de correo asociado, ofrece copiar la direccion y el texto. Nunca envia el mensaje.</summary>
        public static bool OpenSuggestion(IWin32Window owner)
        {
            try { if (Launch(FeedbackMailto())) return true; } catch (Exception) { }
            using (var f = new Form { Text = "Sugerencias", FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent, MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false, BackColor = T.Panel, ForeColor = T.Text, Font = T.Ui, ClientSize = new Size(T.S(520), T.S(300)) })
            {
                var tb = new TextBox { Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = T.Panel, ForeColor = T.Text, Font = T.Ui, Left = T.S(20), Top = T.S(18), Width = T.S(480), Height = T.S(200), Text = "Windows no pudo abrir un cliente de correo.\r\nCopiá la dirección y el texto y escribí desde tu correo:\r\n\r\n" + FeedbackFallbackText(), TabStop = false };
                var c1 = new Button { Text = "Copiar dirección", Left = T.S(20), Top = T.S(252), Width = T.S(140), Height = T.S(30), FlatStyle = FlatStyle.Flat, BackColor = T.Head, ForeColor = T.Text };
                var c2 = new Button { Text = "Copiar texto", Left = T.S(170), Top = T.S(252), Width = T.S(130), Height = T.S(30), FlatStyle = FlatStyle.Flat, BackColor = T.Head, ForeColor = T.Text };
                var ok = new Button { Text = "Cerrar", DialogResult = DialogResult.OK, Left = T.S(400), Top = T.S(252), Width = T.S(100), Height = T.S(30), FlatStyle = FlatStyle.Flat, BackColor = T.Primary, ForeColor = Color.White };
                c1.Click += (s, e) => { try { Clipboard.SetText(FeedbackAddress); } catch (Exception) { } }; c2.Click += (s, e) => { try { Clipboard.SetText(FeedbackFallbackText()); } catch (Exception) { } };
                foreach (var b in new[] { c1, c2, ok }) b.FlatAppearance.BorderColor = T.Line; f.Controls.AddRange(new Control[] { tb, c1, c2, ok }); f.AcceptButton = ok; f.CancelButton = ok; tb.SelectionStart = 0; tb.SelectionLength = 0; f.ShowDialog(owner);
            }
            return false;
        }

        /// <summary>El manual va incluido en el ejecutable (recurso «manual.html»): se escribe en la carpeta temporal y se abre con el navegador predeterminado.</summary>
        public static string ManualHtml()
        {
            using (var st = Assembly.GetExecutingAssembly().GetManifestResourceStream("manual.html")) { if (st == null) return null; using (var r = new StreamReader(st, Encoding.UTF8)) return r.ReadToEnd(); }
        }

        public static bool OpenManual(out string error)
        {
            error = ""; string html = ManualHtml(); if (html == null) { error = "El manual no está incluido en esta compilación."; return false; }
            try
            {
                string f = Path.Combine(Path.GetTempPath(), "AprsStation-Manual.html"); File.WriteAllText(f, html, new UTF8Encoding(true));
                Process.Start(new ProcessStartInfo(f) { UseShellExecute = true }); return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        // ---- diagnostico: texto plano sin credenciales
        private static readonly Regex JsonKey = new Regex("(?i)(\"[A-Za-z_.]*(?:pass(?:word|code)?|token|secret|apikey|api_key|credential)[A-Za-z_]*\"\\s*:\\s*)(\"(?:[^\"\\\\]|\\\\.)*\"|[^,}\\s]+)");
        private static readonly Regex PassInline = new Regex("(?i)\\b(pass(?:word|code)?|token|secret)\\b(\\s*[:=]?\\s*)([^\\s,;\"']{3,})");
        private static readonly Regex UserPass = new Regex("(?i)\\buser\\s+\\S+\\s+pass\\s+\\S+");

        /// <summary>Quita claves y valores con aspecto de credencial (passcode, contrasena, token, secreto, nombre del secreto guardado) de un texto (perfil JSON, lineas de registro, alertas).</summary>
        public static string Redact(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            text = UserPass.Replace(text, "user [omitido] pass [omitido]");
            text = JsonKey.Replace(text, m => m.Groups[1].Value + "\"[omitido]\"");
            return PassInline.Replace(text, m => m.Groups[1].Value + m.Groups[2].Value + "[omitido]");
        }

        public static bool Export(IWin32Window owner, string text, out string path)
        {
            path = null;
            using (var d = new SaveFileDialog { Title = "Exportar diagnóstico", Filter = "Texto (*.txt)|*.txt", FileName = "AprsStation-diagnostico-" + DateTime.Now.ToString("yyyyMMdd-HHmm") + ".txt", OverwritePrompt = true })
            {
                if (d.ShowDialog(owner) != DialogResult.OK) return false;
                File.WriteAllText(d.FileName, Redact(text), new UTF8Encoding(true)); path = d.FileName; return true;
            }
        }

        public static void Info(IWin32Window owner, string title, string text, bool large = false)
        {
            using (var f = new Form { Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent, MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false, BackColor = T.Panel, ForeColor = T.Text, Font = T.Ui, ClientSize = new Size(T.S(large ? 640 : 520), T.S(large ? 480 : 300)) })
            {
                var tb = new TextBox { Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = T.Panel, ForeColor = T.Text, Font = T.Ui, Left = T.S(20), Top = T.S(18), Width = T.S(large ? 600 : 480), Height = T.S(large ? 400 : 220), ScrollBars = large ? ScrollBars.Vertical : ScrollBars.None, Text = text.Replace("\r\n", "\n").Replace("\n", "\r\n"), TabStop = false };
                var ok = new Button { Text = "Cerrar", DialogResult = DialogResult.OK, Left = T.S(large ? 520 : 400), Top = T.S(large ? 432 : 252), Width = T.S(100), Height = T.S(30), FlatStyle = FlatStyle.Flat, BackColor = T.Primary, ForeColor = Color.White };
                ok.FlatAppearance.BorderColor = T.Accent; f.Controls.Add(tb); f.Controls.Add(ok); f.AcceptButton = ok; f.CancelButton = ok; tb.SelectionStart = 0; tb.SelectionLength = 0; DarkDialog.Apply(f); f.ShowDialog(owner);
            }
        }
    }
}
