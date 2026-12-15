using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using AprsStation.Core.Position;
using AprsStation.Core.Storage;
using AprsStation.Runtime;

namespace AprsStation.App
{
    /// <summary>Inspector comun de UN evento (Registro y ficha ampliada del Mapa): cabecera con el simbolo APRS, y las vistas Detalle, Trama APRS y Eventos relacionados. Solo lee la base.</summary>
    internal sealed class PacketInspector : Panel
    {
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Func<string> DbPath { get; set; } = () => "";
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Func<bool> Utc { get; set; } = () => false;
        /// <summary>Doble clic en un evento relacionado.</summary>
        public event Action<RegRow, string> RelatedActivated;
        public event Action TabChanged;

        /// <summary>Franja de pestañas: quien lo aloja agrega aqui sus botones (a la derecha).</summary>
        public Panel TabRow { get; } = new Panel { BackColor = T.Panel };
        private readonly Panel _content = new Panel { BackColor = T.Panel }, _title = new Panel { BackColor = T.Panel }, _kvHost = new Panel { BackColor = T.Panel, AutoScroll = true, Dock = DockStyle.Fill };
        /// <summary>Cambio lo que la ficha necesita de alto (otra seleccion u otra pestana): quien la aloja se ajusta.</summary>
        public event Action HeightNeedChanged;
        private const int RelatedRowsShown = 8;      // «Eventos relacionados» es una lista: se reserva lugar para estas filas y el resto se recorre
        private readonly FlatBtn[] _tabs = new FlatBtn[3]; private readonly KvView _kvA = new KvView(), _kvB = new KvView(); private readonly DataGridView _rel = Ui.Grid();
        private readonly TextBox _raw = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, WordWrap = true, BackColor = T.Panel, ForeColor = T.Text, BorderStyle = BorderStyle.None, Font = T.Mono };
        private readonly List<(string Key, long At, string Kind, string Rel, string Text, RegRow Row)> _related = new List<(string, long, string, string, string, RegRow)>();
        private int _tab; private string _shownKey = ""; private string _frameText = "", _head = ""; private AprsSymbol _symbol = AprsSymbol.None;

        public PacketInspector()
        {
            BackColor = T.Panel;
            string[] tn = { "Detalle", "Trama APRS", "Eventos relacionados" }; for (int i = 0; i < 3; i++) { int k = i; _tabs[i] = new FlatBtn { Plain = true, Text = tn[i], Font = T.Small, MinW = 90 }; _tabs[i].Click += (s, e) => Tab = k; }
            TabRow.Controls.AddRange(new Control[] { _tabs[0], _tabs[1], _tabs[2] });
            _kvHost.Controls.AddRange(new Control[] { _kvA, _kvB }); _content.Controls.AddRange(new Control[] { _kvHost, _raw, _rel });
            _rel.Visible = false; _raw.Visible = false; _rel.Dock = DockStyle.Fill; _raw.Dock = DockStyle.Fill;
            _rel.Columns.Add("t", "Hora local"); _rel.Columns.Add("e", "Evento"); _rel.Columns.Add("r", "Relación"); _rel.Columns.Add("d", "Detalle");
            _rel.Columns[0].Width = T.S(130); _rel.Columns[1].Width = T.S(130); _rel.Columns[2].Width = T.S(330); _rel.Columns[3].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            foreach (DataGridViewColumn c in _rel.Columns) c.SortMode = DataGridViewColumnSortMode.NotSortable;
            _rel.CellDoubleClick += (s, e) => { if (e.RowIndex >= 0 && e.RowIndex < _related.Count && RelatedActivated != null) RelatedActivated(_related[e.RowIndex].Row, _related[e.RowIndex].Text); };
            foreach (var c in new Control[] { _rel, _raw, _kvHost }) Ui.DarkScroll(c);
            _title.Paint += PaintTitle;
            _kvB.Toggled += () => { LayoutContent(); _kvB.Invalidate(); HeightNeedChanged?.Invoke(); };
            Controls.Add(_content); Controls.Add(TabRow); Controls.Add(_title);
            _title.Dock = DockStyle.Top; _title.Height = T.S(30); TabRow.Dock = DockStyle.Top; TabRow.Height = T.S(36); _content.Dock = DockStyle.Fill;
            _content.Resize += (s, e) => LayoutContent(); TabRow.Resize += (s, e) => LayoutTabs(); _title.Resize += (s, e) => _title.Invalidate();
            Tab = 0;
        }

        public RegRaw Raw { get; private set; }
        internal Pkt Packet { get; private set; }
        public string FrameText { get { return _frameText; } }
        public string RawText { get { return _raw.Text; } }
        public string DetailText { get { return _head + Environment.NewLine + _kvA.AsText() + _kvB.AsText(); } }
        /// <summary>Lo que se ve en «Detalle» sin las secciones plegadas.</summary>
        public string ShownText { get { return _head + Environment.NewLine + _kvA.AsText(true) + _kvB.AsText(true); } }
        /// <summary>Detalle tecnico plegable de la ficha (si la tiene).</summary>
        public KvView TechnicalView { get { return _kvB; } }
        public string HeadText { get { return _head; } }
        public AprsSymbol Symbol { get { return _symbol; } }
        public int RelatedCount { get { return _related.Count; } }
        public IEnumerable<string> RelatedTexts { get { return _related.Select(x => x.Rel); } }
        public int TabsRight { get { return _tabs[2].Right; } }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public int Tab
        {
            get { return _tab; }
            set { _tab = Math.Max(0, Math.Min(2, value)); for (int i = 0; i < 3; i++) { _tabs[i].Fill = i == _tab ? T.Sel : Color.Empty; _tabs[i].Invalidate(); } _kvHost.Visible = _tab == 0; _raw.Visible = _tab == 1; _rel.Visible = _tab == 2; LayoutContent(); if (TabChanged != null) TabChanged(); HeightNeedChanged?.Invoke(); }
        }

        public void LayoutTabs() { int h = TabRow.Height, x = T.S(8); foreach (var b in _tabs) { b.SetBounds(x, (h - T.S(26)) / 2, Math.Max(T.S(90), b.Width), T.S(26)); x += b.Width + T.S(4); } }
        private static int Half(int width) { return Math.Max(T.S(300), width / 2); }
        private int DetailNeed(int width) { int half = Half(width); return Math.Max(_kvA.NeededHeight(half), _kvB.NeededHeight(width - half)); }
        private int ContentNeed(int width)
        {
            if (_tab == 0) return DetailNeed(width);
            if (_tab == 1) return TextRenderer.MeasureText(_raw.Text.Length == 0 ? " " : _raw.Text, _raw.Font, new Size(Math.Max(50, width - SystemInformation.VerticalScrollBarWidth - T.S(6)), int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl).Height + _raw.Font.Height + T.S(4);
            return _rel.ColumnHeadersHeight + Math.Min(RelatedRowsShown, Math.Max(1, _rel.Rows.Count)) * _rel.RowTemplate.Height + T.S(4);
        }
        /// <summary>Alto total (cabecera, pestanas y contenido) para mostrar la ficha completa sin desplazar, con ese ancho.</summary>
        public int RequiredHeight(int width) { return _title.Height + TabRow.Height + ContentNeed(width); }
        /// <summary>true si la ficha no cabe en el alto actual y hay que desplazarla.</summary>
        public bool DetailScrolls { get { return _tab == 0 && DetailNeed(_content.Width) > _content.Height; } }
        public int DetailBottom { get { return Math.Max(_kvA.Bottom, _kvB.Bottom); } }
        public void ScrollDetailToEndForTest() { _kvHost.AutoScrollPosition = new Point(0, int.MaxValue / 2); }
        public int ContentHeight { get { return _content.Height; } }
        private void LayoutContent()
        {
            if (_content.Width < 10) return;
            int width = _content.Width, need = DetailNeed(width);
            if (need > _content.Height) { width -= SystemInformation.VerticalScrollBarWidth; need = DetailNeed(width); }
            int half = Half(width), h = Math.Max(_content.Height, need), y = _kvHost.AutoScrollPosition.Y;
            _kvA.SetBounds(0, y, half, h); _kvB.SetBounds(half, y, width - half, h);
        }

        private void PaintTitle(object s, PaintEventArgs e)
        {
            var g = e.Graphics; T.Crisp(g); int x = T.S(10), h = _title.Height;
            if (_symbol.Valid) { SymbolArt.Draw(g, _symbol, x + T.S(12), h / 2f, T.S(24)); x += T.S(32); }
            TextRenderer.DrawText(g, _head, T.UiB, new Rectangle(x, 0, Math.Max(10, _title.Width - x - T.S(8)), h), Color.White, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }

        private string TimeText(long ms) { var d = DateTimeOffset.FromUnixTimeMilliseconds(ms); return (Utc() ? d.UtcDateTime : d.LocalDateTime).ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture); }
        private static string OffsetText() { var o = TimeZoneInfo.Local.GetUtcOffset(DateTime.Now); return "UTC" + (o < TimeSpan.Zero ? "-" : "+") + o.Duration().Hours + (o.Minutes != 0 ? ":" + o.Duration().Minutes.ToString("00") : ""); }
        private static string AddresseeOf(byte[] info) { if (info == null || info.Length < 2 || info[0] != (byte)':') return ""; return Encoding.Latin1.GetString(info, 1, Math.Min(9, info.Length - 1)).Trim(); }
        private static void Put(KvView v, IEnumerable<InsightRow> rows) { string sec = null; foreach (var x in rows) { if (x.Section != sec) { sec = x.Section; if (x.Technical) v.Fold(sec); else v.Section(sec); } v.Add(x.Key, x.Value, x.Key == "Aviso" ? 3 : x.Muted ? 2 : 0); } }

        public void Show(RegRow r, string emptyText = null)
        {
            string key = r == null ? "" : r.Src + ":" + r.Id; if (key != _shownKey) { _shownKey = key; _kvB.Expanded = false; }      // cada ficha se abre con el detalle tecnico plegado
            _kvHost.AutoScrollPosition = Point.Empty; Fill(r, emptyText); LayoutContent(); _kvA.Invalidate(); _kvB.Invalidate(); HeightNeedChanged?.Invoke();
        }

        private void Fill(RegRow r, string emptyText)
        {
            _kvA.Clear(); _kvB.Clear(); _raw.Text = ""; _related.Clear(); _rel.Rows.Clear(); Raw = null; Packet = null; _frameText = ""; _symbol = AprsSymbol.None; _head = "";
            if (r == null) { string et = emptyText ?? "Seleccione un evento de la tabla para ver su detalle, su trama APRS y los eventos relacionados."; _raw.Text = et; _kvA.Add("Evento", et, 2); _tabs[2].Text = "Eventos relacionados"; _title.Invalidate(); return; }
            var raw = RegistryReader.Detail(DbPath(), r); Raw = raw; var d = r.TimeUtc; bool rx = r.Kind == RegKind.RxRf || r.Kind == RegKind.RxIs;
            _head = (r.Call.Length > 0 ? r.Call + " · " : "") + r.EventText + (r.Type.Length > 0 && r.Kind != RegKind.System ? " · " + r.Type : "") + " · " + TimeText(r.TimeMs);
            _kvA.Section("Observación"); _kvA.Add("Evento", r.EventText + (r.Type.Length > 0 && r.Kind != RegKind.System ? " · " + r.Type : "")); _kvA.Add("Indicativo", r.Call.Length > 0 ? r.Call : "—");
            _kvA.Add("Hora local", d.LocalDateTime.ToString("dd/MM/yyyy HH:mm:ss.fff", CultureInfo.InvariantCulture) + " (" + OffsetText() + ")"); _kvA.Add("Hora UTC", d.UtcDateTime.ToString("dd/MM/yyyy HH:mm:ss.fff", CultureInfo.InvariantCulture) + " UTC");
            _kvA.Add("Procedencia", ProcedenceText(r)); if (r.Status.Length > 0 && !rx) _kvA.Add("Resultado", r.Status + (r.Level == 2 && r.Status != "Error" ? " (error)" : ""), r.Level == 2 ? 3 : 0);
            if (raw == null) { _kvB.Add("Detalle", "No se pudo leer el evento (puede haber vencido por retención).", 3); _title.Invalidate(); return; }
            if (r.Kind == RegKind.RxRf)
            {
                _kvA.Add("Decodificador", raw.Decoder ?? "no registrado", raw.Decoder == null ? 2 : 0);
                bool kiss = raw.Decoder == "TNC KISS";
                _kvA.Add("Nivel de audio", raw.AudioLevel != null ? PacketInsight.AudioLevel(raw.AudioLevel) : kiss ? "no lo entrega un TNC KISS" : "no registrado", raw.AudioLevel == null ? 2 : 0);
            }
            string rawText = raw.Frame, info = Encoding.Latin1.GetString(raw.Info); Pkt k = null;
            bool hasPacket = raw.Info.Length > 0 && (rx || r.Kind == RegKind.TxRf || r.Kind == RegKind.Gate || (r.Kind == RegKind.TxIs && r.Src == "evtx"));
            if (hasPacket) { try { k = Pkt.Make(raw.Source, raw.Dest, raw.Path, info, r.TimeUtc.UtcDateTime, raw.AudioLevel ?? "", "", false); } catch (Exception) { k = null; } }
            Packet = k; if (k != null && k.HasValidPos) _symbol = AprsSymbol.Parse(k.Symbol);
            if (r.Src == "msg") { _kvA.Section("Direcciones"); _kvA.Add("Destinatario APRS", raw.Dest); _kvA.Add("Destino AX.25", "no registrado para un mensaje saliente por APRS-IS", 2); }
            else if (r.Kind != RegKind.System && r.Kind != RegKind.Psk && raw.Dest.Length > 0)
            {
                _kvA.Section("Direcciones"); string adr = AddresseeOf(raw.Info); if (adr.Length > 0) _kvA.Add("Destinatario APRS", adr);
                _kvA.Add("Destino AX.25", raw.Dest + " — " + PacketInsight.DestinationNote(raw.Dest, info));
            }
            if (hasPacket)
            {
                var medium = r.Kind == RegKind.RxIs || r.Kind == RegKind.TxIs ? PacketMedium.Internet : r.Kind == RegKind.TxRf ? PacketMedium.OwnTransmission : PacketMedium.Rf;
                var path = r.Kind == RegKind.Gate ? r.Route : raw.Path;
                if (path.Length > 0) { _kvA.Section("Ruta"); _kvA.Add("Ruta AX.25 / vía", path); }
                if (r.Kind != RegKind.TxRf && r.Kind != RegKind.TxIs) Put(_kvA, PacketInsight.Route(path, medium));
                var tel = RegistryReader.Telemetry(DbPath(), raw.Source, r.TimeMs);
                Put(_kvB, PacketInsight.Content(raw.Dest, info, medium, tel.Defs, tel.Later));
            }
            switch (r.Kind)
            {
                case RegKind.RxRf: case RegKind.RxIs:
                    {
                        int rf = raw.Receptions.Count(x => x.Medium == "RF"), isr = raw.Receptions.Count(x => x.Medium == "IS"); _kvB.Section("Esta transmisión"); _kvB.Add("Observaciones", raw.Receptions.Count + " (RF " + rf + " · APRS-IS " + isr + ")" + (raw.Receptions.Count >= 200 ? " — se muestran las últimas 200" : ""));
                        if (raw.PacketFirstMs.HasValue) _kvB.Add("Primera / última", TimeText(raw.PacketFirstMs.Value) + " → " + TimeText(raw.PacketLastMs ?? raw.PacketFirstMs.Value));
                        if (r.Kind == RegKind.RxRf) { var g = raw.Gate.FirstOrDefault(x => Math.Abs(x.RfMs - r.TimeMs) <= SameInstantMs); _kvB.Add("Reenvío a APRS-IS", g == null ? "sin decisión registrada para esta recepción" : GateWords(g), g == null ? 2 : 0); }
                        break;
                    }
                case RegKind.TxRf:
                    if (raw.Tx != null)
                    {
                        var tx = raw.Tx; _kvA.Section("Transmisión"); _kvA.Add("Origen de la solicitud", tx.Kind + (tx.Description.Length > 0 ? " · " + tx.Description : "")); _kvA.Add("Operación", tx.OpId + (tx.IsHistorical ? " · registro histórico" : tx.Simulated ? " · transporte simulado" : ""));
                        _kvA.Add("Radio", (tx.FrequencyMhz.HasValue ? tx.FrequencyMhz.Value.ToString("0.0000", CultureInfo.InvariantCulture) + " MHz" : "frecuencia no registrada") + " · PTT " + (tx.PttMethod ?? "n/d") + (tx.PttPort != null ? " " + tx.PttPort : "") + " · nivel " + (tx.LevelPercent.HasValue ? tx.LevelPercent + " %" : "n/d"));
                        _kvB.Section("En esta estación"); _kvB.Add("Resultado local", tx.Stage == "finished" ? "completada: audio entregado y PTT liberado" : tx.Stage == "refused" ? "rechazada: no se transmitió" : tx.Result, tx.Stage == "failed" ? 3 : 0);
                        _kvB.Add("PTT activo", tx.KeyedSeconds.HasValue ? tx.KeyedSeconds.Value.ToString("0.00", CultureInfo.InvariantCulture) + " s" : "no registrado"); if (tx.Detail.Length > 0) _kvB.Add("Detalle", tx.Detail, tx.Stage == "failed" || tx.Stage == "refused" ? 3 : 0);
                        var ext = raw.Observations.Where(o => o.External).ToList();
                        if (ext.Count > 0) { _kvB.Section("Recepción externa"); _kvB.Add("Confirmada por", string.Join(", ", ext.Select(o => o.Igate + (o.ByRadio ? " (oída por radio)" : " (APRS-IS)")).Distinct())); }
                    }
                    break;
                case RegKind.Gate:
                    { var g = raw.Gate.FirstOrDefault(x => x.Id == r.Id); if (g != null) { _kvB.Section("Reenvío RF → APRS-IS"); _kvB.Add("Estado", GateWords(g)); if (g.Reason.Length > 0) _kvB.Add("Motivo", g.Reason); if (g.QueuedMs.HasValue) _kvB.Add("En cola", TimeText(g.QueuedMs.Value)); if (g.WrittenMs.HasValue) _kvB.Add("Escrito en la conexión", TimeText(g.WrittenMs.Value)); if (g.EndedMs.HasValue) _kvB.Add("Finalizada", TimeText(g.EndedMs.Value)); } break; }
                case RegKind.TxIs:
                    if (raw.Message != null) { var m = raw.Message; _kvB.Section("Mensaje"); _kvB.Add("Para", m.Peer); _kvB.Add("Texto", m.Text); _kvB.Add("N.º de mensaje", m.MsgNo ?? "—"); _kvB.Add("Estado", r.Status + " · intentos " + m.Attempts); if (m.Detail.Length > 0) _kvB.Add("Detalle", m.Detail); }
                    else if (raw.Event != null)
                    {
                        int bar = raw.Event.Detail.IndexOf('|'); string org = bar > 0 ? raw.Event.Detail.Substring(0, bar) : ""; _kvA.Add("Origen del envío", org == "ack" ? "confirmación (ACK/REJ) de un mensaje recibido" : org.Length > 0 ? "baliza propia «" + org + "»" : "emisión propia");
                        _kvB.Section("En esta estación"); _kvB.Add("Resultado local", "entregado a la conexión con APRS-IS");
                    }
                    break;
                case RegKind.Psk:
                    if (raw.Psk != null) ShowPsk(raw.Psk);
                    break;
                default:
                    if (raw.Event != null) { _kvB.Section("Evento del sistema"); _kvB.Add("Clase", raw.Event.Kind); _kvB.Add("Detalle", raw.Event.Detail); }
                    break;
            }
            // trama APRS: se separa lo CONSERVADO tal cual de lo RECONSTRUIDO
            var sb = new StringBuilder(); bool rebuilt = r.Kind == RegKind.RxRf || r.Kind == RegKind.RxIs || r.Kind == RegKind.Gate;
            if (rebuilt && raw.Info.Length > 0)
            {
                sb.AppendLine("DATOS CONSERVADOS EN LA BASE (originales)"); sb.AppendLine("  Origen:            " + raw.Source); sb.AppendLine("  Destino AX.25:     " + raw.Dest); sb.AppendLine("  Ruta de esta recepción: " + (raw.Path.Length > 0 ? raw.Path : "(directa)")); sb.AppendLine("  Hora de la recepción: " + r.TimeUtc.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) + " UTC");
                sb.AppendLine("  Información (" + raw.Info.Length + " bytes), hexadecimal:"); foreach (var hl in Hex(raw.Info).Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries)) sb.AppendLine("    " + hl.TrimEnd('\r'));
                sb.AppendLine(); sb.AppendLine("TRAMA APRS RECONSTRUIDA (línea TNC2: no es un dato original)"); sb.AppendLine("  " + rawText); sb.AppendLine(); sb.AppendLine("Se arma con los campos conservados de arriba. La base no almacena la trama AX.25 binaria (indicadores, CRC) ni el texto original tal como llegó de la radio o del servidor.");
            }
            else if (rawText.Length > 0)
            {
                sb.AppendLine(r.Kind == RegKind.TxRf ? "TRAMA APRS CONSERVADA (texto registrado por el motor al transmitir)" : "TRAMA APRS CONSERVADA (línea tal como la aceptó el cliente de APRS-IS)"); sb.AppendLine("  " + rawText);
                if (r.Kind == RegKind.TxRf) sb.AppendLine(); if (r.Kind == RegKind.TxRf) sb.AppendLine("Es la trama solicitada al motor; la señal AFSK y la trama AX.25 binaria no se almacenan.");
            }
            else if (r.Kind == RegKind.Psk) sb.AppendLine("(no es una trama APRS ni una transmisión de radio: es un informe por Internet a PSK Reporter)" + (raw.Event != null ? Environment.NewLine + Environment.NewLine + "DATOS CONSERVADOS" + Environment.NewLine + "  " + raw.Event.Detail : ""));
            else sb.AppendLine("(este evento no tiene trama: " + (r.Kind == RegKind.System ? "es un evento del sistema" : r.Kind == RegKind.TxIs ? "es un mensaje saliente: de él solo se conserva el texto" : "no consta en la base") + ")");
            _frameText = rawText; _raw.Text = sb.ToString();
            BuildRelated(r, raw); _tabs[2].Text = "Eventos relacionados (" + _related.Count + ")"; LayoutTabs(); _title.Invalidate();
        }

        private string ProcedenceText(RegRow r)
        {
            switch (r.Kind) { case RegKind.RxRf: return "RF · recibido por la radio de esta estación"; case RegKind.RxIs: return "APRS-IS · recibido de Internet (vía " + (r.Route.Length > 0 ? r.Route : "ruta no registrada") + ")"; case RegKind.TxRf: return r.Origin == "Digipeater · RF" ? "Digipeater · paquete de otra estación retransmitido por la radio de esta estación" : "Local · transmitido por la radio de esta estación"; case RegKind.TxIs: return "Local · enviado por APRS-IS"; case RegKind.Gate: return "iGate · reenvío de RF hacia APRS-IS"; case RegKind.Psk: return "PSK Reporter · informe por Internet (UDP) de recepciones RF; no es una transmisión de radio"; default: return "Sistema · evento interno de la aplicación"; }
        }
        private void ShowPsk(AprsStation.Core.Reporting.PskLogEntry x)
        {
            _kvA.Section(x.Failed ? "Estaciones que no se enviaron" : "Estaciones reportadas");
            if (x.Spots.Count == 0) _kvA.Add("Estación", "ninguna: el error no corresponde a un envío", 2);
            foreach (var s in x.Spots) _kvA.Add(s.Call, "oída " + TimeText(s.HeardMs) + (s.ViaDigipeater ? " · último digipeater en la trama de " + s.Source : " · directa")
                + (s.Locator.Length > 0 ? " · locator " + s.Locator + " (de su propia posición)" : " · sin locator (sin posición propia válida)"));
            _kvA.Section("Receptor"); _kvA.Add("Indicativo", x.Receiver.Length > 0 ? x.Receiver : "sin identificar", x.Receiver.Length > 0 ? 0 : 2);
            if (x.Locator.Length > 0) _kvA.Add("Locator", x.Locator);
            if (x.FrequencyHz > 0) _kvA.Add("Frecuencia", x.FrequencyText + " (configurada en el perfil) · modo " + AprsStation.Core.Reporting.PskReporterEncoder.Mode);
            if (x.Software.Length > 0) _kvA.Add("Programa", x.Software);
            _kvB.Section("Resultado");
            if (x.Failed) _kvB.Add("Error", x.Error, 3);
            else _kvB.Add("Evidencia", "Enviado por UDP: el datagrama se entregó al socket de esta PC");
            _kvB.Add("Aceptado o publicado", x.Failed ? "no" : "no consta (UDP no confirma la entrega)" + (x.Service ? ": compruébelo en pskreporter.info" : ""), 2);
            _kvB.Add("Modo", x.Service ? "envío al servicio" : "prueba local: no sale de esta PC", x.Service ? 0 : 2);
            if (x.Destination.Length > 0)
            {
                _kvB.Section("Datagrama"); _kvB.Add("Destino", x.Destination + " (UDP)"); _kvB.Add("Número / secuencia", x.Datagram + " / " + x.Sequence); _kvB.Add("Identificador de sesión", x.Observation.ToString("X8"));
                _kvB.Add("Tamaño", x.Bytes + " bytes · " + (x.Descriptors ? "con" : "sin") + " descripciones"); if (x.SourcePort > 0) _kvB.Add("Puerto de origen", x.SourcePort.ToString(CultureInfo.InvariantCulture));
            }
        }

        private static string GateWords(GateRow g)
        {
            switch (g.Stage) { case AprsStation.Core.Engine.GateStage.Written: return "Reenviado a APRS-IS (entregado a la conexión)"; case AprsStation.Core.Engine.GateStage.Duplicate: return "Duplicado: ya se había reenviado un paquete idéntico (descartado, la recepción se conserva)"; case AprsStation.Core.Engine.GateStage.Rejected: return "Rechazado por la política del iGate"; case AprsStation.Core.Engine.GateStage.Queued: return "En cola de reenvío"; case AprsStation.Core.Engine.GateStage.NotWritten: return "No escrito en la conexión"; default: return "Sin determinar"; }
        }
        private static string Hex(byte[] b) { var sb = new StringBuilder(); int n = Math.Min(b.Length, 2048); for (int i = 0; i < n; i += 16) { sb.Append(i.ToString("X4")).Append("  "); for (int j = 0; j < 16; j++) sb.Append(i + j < n ? b[i + j].ToString("X2") + " " : "   "); sb.Append(" "); for (int j = 0; j < 16 && i + j < n; j++) sb.Append(b[i + j] >= 32 && b[i + j] < 127 ? (char)b[i + j] : '.'); sb.AppendLine(); } if (b.Length > n) sb.AppendLine("… (" + (b.Length - n) + " bytes más)"); return sb.ToString().TrimEnd(); }

        private void BuildRelated(RegRow r, RegRaw raw)
        {
            if (r.Kind == RegKind.Psk) foreach (var x in raw.PskLinks) AddRel(x.Row != null ? x.Row.Key : "psk-rx:" + x.AtMs + x.Text, x.AtMs, "RX RF", x.Row != null ? "Confirmada · recepción incluida en este envío" : "Anotada en el envío · recepción vencida", x.Text, x.Row);
            else if (r.Kind == RegKind.RxRf) foreach (var x in raw.PskLinks) AddRel(x.Row.Key, x.AtMs, "PSK Reporter", "Confirmada · el envío incluye esta recepción", x.Text, x.Row);
            
            switch (r.Kind)
            {
                case RegKind.RxRf: case RegKind.RxIs:
                    foreach (var x in raw.Receptions.Where(x => x.Id != r.Id)) AddRel("rx:" + x.Id, x.AtMs, x.Medium == "RF" ? "RX RF" : "RX APRS-IS", ProbableSame, (x.Path.Length > 0 ? x.Path : "directa") + (x.AudioLevel != null ? " · nivel " + x.AudioLevel : ""), RowFor(x.Medium == "RF" ? RegKind.RxRf : RegKind.RxIs, "rx", x.Id, x.Id.ToString(CultureInfo.InvariantCulture), x.AtMs, raw, x.Path));
                    foreach (var g in raw.Gate) AddRel("gate:" + g.Id, g.RfMs, "Reenvío iGate", GateRel(g, r), GateWords(g), RowFor(RegKind.Gate, "gate", g.Id, g.Id.ToString(CultureInfo.InvariantCulture), g.RfMs, raw, g.Route));
                    break;
                case RegKind.Gate:
                    foreach (var x in raw.Receptions) AddRel("rx:" + x.Id, x.AtMs, x.Medium == "RF" ? "RX RF" : "RX APRS-IS", x.Medium == "RF" && Math.Abs(x.AtMs - r.TimeMs) <= SameInstantMs ? ConfirmedSameReception : ProbableSame, x.Path.Length > 0 ? x.Path : "directa", RowFor(x.Medium == "RF" ? RegKind.RxRf : RegKind.RxIs, "rx", x.Id, x.Id.ToString(CultureInfo.InvariantCulture), x.AtMs, raw, x.Path));
                    foreach (var g in raw.Gate.Where(g => g.Id != r.Id)) AddRel("gate:" + g.Id, g.RfMs, "Reenvío iGate", ProbableSame, GateWords(g), RowFor(RegKind.Gate, "gate", g.Id, g.Id.ToString(CultureInfo.InvariantCulture), g.RfMs, raw, g.Route));
                    break;
                case RegKind.TxRf:
                    foreach (var o in raw.Observations)
                    {
                        bool stamped = raw.Tx != null && HistoryReader.HasTransmissionStamp(raw.Tx.Content) && o.Candidates == 1;
                        string rel = stamped ? "Confirmada · la trama lleva su propia hora de transmisión y una sola emisión candidata" + (o.External ? "; iGate receptor externo" : "; NO prueba recepción externa") : "Probable · mismo contenido recibido tras el fin de la TX (sin hora propia en la trama ni identificador común)" + (o.External ? "; iGate receptor externo" : "");
                        if (o.ByRadio) { AddRel("obs:" + o.AtMs, o.AtMs, "Oída de vuelta por RF", raw.Tx != null && raw.Tx.Kind == "Digipeat" ? "Confirmada · otra estación repitió la trama después de pasar por esta" : "Confirmada · un digipeater repitió nuestra transmisión y la oímos por radio" + (o.Candidates > 1 ? " (asignada a la más reciente de " + o.Candidates + " idénticas)" : ""), o.Igate + " · +" + o.DelaySeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s · ruta oída: " + o.KnownPath, null); continue; }
                        AddRel("obs:" + o.AtMs, o.AtMs, "Observación en APRS-IS", rel, (o.Igate.Length == 0 ? "sin estación tras la «q»" : o.Igate) + (o.QConstruct.Length > 0 ? " [" + o.QConstruct + "]" : "") + " · +" + o.DelaySeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s · ruta declarada: " + (o.KnownPath.Length > 0 ? o.KnownPath : "directa"), null);
                    }
                    foreach (var n in raw.Near) AddRel(n.Key, n.AtMs, n.Key.StartsWith("msg:") ? "Mensaje" : "Sistema", "Probable · " + n.Why, n.Text, null);
                    break;
                case RegKind.Psk: break;
                default:
                    foreach (var n in raw.Near) AddRel(n.Key, n.AtMs, n.Key.StartsWith("tx:") ? "TX RF" : "Sistema", "Probable · " + n.Why, n.Text, null);
                    break;
            }
            _related.Sort((a, b) => b.At.CompareTo(a.At)); foreach (var x in _related) { int i = _rel.Rows.Add(TimeText(x.At), x.Kind, x.Rel, x.Text); _rel.Rows[i].Cells[2].Style.ForeColor = x.Rel.StartsWith("Probable") ? T.Warn : T.Text; }
            if (_related.Count == 0) { int i = _rel.Rows.Add("", "", "", "Sin eventos relacionados verificables para este evento."); _rel.Rows[i].Cells[3].Style.ForeColor = T.Muted; }
        }
        // Relaciones: «Confirmada» exige evidencia ADEMAS del contenido (el motor registro la decision sobre ESA recepcion: misma hora y mismo paquete; o la trama lleva su propia hora de transmision). El contenido identico por si solo es «Probable».
        private const long SameInstantMs = 1500; private const string ProbableSame = "Probable · mismo contenido (origen, destino e información idénticos) dentro de la ventana de agrupación; sin identificador común",
            ConfirmedSameReception = "Confirmada · misma recepción: el motor registró la decisión con la misma hora y el mismo paquete";
        private static string GateRel(GateRow g, RegRow rx) { return rx.Kind == RegKind.RxRf && Math.Abs(g.RfMs - rx.TimeMs) <= SameInstantMs ? ConfirmedSameReception : ProbableSame; }
        private void AddRel(string key, long at, string kind, string rel, string text, RegRow row) { _related.Add((key, at, kind, rel, text, row)); }
        private RegRow RowFor(RegKind kind, string src, long id, string rf, long at, RegRaw raw, string route) { return new RegRow(src, id, rf, at, kind, raw.Source, raw.Dest, "", route ?? "", "", "", 0, ""); }
    }
}
