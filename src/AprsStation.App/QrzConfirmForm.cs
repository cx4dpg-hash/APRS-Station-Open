// Confirmacion EXPLICITA antes de publicar en QRZ Logbook (servicio externo). Muestra, por cada contacto: indicativo propio, corresponsal, fecha y hora UTC, banda, frecuencia y su procedencia, modo,
// clasificacion del intercambio, estado actual y el destino. La accion predeterminada es CANCELAR (Enter y Esc cancelan); publicar exige pulsar «Subir a QRZ». Si algun contacto usa la frecuencia
// predeterminada, la confirmacion de esa frecuencia es una casilla aparte que hay que marcar; un contacto sin par completo por radio exige ademas reconocer que en QRZ puede verse como normal. Sin confirmacion no existe autorizacion y el servicio se niega a subir (ver UploadConsent).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using AprsStation.Core.Logbook;

namespace AprsStation.App
{
    internal sealed class QrzConfirmForm : Form
    {
        /// <summary>Contactos a publicar que el operador confirmo, con la confirmacion de frecuencia de cada uno. null = cancelado.</summary>
        internal sealed class Choice { public List<(Qso Qso, bool FreqOk, bool NetOk)> Items = new List<(Qso, bool, bool)>(); }

        /// <summary>Punto de enganche de las pruebas. Por defecto muestra el dialogo; en un proceso aislado SIN sustituto responde «cancelar»: ninguna prueba puede publicar sin que alguien (el sustituto) lo decida.</summary>
        internal static Func<IReadOnlyList<Qso>, Choice> Ask = Show;

        private static Choice Show(IReadOnlyList<Qso> qsos)
        {
            if (AprsStation.Core.Safety.Isolation.Active) return null;                     // fail-closed: en pruebas aisladas nunca se abre un dialogo que pueda publicar
            using (var f = new QrzConfirmForm(qsos)) return f.ShowDialog() == DialogResult.OK ? f.Result : null;
        }

        internal readonly CheckBox ChkNet = new CheckBox { AutoSize = true, ForeColor = T.Warn, Visible = false, Margin = new Padding(4, 2, 4, 0) };
        internal readonly Label LblNet = new Label { AutoSize = true, ForeColor = T.Warn, Visible = false, Margin = new Padding(4, 6, 4, 0) };
        internal readonly DataGridView G = Ui.Grid(); internal readonly Button BtnCancel, BtnUpload; internal readonly CheckBox ChkFreq = new CheckBox { AutoSize = true, ForeColor = T.Warn, Visible = false, Margin = new Padding(4, 6, 4, 0) };
        private readonly IReadOnlyList<Qso> _q; private readonly Label _head = new Label { AutoSize = false, ForeColor = T.Text, Font = T.UiB }, _sub = new Label { AutoSize = false, ForeColor = T.Muted }, _note = new Label { AutoSize = false, ForeColor = T.Muted };
        internal Choice Result;

        public QrzConfirmForm(IReadOnlyList<Qso> qsos)
        {
            T.Ensure(); _q = qsos; Text = qsos.Count == 1 ? "Subir el contacto a QRZ Logbook" : "Subir " + qsos.Count + " contactos a QRZ Logbook"; BackColor = T.Panel; ForeColor = T.Text; Font = T.Ui;
            FormBorderStyle = FormBorderStyle.Sizable; StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false; MinimizeBox = false; MaximizeBox = false;
            var wa = Screen.PrimaryScreen.WorkingArea; ClientSize = new Size(Math.Min(T.S(1200), wa.Width - T.S(40)), Math.Min(T.S(qsos.Count > 1 ? 520 : 400), wa.Height - T.S(80))); MinimumSize = new Size(Math.Min(T.S(720), wa.Width), Math.Min(T.S(340), wa.Height));
            _head.Text = qsos.Count == 1 ? "Va a publicar este contacto en QRZ Logbook" : "Va a publicar " + qsos.Count + " contactos en QRZ Logbook"; _head.Font = T.Title;
            _sub.Text = "Destino: QRZ Logbook (servicio externo en Internet). Lo que se publique queda en su libro de QRZ y esta aplicación no puede borrarlo de allí. Revise cada contacto.";
            var chk = new DataGridViewCheckBoxColumn { HeaderText = "Subir", Width = T.S(54), SortMode = DataGridViewColumnSortMode.NotSortable }; G.Columns.Add(chk);
            Action<string, int> col = (h, w) => G.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = h, Width = T.S(w), ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable });
            col("Propio", 70); col("Corresponsal", 90); col("Fecha y hora UTC", 150); col("Banda", 58); col("Frecuencia (MHz) y procedencia", 230); col("Modo", 56); col("Intercambio", 170); col("Estado actual", 100); col("Observación", 190);
            G.Columns[G.Columns.Count - 1].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill; G.Columns[G.Columns.Count - 1].MinimumWidth = T.S(190); G.ShowCellToolTips = true; G.ReadOnly = false; G.AllowUserToResizeRows = false; G.RowTemplate.Height = T.S(26);
            foreach (var q in qsos)
            {
                string why = q.QrzBlockReason; var miss = q.Missing(); if (miss.Count > 0) why = (why.Length > 0 ? why + "; " : "") + "faltan: " + string.Join(", ", miss); if (q.OnQrz) why = "ya está en QRZ";
                bool ok = why.Length == 0; var x = q.Exchange;
                int i = G.Rows.Add(ok, q.StationBase, q.PeerBase, q.StartUtc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "Z", q.Band, (q.FreqMhz.HasValue ? Adif.Mhz(q.FreqMhz.Value) : "—") + " · " + q.FreqSourceText, q.Mode, x.Label + " (" + x.Pair + ")", q.StatusText, ok ? string.Join("; ", new[] { q.FreqIsDefaultOnly ? "frecuencia por confirmar" : "", q.InternetAssisted ? "sin par completo por radio: en QRZ puede verse como contacto normal" : "" }.Where(t => t.Length > 0)) : "NO se publica: " + why);
                G.Rows[i].Tag = q; G.Rows[i].Cells[0].ReadOnly = !ok; G.Rows[i].Cells[5].ToolTipText = (q.FreqMhz.HasValue ? Adif.Mhz(q.FreqMhz.Value) + " MHz · " : "") + q.FreqSourceText; G.Rows[i].Cells[7].ToolTipText = x.Label + " · " + x.Pair + " · " + x.Why; G.Rows[i].Cells[9].ToolTipText = ok && q.InternetAssisted ? "Se envía ADIF PROP_MODE=INTERNET: no hay un par completo por radio (recepción y transmisión por RF). No está comprobado que QRZ lo muestre ni lo tenga en cuenta." : why; if (!ok) G.Rows[i].DefaultCellStyle.ForeColor = T.Off;
            }
            G.CurrentCellDirtyStateChanged += (s, e) => { if (G.IsCurrentCellDirty) G.CommitEdit(DataGridViewDataErrorContexts.Commit); }; G.CellValueChanged += (s, e) => Refresh2();
            ChkFreq.Text = "Confirmo que " + Adif.Mhz(LogbookService.DefaultMhz) + " MHz es la frecuencia real de los contactos marcados con «frecuencia por confirmar»."; ChkFreq.CheckedChanged += (s, e) => Refresh2();
            LblNet.Text = "Los marcados «sin par completo por radio» se envían con PROP_MODE=INTERNET. No está comprobado que QRZ lo muestre ni lo conserve: allí pueden verse como contactos de radio normales."; ChkNet.Text = "Reconozco que no acreditan un contacto por radio y quiero subirlos igual."; ChkNet.CheckedChanged += (s, e) => Refresh2();
            _note.Text = "Guardar en este equipo no publica nada. Aquí no se sube ningún contacto que usted no haya dejado marcado."; _note.AutoSize = true; _note.MaximumSize = new Size(T.S(1100), 0); _note.Margin = new Padding(4, 2, 4, 4);
            BtnCancel = Btn("Cancelar", false); BtnUpload = Btn(qsos.Count == 1 ? "Subir a QRZ" : "Subir a QRZ", true);
            var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, BackColor = T.Head, Padding = new Padding(T.S(10), T.S(4), T.S(10), T.S(4)) }; bar.Controls.AddRange(new Control[] { BtnCancel, BtnUpload });
            var top = new Panel { Dock = DockStyle.Top, Height = T.S(70), Padding = new Padding(T.S(14), T.S(8), T.S(14), 0) }; _head.SetBounds(T.S(14), T.S(8), 100, T.S(26)); _head.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top; _sub.SetBounds(T.S(14), T.S(36), 100, T.S(30)); _sub.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top; top.Controls.Add(_head); top.Controls.Add(_sub);
            top.Resize += (s, e) => { _head.Width = Math.Max(100, top.Width - T.S(28)); _sub.Width = Math.Max(100, top.Width - T.S(28)); };
            var mid = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(T.S(10), 0, T.S(10), T.S(4)) }; mid.Controls.Add(ChkFreq); mid.Controls.Add(LblNet); mid.Controls.Add(ChkNet); mid.Controls.Add(_note);
            Action wrap = () => { var max = new Size(Math.Max(T.S(480), ClientSize.Width - T.S(48)), 0); LblNet.MaximumSize = max; _note.MaximumSize = max; }; Resize += (s, e) => wrap(); Shown += (s, e) => wrap();
            G.Dock = DockStyle.Fill; Controls.Add(G); Controls.Add(mid); Controls.Add(bar); Controls.Add(top);
            AcceptButton = BtnCancel; CancelButton = BtnCancel;                   // la accion predeterminada es cancelar
            BtnCancel.Click += (s, e) => { Result = null; DialogResult = DialogResult.Cancel; Close(); };
            BtnUpload.Click += (s, e) => Confirm();
            Shown += (s, e) => { ActiveControl = BtnCancel; Refresh2(); };
            Refresh2();

            DarkDialog.Apply(this);
            G.DefaultCellStyle.WrapMode = DataGridViewTriState.True; foreach (DataGridViewColumn c in G.Columns) c.DefaultCellStyle.WrapMode = DataGridViewTriState.True; G.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;        // lo que se va a publicar y por que no, completo y sin recortes

        }

        private static Button Btn(string t, bool primary) { var b = new Button { Text = t, FlatStyle = FlatStyle.Flat, BackColor = primary ? T.Accent : T.Head, ForeColor = primary ? T.Bg : T.Text, AutoSize = true, MinimumSize = new Size(T.S(110), T.S(30)), Margin = new Padding(6, 6, 0, 6), UseVisualStyleBackColor = false }; b.FlatAppearance.BorderColor = primary ? T.Accent : T.Line; return b; }

        private List<Qso> Marked() { return G.Rows.Cast<DataGridViewRow>().Where(r => r.Tag is Qso && Convert.ToBoolean(r.Cells[0].Value ?? false)).Select(r => (Qso)r.Tag).ToList(); }

        private void Refresh2()
        {
            var sel = Marked(); bool needFreq = sel.Any(q => q.FreqIsDefaultOnly); ChkFreq.Visible = needFreq; if (!needFreq) ChkFreq.Checked = false;
            bool needNet = sel.Any(q => q.NeedsInternetAck); ChkNet.Visible = needNet; LblNet.Visible = needNet; if (!needNet) ChkNet.Checked = false;
            BtnUpload.Enabled = sel.Count > 0 && (!needFreq || ChkFreq.Checked) && (!needNet || ChkNet.Checked); BtnUpload.Text = sel.Count <= 1 ? "Subir a QRZ" : "Subir " + sel.Count + " a QRZ";
        }

        /// <summary>Para las autopruebas: marca o desmarca un contacto como lo haria el operador.</summary>
        internal void SetMarked(long id, bool on) { foreach (DataGridViewRow r in G.Rows) if (r.Tag is Qso q && q.Id == id && !r.Cells[0].ReadOnly) r.Cells[0].Value = on; }

        private void Confirm()
        {
            var sel = Marked(); if (sel.Count == 0) return; bool freqOk = ChkFreq.Visible && ChkFreq.Checked, netOk = ChkNet.Visible && ChkNet.Checked;
            Result = new Choice(); foreach (var q in sel) Result.Items.Add((q, q.FreqIsDefaultOnly && freqOk, q.NeedsInternetAck && netOk));
            DialogResult = DialogResult.OK; Close();
        }
    }
}
