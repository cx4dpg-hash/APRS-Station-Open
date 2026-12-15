// Comunicaciones · Mensajes (Encargo 03): conversaciones por corresponsal (indicativo completo), conversacion con burbujas (medio y estado de entrega de cada mensaje), selector de medio EXPLICITO,
// y panel contextual plegable del corresponsal. Reutiliza los datos del gestor de mensajeria (MsgRow); no crea otra fuente de eventos APRS ni cambia las politicas de transmision.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using AprsStation.Core.Messaging;

namespace AprsStation.App
{
    /// <summary>Lo que se sabe de un corresponsal por lo recibido (nada se inventa: lo ausente es null).</summary>
    internal sealed class CommsInfo { public DateTime? LastUtc, PosUtc; public double? Lat, Lon; public string PosVia = ""; }

    internal sealed class ConvList : Control
    {
        public List<Conv> Items = new List<Conv>(); public string Selected = ""; public Action<string> Chosen; private int _scroll, _hot = -1;
        public ConvList() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); BackColor = T.Panel; Cursor = Cursors.Hand; AccessibleName = "Lista de conversaciones"; }
        private static int RowH { get { return T.S(56); } }
        private int At(Point p) { int i = (p.Y + _scroll) / RowH; return i >= 0 && i < Items.Count ? i : -1; }
        protected override void OnMouseMove(MouseEventArgs e) { int h = At(e.Location); if (h != _hot) { _hot = h; Invalidate(); } base.OnMouseMove(e); }
        protected override void OnMouseLeave(EventArgs e) { _hot = -1; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseClick(MouseEventArgs e) { int i = At(e.Location); if (i >= 0 && Chosen != null) Chosen(Items[i].Peer); base.OnMouseClick(e); }
        protected override void OnMouseWheel(MouseEventArgs e) { int max = Math.Max(0, Items.Count * RowH - Height); int n = Math.Max(0, Math.Min(max, _scroll - Math.Sign(e.Delta) * RowH)); if (n != _scroll) { _scroll = n; Invalidate(); } base.OnMouseWheel(e); }
        public void EnsureVisible(string peer) { int i = Items.FindIndex(c => c.Peer == peer); if (i < 0) return; if (i * RowH < _scroll) _scroll = i * RowH; else if ((i + 1) * RowH > _scroll + Height) _scroll = (i + 1) * RowH - Height; Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Crisp(g); g.Clear(T.Panel);
            if (Items.Count == 0) { TextRenderer.DrawText(g, "Sin conversaciones. Use «+» para iniciar una.", T.Small, new Rectangle(T.S(12), T.S(14), Width - T.S(24), T.S(60)), T.Muted, TextFormatFlags.WordBreak); return; }
            for (int i = 0; i < Items.Count; i++)
            {
                int y = i * RowH - _scroll; if (y + RowH < 0 || y > Height) continue; var c = Items[i]; bool sel = c.Peer == Selected;
                if (sel) using (var b = new SolidBrush(T.Sel)) g.FillRectangle(b, 0, y, Width, RowH); else if (i == _hot) using (var b = new SolidBrush(T.Head)) g.FillRectangle(b, 0, y, Width, RowH);
                if (c.Unread > 0) using (var b = new SolidBrush(T.Accent)) g.FillRectangle(b, 0, y, T.S(3), RowH);
                using (var p = new Pen(Color.FromArgb(0x38, 0x38, 0x38))) g.DrawLine(p, T.S(10), y + RowH - 1, Width - T.S(10), y + RowH - 1);
                int x = T.S(12), rw = Width - T.S(24); string time = c.Empty ? "" : TimeText(c.LastMs); int tw = TextRenderer.MeasureText(time, T.Small).Width;
                TextRenderer.DrawText(g, c.Peer, c.Unread > 0 ? T.UiB : T.Ui, new Rectangle(x, y + T.S(7), rw - tw - T.S(8), T.S(20)), c.Unread > 0 ? Color.White : T.Text, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter);
                TextRenderer.DrawText(g, time, T.Small, new Rectangle(Width - T.S(12) - tw, y + T.S(8), tw, T.S(18)), T.Muted, TextFormatFlags.NoPadding | TextFormatFlags.Right);
                string last = c.Empty ? "Sin mensajes todavía" : (c.Last.Inbound ? "" : "Yo: ") + c.Last.Text; string chip = c.Empty ? "" : c.Media; int cw = chip.Length == 0 ? 0 : TextRenderer.MeasureText(chip, T.Small).Width + T.S(12);
                TextRenderer.DrawText(g, last, T.Small, new Rectangle(x, y + T.S(30), rw - cw - (c.Unread > 0 ? T.S(26) : 0) - T.S(8), T.S(18)), T.Muted, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter);
                int rx = Width - T.S(12);
                if (c.Unread > 0) { string n = c.Unread > 99 ? "99+" : c.Unread.ToString(); int pw = Math.Max(T.S(18), TextRenderer.MeasureText(n, T.SmallB).Width + T.S(8)); var pr = new Rectangle(rx - pw, y + T.S(31), pw, T.S(16)); using (var b = new SolidBrush(T.Accent)) g.FillRectangle(b, pr); TextRenderer.DrawText(g, n, T.SmallB, pr, Color.FromArgb(0x1C, 0x1C, 0x1C), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding); rx -= pw + T.S(6); }
                if (chip.Length > 0) { var cr = new Rectangle(rx - cw, y + T.S(31), cw, T.S(16)); using (var p = new Pen(T.Line)) g.DrawRectangle(p, cr); TextRenderer.DrawText(g, chip, T.Small, cr, T.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding); }
            }
        }
        public static string TimeText(long ms) { var d = DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime(); return d.Date == DateTime.Now.Date ? d.ToString("HH:mm", CultureInfo.InvariantCulture) : d.ToString("dd/MM", CultureInfo.InvariantCulture); }
    }

    internal sealed class ChatPane : Control
    {
        public Conv Conv; public string Own = ""; public string SelectedId = ""; public Func<MsgRow, string> Media = r => ""; public Action<MsgRow> Selected; public Action<MsgRow, Point> Context;
        private int _scroll, _total; private bool _stick = true; private readonly List<(Rectangle R, MsgRow M)> _hit = new List<(Rectangle, MsgRow)>(); private readonly List<(Rectangle R, string Url)> _links = new List<(Rectangle, string)>();
        // burbujas en tonos del sistema grafito (sin azul): lo recibido, mas oscuro; lo enviado, mas claro
        internal static readonly Color BubbleIn0 = Color.FromArgb(0x33, 0x33, 0x33), BubbleIn1 = Color.FromArgb(0x2C, 0x2C, 0x2C), BubbleInLine = Color.FromArgb(0x4A, 0x4A, 0x4A), BubbleOut0 = Color.FromArgb(0x57, 0x57, 0x57), BubbleOut1 = Color.FromArgb(0x4C, 0x4C, 0x4C), BubbleOutLine = Color.FromArgb(0x78, 0x78, 0x78), LinkColor = Color.FromArgb(0xE8, 0xE8, 0xE8);
        /// <summary>Enlace bajo el punto (coordenadas del control), de lo ultimo dibujado.</summary>
        public string LinkAt(Point p) { foreach (var l in _links) if (l.R.Contains(p)) return l.Url; return ""; }
        protected override void OnMouseMove(MouseEventArgs e) { Cursor = LinkAt(e.Location).Length > 0 ? Cursors.Hand : Cursors.Default; base.OnMouseMove(e); }
        /// <summary>Para las autopruebas: enlaces dibujados y clic izquierdo en un punto (el mismo camino que el operador).</summary>
        public IReadOnlyList<(Rectangle R, string Url)> Links { get { return _links; } }
        public void ClickAt(Point p) { OnMouseClick(new MouseEventArgs(MouseButtons.Left, 1, p.X, p.Y, 0)); }
        public ChatPane() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); BackColor = T.Panel; AccessibleName = "Conversación"; }
        public void SetConv(Conv c, bool keepScroll) { Conv = c; if (!keepScroll) { _stick = true; } Invalidate(); }
        public void ScrollToEnd() { _stick = true; Invalidate(); }
        protected override void OnMouseWheel(MouseEventArgs e) { int max = Math.Max(0, _total - Height); int n = Math.Max(0, Math.Min(max, _scroll - Math.Sign(e.Delta) * T.S(50))); _stick = n >= max; if (n != _scroll) { _scroll = n; Invalidate(); } base.OnMouseWheel(e); }
        protected override void OnMouseClick(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { string lk = LinkAt(e.Location); if (lk.Length > 0) { LinkSafe.Open(FindForm(), lk); return; } } foreach (var h in _hit) if (h.R.Contains(e.Location)) { SelectedId = h.M.Id; Invalidate(); if (e.Button == MouseButtons.Right) { if (Context != null) Context(h.M, e.Location); } else if (Selected != null) Selected(h.M); return; } base.OnMouseClick(e); }
        public MsgRow SelectedRow { get { return Conv == null ? null : Conv.Msgs.FirstOrDefault(m => m.Id == SelectedId) ?? Conv.Last; } }
        private static Color LevelColor(int l) { return l == 0 ? T.Ok : l == 1 ? T.Warn : l == 2 ? T.Bad : T.Muted; }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Crisp(g); g.Clear(T.Panel); _hit.Clear(); _links.Clear();
            if (Conv == null) { TextRenderer.DrawText(g, "Elija una conversación o cree una nueva con «+».", T.Ui, new Rectangle(0, 0, Width, Height), T.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter); return; }
            if (Conv.Empty) { TextRenderer.DrawText(g, "Sin mensajes con " + Conv.Peer + " todavía.", T.Ui, new Rectangle(T.S(20), 0, Width - T.S(40), Height), T.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak); return; }
            int pad = T.S(14), maxW = Math.Max(T.S(180), (int)(Width * 0.68)) - pad; int y = pad - _scroll; DateTime lastDay = DateTime.MinValue; var items = new List<(int Y, int H, MsgRow M, string Meta, int Lvl, List<RichRun> Lines, int W)>();
            // medicion
            int yy = pad; foreach (var m in Conv.Msgs)
            {
                var day = DateTimeOffset.FromUnixTimeMilliseconds(m.CreatedMs).ToLocalTime().Date; if (day != lastDay) { lastDay = day; yy += T.S(26); }
                int lvl; string st = ConvModel.Delivery(m, out lvl); string meta = DateTimeOffset.FromUnixTimeMilliseconds(m.CreatedMs).ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " · " + (m.Inbound ? Media(m) + (st == "Recibido" ? "" : " · " + st) : st.StartsWith("Enviado por", StringComparison.Ordinal) ? st : MsgText.Medium(m) + " · " + st);
                int avail = maxW - T.S(24); int th; var runs = RichText.Layout(m.Text, T.Ui, avail, out th); int widest = runs.Count == 0 ? 0 : runs.Max(q => q.R.Right);
                int tw = Math.Min(avail, Math.Max(widest, TextRenderer.MeasureText(meta, T.Small).Width) + T.S(4));
                int h = th + T.S(18) + T.S(18); items.Add((yy, h, m, meta, lvl, runs, tw + T.S(24))); yy += h + T.S(8);
            }
            _total = yy + pad; int max = Math.Max(0, _total - Height); if (_stick) _scroll = max; else _scroll = Math.Min(_scroll, max);
            lastDay = DateTime.MinValue; foreach (var it in items)
            {
                int top = it.Y - _scroll; var day = DateTimeOffset.FromUnixTimeMilliseconds(it.M.CreatedMs).ToLocalTime().Date;
                if (day != lastDay) { lastDay = day; if (top - T.S(26) + T.S(20) > 0 && top - T.S(26) < Height) { string dt = day.ToString("dddd d 'de' MMMM", CultureInfo.GetCultureInfo("es")); int dw = TextRenderer.MeasureText(dt, T.Small).Width + T.S(22); var dr = new Rectangle((Width - dw) / 2, top - T.S(26), dw, T.S(20)); using (var lp = new Pen(Color.FromArgb(0x38, 0x38, 0x38))) g.DrawLine(lp, pad, dr.Y + dr.Height / 2, Width - pad, dr.Y + dr.Height / 2); using (var gp = Round(dr, T.S(10))) { using (var b = new SolidBrush(T.Panel)) g.FillPath(b, gp); using (var p = new Pen(T.Line)) g.DrawPath(p, gp); } TextRenderer.DrawText(g, dt, T.Small, dr, T.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding); } }
                if (top + it.H < 0 || top > Height) continue; bool inb = it.M.Inbound; int bw = it.W; var r = new Rectangle(inb ? pad : Width - pad - bw - T.S(8), top, bw, it.H); bool sel = it.M.Id == SelectedId;
                using (var gp = RoundTail(r, T.S(10), inb))
                {
                    var c0 = inb ? BubbleIn0 : BubbleOut0; var c1 = inb ? BubbleIn1 : BubbleOut1;       // grafito: recibido, mas oscuro y a la izquierda; enviado, mas claro y a la derecha
                    using (var b = new LinearGradientBrush(r, c0, c1, 90f)) g.FillPath(b, gp);
                    using (var p = new Pen(sel ? T.Accent : inb ? BubbleInLine : BubbleOutLine, sel ? 1.6f : 1f)) g.DrawPath(p, gp);
                }
                var origin = new Point(r.X + T.S(12), r.Y + T.S(9)); RichText.Draw(g, it.Lines, origin, T.Ui, Color.White, LinkColor);
                foreach (var run in it.Lines) if (run.Url.Length > 0) _links.Add((new Rectangle(origin.X + run.R.X, origin.Y + run.R.Y, run.R.Width, run.R.Height), run.Url));
                // pie: hora y medio en tono tenue; estado de entrega con su color y una marca (✓ confirmado, … en curso, ! problema)
                int cut = it.Meta.LastIndexOf(" · ", StringComparison.Ordinal); string left = inb || cut < 0 ? it.Meta : it.Meta.Substring(0, cut), state = inb || cut < 0 ? "" : it.Meta.Substring(cut + 3);
                var foot = new Rectangle(r.X + T.S(12), r.Bottom - T.S(21), r.Width - T.S(20), T.S(16)); var muted = Color.FromArgb(0xB4, 0xB4, 0xB8);
                int lw = TextRenderer.MeasureText(g, left, T.Small, new Size(int.MaxValue, T.S(16)), TextFormatFlags.NoPadding).Width; TextRenderer.DrawText(g, left, T.Small, foot, muted, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter);
                if (state.Length > 0 && lw + T.S(18) < foot.Width) { var sc = it.Lvl == 3 ? muted : LevelColor(it.Lvl); string mark = it.Lvl == 0 ? "✓ " : it.Lvl == 2 ? "! " : it.Lvl == 1 ? "… " : ""; TextRenderer.DrawText(g, " · " + mark + state, T.Small, new Rectangle(foot.X + lw, foot.Y, foot.Width - lw, foot.Height), sc, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter); }
                _hit.Add((r, it.M));
            }
        }
        private static GraphicsPath RoundTail(Rectangle r, int rad, bool inbound)
        {   // burbuja con la esquina inferior del lado del emisor casi recta (entrante: izquierda; saliente: derecha)
            var p = new GraphicsPath(); int d = rad * 2, t = Math.Max(2, rad / 3);
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            if (inbound) { p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddLine(r.X + t, r.Bottom, r.X, r.Bottom - t); }
            else { p.AddLine(r.Right, r.Bottom - t, r.Right - t, r.Bottom); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90); }
            p.CloseFigure(); return p;
        }
        private static GraphicsPath Round(Rectangle r, int rad) { var p = new GraphicsPath(); int d = rad * 2; p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90); p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90); p.CloseFigure(); return p; }
    }

    internal sealed class CommsView : Control
    {
        // ---- dependencias (las entrega la ventana principal)
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Func<IReadOnlyList<MsgRow>> Rows { get; set; } = () => new List<MsgRow>();
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Func<string> Own { get; set; } = () => "";
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Func<string, CommsInfo> InfoOf { get; set; } = c => null;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Func<string, string, int, (bool Ok, string Error)> Send { get; set; } = (a, b, m) => (false, "Sin motor.");
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Func<int, (bool Can, string Reason)> Avail { get; set; } = m => (false, "Motor detenido.");
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Func<MsgRow, (int Rf, int Is)> MediaOf { get; set; } = r => (0, 0);
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Action<string> OpenMap { get; set; } = c => { };
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Action<string> OpenRegistry { get; set; } = c => { };
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Action<MsgRow> RegisterQso { get; set; } = r => { };
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Func<MsgRow, long> QsoOf { get; set; } = r => 0;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Action<int> UnreadChanged { get; set; } = n => { };
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Action<string> PrefsChanged { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Action<string, string> NewMessage { get; set; } = (p, t) => { };
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Func<string> QueueInfo { get; set; } = () => "";
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Func<int> LegacyCount { get; set; } = () => 0;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public bool ShowLegacy { get { return _showLegacy; } set { _showLegacy = value; _sig = -1; Refresh2(true); } }
        private readonly FlatBtn _bLegacy = new FlatBtn { Plain = true, Font = T.Small, MinW = 90, Visible = false };

        private readonly Panel _left = new Panel { BackColor = T.Panel }, _center = new Panel { BackColor = T.Panel }, _ctx = new Panel { BackColor = T.Panel }, _lhead = new Panel { BackColor = T.Panel }, _chead = new Panel { BackColor = T.Panel }, _comp = new Panel { BackColor = T.Panel };
        private readonly Splitter _splitL = new Splitter { Dock = DockStyle.Left, Width = 5, BackColor = T.Bg, MinSize = 200, MinExtra = 360 }, _splitR = new Splitter { Dock = DockStyle.Right, Width = 5, BackColor = T.Bg, MinSize = 200, MinExtra = 360 };
        private readonly ConvList _list = new ConvList(); private readonly ChatPane _chat = new ChatPane();
        private readonly TextBox _search = new TextBox { BorderStyle = BorderStyle.FixedSingle, BackColor = T.Bg, ForeColor = T.Text, Font = T.Ui, AccessibleName = "Buscar conversación" }, _input = new TextBox { BorderStyle = BorderStyle.FixedSingle, BackColor = T.Bg, ForeColor = T.Text, Font = T.Ui, MaxLength = AprsMessageFormat.MaxTextChars, AccessibleName = "Escribir mensaje APRS" };
        private readonly ThemedChoice _medium = new ThemedChoice { Font = T.Ui, AccessibleName = "Medio de envío" };
        private readonly Label _title = new Label { Font = T.UiB, ForeColor = Color.White, BackColor = T.Panel, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft }, _sub = new Label { Font = T.Small, ForeColor = T.Muted, BackColor = T.Panel, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft },
            _chars = new Label { Font = T.Small, ForeColor = T.Muted, BackColor = T.Panel, AutoSize = false, TextAlign = ContentAlignment.MiddleRight }, _status = new Label { Font = T.Small, ForeColor = T.Muted, BackColor = T.Panel, AutoSize = false }, _count = new Label { Font = T.UiB, ForeColor = Color.White, BackColor = T.Panel, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft };
        private readonly IconBtn _bNew = new IconBtn("plus", "Nueva conversación"), _bSend = new IconBtn("send", "Enviar por el medio elegido"), _bInfo = new IconBtn("info", "Mostrar u ocultar la información del corresponsal");
        private readonly FlatBtn _bMap = new FlatBtn { Plain = true, Text = "Mapa", Font = T.Ui, MinW = 70 }, _bReg = new FlatBtn { Plain = true, Text = "Registro", Font = T.Ui, MinW = 70 }, _bQso = new FlatBtn { Plain = true, Text = "Registrar QSO", Font = T.Ui, MinW = 90, Fill = T.Primary };
        private readonly ToolTip _tt = new ToolTip();
        private List<Conv> _convs = new List<Conv>(); private string _sel = ""; private readonly Dictionary<string, long> _read = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase); private readonly Dictionary<string, string> _drafts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _extra = new HashSet<string>(StringComparer.OrdinalIgnoreCase); private readonly Dictionary<string, (int Rf, int Is)> _media = new Dictionary<string, (int, int)>(); private bool _ctxOpen = true, _visible, _loadingPrefs, _building; private int _unread; private string _resultV = ""; private DateTime _resultAt = DateTime.MinValue; private string _availKey = ""; private string _result { get { return _resultV; } set { _resultV = value; _resultAt = DateTime.UtcNow; } } private Color _resultColor = T.Muted; private int _sig = -1; private readonly Dictionary<string, long> _notified = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase); private readonly long _startMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        public CommsView()
        {
            BackColor = T.Panel; DoubleBuffered = true; _medium.SetItems("APRS-IS", "RF"); _medium.SelectedIndex = 0;
            _lhead.Controls.AddRange(new Control[] { _count, _search, _bNew }); _left.Controls.Add(_list); _left.Controls.Add(_bLegacy); _bLegacy.Dock = DockStyle.Bottom; _bLegacy.Height = T.S(28); _bLegacy.Click += (s, e) => ShowLegacy = !_showLegacy; _left.Controls.Add(_lhead); _lhead.Dock = DockStyle.Top; _lhead.Height = T.S(66); _list.Dock = DockStyle.Fill;
            _chead.Controls.AddRange(new Control[] { _title, _sub, _bInfo }); _comp.Controls.AddRange(new Control[] { _input, _medium, _bSend, _chars, _status });
            _center.Controls.Add(_chat); _center.Controls.Add(_comp); _center.Controls.Add(_chead); _chead.Dock = DockStyle.Top; _chead.Height = T.S(50); _comp.Dock = DockStyle.Bottom; _comp.Height = T.S(86); _chat.Dock = DockStyle.Fill;
            _ctx.Controls.AddRange(new Control[] { _bMap, _bReg, _bQso }); _ctx.Paint += PaintCtx; _ctx.Resize += (s, e) => LayoutCtx();
            Controls.Add(_center); Controls.Add(_splitR); Controls.Add(_ctx); Controls.Add(_splitL); Controls.Add(_left); _left.Dock = DockStyle.Left; _left.Width = T.S(300); _ctx.Dock = DockStyle.Right; _ctx.Width = T.S(300); _center.Dock = DockStyle.Fill; _center.BringToFront();
            foreach (var c in new Control[] { _chat, _list }) { }
            _list.Chosen = p => Select(p, true); _search.TextChanged += (s, e) => Rebuild(); _bNew.Click += (s, e) => NewConversation(); _bInfo.Click += (s, e) => SetCtxOpen(!_ctxOpen);
            _input.TextChanged += (s, e) => { _chars.Text = _input.Text.Length + " / " + AprsMessageFormat.MaxTextChars; if (_sel.Length > 0) _drafts[K(_sel)] = _input.Text; }; _input.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; DoSend(); } };
            _medium.SelectedIndexChanged += (s, e) => { ApplyAvail(); SavePrefs(); }; _bSend.Click += (s, e) => DoSend();
            _bMap.Click += (s, e) => { if (_sel.Length > 0) OpenMap(_sel); }; _bReg.Click += (s, e) => { if (_sel.Length > 0) OpenRegistry(_sel); }; _bQso.Click += (s, e) => { var m = _chat.SelectedRow; if (m != null) RegisterQso(m); };
            _chat.Selected = m => { UpdateCtxButtons(); }; _chat.Media = MediaText; _chat.Context = (m, pt) => ShowMenu(m);
            Resize += (s, e) => LayoutAll(); _lhead.Resize += (s, e) => LayoutAll(); _center.Resize += (s, e) => LayoutAll(); _splitL.SplitterMoved += (s, e) => SavePrefs(); _splitR.SplitterMoved += (s, e) => SavePrefs();
            foreach (var c in new Control[] { _search, _input }) Ui.DarkScroll(c);
            var tt = new ToolTip(); tt.SetToolTip(_medium, "Medio de envío: lo elige el operador y nunca cambia solo. El mensaje se envía únicamente por este medio."); tt.SetToolTip(_bQso, "Registrar un QSO con este corresponsal (nunca se registra solo: usted decide y confirma)");
            ApplyAvail(); _chars.Text = "0 / " + AprsMessageFormat.MaxTextChars; _count.Text = "Conversaciones"; LayoutAll();
        }

        private string MediaText(MsgRow r) { (int, int) m; if (r.Inbound) { if (!_media.TryGetValue(r.Id, out m)) { m = MediaOf(r); _media[r.Id] = m; } return ConvModel.MediaLabel(r, m.Item1, m.Item2); } return ConvModel.MediaLabel(r, 0, 0); }

        // ------------------------------------------------------------------ datos
        // Lectura persistida por conversacion. «base»: instante del primer uso; lo anterior (historial previo) se considera ya visto para no mostrar cientos de «sin leer» al actualizar.
        private long _baseMs;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public long BaseMs { get { return _baseMs; } set { _baseMs = value; } }
        private long LastRead(string peer) { long v; return Math.Max(_baseMs, _read.TryGetValue(K(peer), out v) ? v : 0); }
        private string _ownSeen = ""; private bool _showLegacy;
        /// <summary>Clave por perfil (indicativo completo, SSID incluido) + corresponsal: lectura y borradores no se mezclan entre perfiles.</summary>
        private string K(string peer) { return _ownSeen + ">" + peer; }
        /// <summary>Se llama al cambiar los mensajes (en vivo o historial) y periodicamente: reconstruye conversaciones SOLO si cambio algo.</summary>
        public void Refresh2(bool force = false)
        {
            string ow = (Own() ?? "").ToUpperInvariant();
            if (ow != _ownSeen)                                                     // cambio de perfil: ni conversacion abierta, ni borrador, ni avisos, ni lectura del otro perfil
            {
                bool first = _ownSeen.Length == 0; _ownSeen = ow; _sig = -1; force = true;
                if (!first) { _sel = ""; _extra.Clear(); _notified.Clear(); _media.Clear(); _showLegacy = false; _input.Clear(); _result = ""; _chat.SetConv(null, false); _chat.SelectedId = ""; }
            }
            RefreshAvail();
            var rows = Rows(); int sig = rows.Count * 31 + rows.Sum(r => (int)((r.UpdatedMs ^ (r.State?.GetHashCode() ?? 0)) & 0xFFFFF) + r.Attempts) + _extra.Count; if (!force && sig == _sig) return; _sig = sig; Rebuild();
        }
        /// <summary>El estado del envio (motor, conexion, cola) cambia solo: se vuelve a leer en cada pasada y se repinta solo si cambio; un resultado de envio viejo se retira.</summary>
        private void RefreshAvail()
        {
            if (_resultV.Length > 0 && (DateTime.UtcNow - _resultAt).TotalSeconds > 15) { _resultV = ""; _availKey = ""; }
            var a = Avail(MediumIndex); string k = a.Can + "|" + a.Reason + "|" + QueueInfo() + "|" + _sel + "|" + MediumIndex + "|" + _resultV;
            if (k == _availKey) return; _availKey = k; ApplyAvail();
        }
        private void Rebuild()
        {
            if (_building) return; if (_baseMs == 0) { _baseMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); SavePrefs(); } _building = true;
            try
            {
                int lg = LegacyCount(); _bLegacy.Visible = lg > 0; _bLegacy.Text = _showLegacy ? "Ocultar anteriores sin perfil (" + lg + ")" : "Mostrar anteriores sin perfil (" + lg + ")"; _bLegacy.Invalidate();
                var all = ConvModel.Build(Rows(), LastRead, _extra); string q = _search.Text.Trim(); var shown = q.Length == 0 ? all : all.Where(c => c.Peer.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || c.Msgs.Any(m => m.Text.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
                // la conversacion visible se marca leida; el resto conserva su contador
                if (_visible && _sel.Length > 0) { var cur = all.FirstOrDefault(c => c.Peer == _sel); if (cur != null && !cur.Empty) { long lm = cur.Msgs.Where(m => m.Inbound).Select(m => m.CreatedMs).DefaultIfEmpty(0).Max(); if (lm > LastRead(_sel)) { _read[K(_sel)] = lm; cur.Unread = 0; SavePrefs(); } } }
                foreach (var kz in _media.Where(kv => kv.Value.Rf + kv.Value.Is == 0).Select(kv => kv.Key).ToList()) _media.Remove(kz);          // lo no observado puede observarse despues: se vuelve a consultar
                foreach (var c in all)
                {
                    long li = c.Msgs.Where(m => m.Inbound && m.Live).Select(m => m.CreatedMs).DefaultIfEmpty(0).Max(); long prev; if (!_notified.TryGetValue(c.Peer, out prev)) prev = _startMs;
                    if (li > prev) { _notified[c.Peer] = li; if (!(_visible && _sel == c.Peer)) NewMessage(c.Peer, c.Msgs.Last(m => m.Inbound).Text); }
                }
                _convs = all; _list.Items = shown; _list.Selected = _sel; _list.Invalidate(); int total = all.Sum(c => c.Unread); if (total != _unread) { _unread = total; UnreadChanged(total); }
                _count.Text = "Conversaciones (" + all.Count + ")" + (total > 0 ? " · " + total + " sin leer" : "");
                var sc = all.FirstOrDefault(c => c.Peer == _sel); _chat.Own = Own(); _chat.SetConv(sc, true); ApplyHeader(sc); UpdateCtxButtons(); _ctx.Invalidate();
            }
            finally { _building = false; }
        }

        private void ApplyHeader(Conv c)
        {
            if (c == null) { _title.Text = "Comunicaciones"; _sub.Text = "Sin conversación seleccionada"; return; }
            _title.Text = c.Peer; _sub.Text = c.Empty ? "Conversación nueva · elija el medio de envío" : c.Media + " · " + c.Msgs.Count + (c.Msgs.Count == 1 ? " mensaje" : " mensajes") + " · último " + ConvList.TimeText(c.LastMs);
        }

        public void SetVisibleState(bool v) { _visible = v; if (v) { Refresh2(true); LayoutAll(); } }

        public void Select(string peer, bool user)
        {
            if (string.IsNullOrEmpty(peer)) return; if (_sel.Length > 0) _drafts[K(_sel)] = _input.Text; _sel = peer.ToUpperInvariant(); _chat.SelectedId = ""; _chat.ScrollToEnd();
            string d; _input.Text = _drafts.TryGetValue(K(_sel), out d) ? d : ""; _result = ""; _status.Text = ""; Refresh2(true); _list.EnsureVisible(_sel); ApplyAvail(); SavePrefs();
        }

        /// <summary>Acceso contextual (mapa, registro): abre la conversacion con ese indicativo completo (la crea vacia si no existe) y lleva el foco al texto. NO envia nada.</summary>
        public void ComposeTo(string call)
        {
            call = (call ?? "").Trim().ToUpperInvariant(); if (call.Length == 0) return; if (!_convs.Any(c => c.Peer == call)) _extra.Add(call); Select(call, false); _input.Focus();
        }

        private void NewConversation()
        {
            string to = Ui.Prompt(FindForm(), "Nueva conversación", "Indicativo del corresponsal (con SSID si corresponde)", ""); if (to == null) return; to = to.Trim().ToUpperInvariant();
            var err = AprsMessageFormat.ValidateAddressee(to, Own()); if (err != null) { _result = err; _resultColor = T.Bad; _status.Text = err; _status.ForeColor = T.Bad; return; }
            ComposeTo(to);
        }

        // ------------------------------------------------------------------ envio (explicito, sin cambios automaticos de medio)
        private int MediumIndex { get { return Math.Max(0, _medium.SelectedIndex); } }
        private void ApplyAvail()
        {
            var a = Avail(MediumIndex); _bSend.Enabled = a.Can && _sel.Length > 0; _input.Enabled = _sel.Length > 0; _medium.Enabled = _sel.Length > 0;
            string qi = QueueInfo(); _status.ForeColor = _result.Length > 0 ? _resultColor : (a.Can ? T.Muted : T.Warn);
            _status.Text = _result.Length > 0 ? _result : a.Can ? "Por " + (MediumIndex == 0 ? "APRS-IS" : "RF") + " · solo un ACK confirma la entrega" + (qi.Length > 0 ? " · " + qi : "") : "No se puede enviar por " + (MediumIndex == 0 ? "APRS-IS" : "RF") + ": " + a.Reason;
        }
        private void DoSend()
        {
            if (_sel.Length == 0) return; var a = Avail(MediumIndex); string med = MediumIndex == 0 ? "APRS-IS" : "RF"; if (!a.Can) { _result = "No se envía por " + med + ": " + a.Reason; _resultColor = T.Warn; ApplyAvail(); return; }
            string text = _input.Text; var err = AprsMessageFormat.ValidateText(text); if (err != null) { _result = err; _resultColor = T.Bad; ApplyAvail(); return; }
            var r = Send(_sel, text, MediumIndex);
            if (r.Ok) { _result = "Registrado para " + _sel + " por " + med + (MediumIndex == 1 ? ": entra en la cola única de TX y saldrá tras el silencio." : ": se escribe en la conexión.") + " Queda a la espera del ACK (no se da por entregado hasta recibirlo)."; _resultColor = T.Ok; _input.Clear(); _drafts.Remove(K(_sel)); _chat.ScrollToEnd(); }
            else { _result = "No se envió: " + r.Error; _resultColor = T.Bad; }
            ApplyAvail(); Refresh2(true);
        }

        // ------------------------------------------------------------------ panel contextual
        private void SetCtxOpen(bool open) { _ctxOpen = open; _ctx.Visible = open; _splitR.Visible = open; _bInfo.Active = open; _bInfo.Invalidate(); LayoutAll(); SavePrefs(); }
        private void UpdateCtxButtons() { var m = _chat.SelectedRow; _bQso.Enabled = m != null; long n = m == null ? 0 : QsoOf(m); _bQso.Text = n > 0 ? "Abrir QSO #" + n : "Registrar QSO"; var ci = _sel.Length > 0 ? InfoOf(_sel) : null; _bReg.Enabled = _sel.Length > 0; _bMap.Enabled = ci != null && ci.Lat.HasValue && ci.Lon.HasValue; _tt.SetToolTip(_bMap, _bMap.Enabled ? "Centrar el mapa en la última posición recibida de " + _sel : "No se recibió ninguna posición de esta estación: no hay nada que mostrar en el mapa."); _bQso.Invalidate(); _bMap.Invalidate(); _bReg.Invalidate(); }
        private void LayoutCtx() { int m = T.S(12), w = _ctx.ClientSize.Width - 2 * m, bh = T.S(26), y = _ctx.ClientSize.Height - m - bh; _bQso.SetBounds(m, y, w, bh); y -= bh + T.S(4); _bReg.SetBounds(m, y, (w - T.S(4)) / 2, bh); _bMap.SetBounds(m + (w - T.S(4)) / 2 + T.S(4), y, w - (w - T.S(4)) / 2 - T.S(4), bh); }
        private void PaintCtx(object sender, PaintEventArgs e)
        {
            var g = e.Graphics; T.Crisp(g); g.Clear(T.Panel); int m = T.S(12), w = _ctx.ClientSize.Width - 2 * m, y = m;
            TextRenderer.DrawText(g, "INFORMACIÓN DEL CORRESPONSAL", T.SmallB, new Rectangle(m, y, w, T.S(16)), T.Muted, TextFormatFlags.NoPadding); y += T.S(22);
            if (_sel.Length == 0) { TextRenderer.DrawText(g, "Elija una conversación.", T.Ui, new Rectangle(m, y, w, T.S(20)), T.Muted, TextFormatFlags.NoPadding); return; }
            TextRenderer.DrawText(g, _sel, T.Big2, new Rectangle(m, y, w, T.S(26)), Color.White, TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter); y += T.S(32);
            var info = InfoOf(_sel); var es = CultureInfo.GetCultureInfo("es");
            var cv0 = _convs.FirstOrDefault(c => c.Peer == _sel); long lastIn = cv0 == null ? 0 : cv0.Msgs.Where(x => x.Inbound).Select(x => x.CreatedMs).DefaultIfEmpty(0).Max();
            if (lastIn > 0 && (info == null || !info.LastUtc.HasValue || new DateTimeOffset(DateTime.SpecifyKind(info.LastUtc.Value, DateTimeKind.Utc)).ToUnixTimeMilliseconds() < lastIn)) { info = info ?? new CommsInfo(); info.LastUtc = DateTimeOffset.FromUnixTimeMilliseconds(lastIn).UtcDateTime; }
            Action<string, string, string, string> row = (icon, label, val, sub) => { Icons.Draw(g, icon, new RectangleF(m, y + T.S(3), T.S(15), T.S(15)), T.Muted, 1.5f); TextRenderer.DrawText(g, label, T.Small, new Rectangle(m + T.S(24), y, w - T.S(24), T.S(15)), T.Muted, TextFormatFlags.NoPadding); TextRenderer.DrawText(g, val, T.UiB, new Rectangle(m + T.S(24), y + T.S(15), w - T.S(24), T.S(19)), Color.White, TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis); if (sub.Length > 0) TextRenderer.DrawText(g, sub, T.Small, new Rectangle(m + T.S(24), y + T.S(34), w - T.S(24), T.S(15)), T.Muted, TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis); y += sub.Length > 0 ? T.S(56) : T.S(42); };
            if (info == null || (!info.LastUtc.HasValue && !info.PosUtc.HasValue)) { TextRenderer.DrawText(g, "Todavía no se recibió nada de esta estación.", T.Small, new Rectangle(m, y, w, T.S(36)), T.Muted, TextFormatFlags.WordBreak | TextFormatFlags.NoPadding); y += T.S(44); }
            else
            {
                if (info.LastUtc.HasValue) row("clock", "Última recepción", info.LastUtc.Value.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture), CardAge(info.LastUtc.Value));
                if (info.PosUtc.HasValue && info.Lat.HasValue && info.Lon.HasValue) row("pin", "Última posición recibida", info.Lat.Value.ToString("0.0000", CultureInfo.InvariantCulture) + ", " + info.Lon.Value.ToString("0.0000", CultureInfo.InvariantCulture), (info.PosVia.Length > 0 ? "vía " + info.PosVia + " · " : "") + info.PosUtc.Value.ToLocalTime().ToString("dd/MM HH:mm:ss", CultureInfo.InvariantCulture));
                else if (info.LastUtc.HasValue) { TextRenderer.DrawText(g, "Sin posición conocida (no se recibió ninguna).", T.Small, new Rectangle(m, y, w, T.S(30)), T.Muted, TextFormatFlags.WordBreak | TextFormatFlags.NoPadding); y += T.S(34); }
            }
            var conv = _convs.FirstOrDefault(c => c.Peer == _sel); if (conv != null && !conv.Empty) { y += T.S(4); using (var p = new Pen(T.Line)) g.DrawLine(p, m, y, m + w, y); y += T.S(8); TextRenderer.DrawText(g, "Medios usados: " + conv.Media + "\nMensajes: " + conv.Msgs.Count(x => x.Inbound) + " recibidos · " + conv.Msgs.Count(x => !x.Inbound) + " enviados", T.Small, new Rectangle(m, y, w, T.S(40)), T.Muted, TextFormatFlags.WordBreak | TextFormatFlags.NoPadding); }
        }
        private static string CardAge(DateTime utc) { var a = DateTime.UtcNow - utc; return a.TotalMinutes < 1 ? "hace segundos" : a.TotalHours < 1 ? "hace " + (int)a.TotalMinutes + " min" : a.TotalDays < 1 ? "hace " + (int)a.TotalHours + " h" : "hace " + (int)a.TotalDays + " d"; }

        private void ShowMenu(MsgRow m)
        {
            var mn = new ContextMenuStrip { BackColor = T.Panel, ForeColor = T.Text, Font = T.Ui, ShowImageMargin = false };
            mn.Items.Add(QsoOf(m) > 0 ? "Abrir QSO #" + QsoOf(m) : "Registrar QSO", null, (s, e) => RegisterQso(m)); mn.Items.Add("Ver en el Registro", null, (s, e) => OpenRegistry(m.Peer)); LinkSafe.AddMenu(mn, FindForm(), m.Text);
            mn.Items.Add("Detalle del estado", null, (s, e) => Ui.Info(FindForm(), "Estado del mensaje", MsgText.Describe(m, Own()) + "\r\n" + ConvModel.DeliveryNote(m))); mn.Show(Cursor.Position);
        }

        // ------------------------------------------------------------------ disposicion y preferencias
        private void LayoutAll()
        {
            if (_lhead.Width < 50) return; int m = T.S(8), w = _lhead.Width - 2 * m; _count.SetBounds(m + T.S(2), T.S(4), w - T.S(40), T.S(24)); _bNew.SetBounds(_lhead.Width - m - T.S(30), T.S(2), T.S(30), T.S(30)); _search.SetBounds(m, T.S(34), w, T.S(24));
            int cw = _chead.Width; _bInfo.SetBounds(cw - T.S(40), (_chead.Height - T.S(30)) / 2, T.S(30), T.S(30)); _title.SetBounds(T.S(14), T.S(4), cw - T.S(70), T.S(24)); _sub.SetBounds(T.S(14), T.S(28), cw - T.S(70), T.S(18));
            int pw = _comp.Width, x = T.S(12), bh = T.S(28); int right = pw - x; _bSend.SetBounds(right - T.S(32), T.S(8), T.S(32), bh); right -= T.S(38); _medium.SetBounds(right - T.S(110), T.S(8), T.S(110), bh); right -= T.S(116); _input.SetBounds(x, T.S(8), Math.Max(T.S(100), right - x), bh);
            _chars.SetBounds(pw - x - T.S(90), T.S(40), T.S(90), T.S(16)); _status.SetBounds(x, T.S(40), Math.Max(T.S(100), pw - 2 * x - T.S(100)), _comp.Height - T.S(44)); LayoutCtx();
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public string Prefs
        {
            get { return string.Join(";", "ctx=" + (_ctxOpen ? 1 : 0), "medium=" + MediumIndex, "listw=" + _left.Width, "ctxw=" + _ctx.Width, "pv=2", "base=" + _baseMs, "sel=" + _sel, "read=" + string.Join(",", _read.Select(kv => kv.Key + ":" + kv.Value))); }
            set
            {
                if (string.IsNullOrEmpty(value)) return; _loadingPrefs = true;
                bool pv2 = false;
                try
                {
                    foreach (var kv in value.Split(';')) { int i = kv.IndexOf('='); if (i <= 0) continue; string k = kv.Substring(0, i), v = kv.Substring(i + 1); int n; int.TryParse(v, out n);
                        switch (k) { case "pv": pv2 = n >= 2; break; case "ctx": SetCtxOpen(n == 1); break; case "medium": if (n == 0 || n == 1) _medium.SelectedIndex = n; break; case "listw": if (n >= T.S(200) && n < T.S(600)) _left.Width = n; break; case "ctxw": if (n >= T.S(200) && n < T.S(600)) _ctx.Width = n; break; case "sel": _sel = v; break; case "base": long bm; if (long.TryParse(v, out bm)) _baseMs = bm; break;
                            case "read": foreach (var p in v.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)) { int j = p.LastIndexOf(':'); long ms; if (j > 0 && long.TryParse(p.Substring(j + 1), out ms)) _read[p.Substring(0, j)] = ms; } break; } }
                    if (!pv2) { _read.Clear(); if (_baseMs > 0) _baseMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); }          // lectura guardada sin perfil: no se atribuye a ninguno; lo anterior se da por visto
                }
                finally { _loadingPrefs = false; }
            }
        }
        private void SavePrefs() { if (_loadingPrefs || PrefsChanged == null) return; PrefsChanged(Prefs); }

        // ---- ganchos para las autopruebas
        internal ChatPane Chat { get { return _chat; } } public IReadOnlyList<Conv> Convs { get { return _convs; } } public string SelectedPeer { get { return _sel; } } public int UnreadTotal { get { return _unread; } } public bool CtxOpen { get { return _ctxOpen; } } public string StatusText { get { return _status.Text; } } public bool SendEnabled { get { return _bSend.Enabled; } }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public string InputText { get { return _input.Text; } set { _input.Text = value; } } public void SetMediumForTest(int i) { _medium.SelectedIndex = i; } public int MediumForTest { get { return MediumIndex; } } public void SendForTest() { DoSend(); } public void NewConvForTest(string call) { ComposeTo(call); }
        public void CollapseCtx(bool collapse) { SetCtxOpen(!collapse); } public Rectangle ChatBounds { get { return _chat.RectangleToScreen(_chat.ClientRectangle); } } public Rectangle ListBounds { get { return _list.RectangleToScreen(_list.ClientRectangle); } } public string Draft(string peer) { string d; return _drafts.TryGetValue(K(peer), out d) ? d : ""; }
        public bool MapEnabled { get { return _bMap.Enabled; } } public string MapTip { get { return _tt.GetToolTip(_bMap); } } public void ClickMap() { _bMap.InvokeOnClick(); }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public int ListWidth { get { return _left.Width; } set { _left.Width = value; SavePrefs(); } } [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public int CtxWidth { get { return _ctx.Width; } set { _ctx.Width = value; SavePrefs(); } }
        public bool LegacyVisible { get { return _bLegacy.Visible; } } public string LegacyText { get { return _bLegacy.Text; } }
        public string HeaderText { get { return _title.Text + " | " + _sub.Text; } } public string ContextButtons { get { return _bMap.Text + "|" + _bReg.Text + "|" + _bQso.Text; } } public void SelectMessage(string id) { _chat.SelectedId = id; UpdateCtxButtons(); } public string BubbleMeta(MsgRow r) { int l; return MediaText(r) + " · " + ConvModel.Delivery(r, out l); } public void ClickRegisterQso() { _bQso.InvokeOnClick(); }
        public string LayoutIssues()
        {
            var bad = new List<string>(); foreach (var (n, host) in new[] { ("lista", _lhead), ("cabecera", _chead), ("composición", _comp) }) foreach (Control c in host.Controls) if (c.Visible && (c.Left < 0 || c.Right > host.Width || c.Bottom > host.Height + 1)) bad.Add(n + ": " + c.GetType().Name + " fuera");
            var cs = _comp.Controls.Cast<Control>().Where(c => c is TextBox || c is ThemedChoice || c is IconBtn).OrderBy(c => c.Left).ToList(); for (int i = 1; i < cs.Count; i++) if (cs[i].Left < cs[i - 1].Right) bad.Add("composición: solape");
            if (_ctxOpen) foreach (Control c in _ctx.Controls) if (c.Right > _ctx.Width || c.Bottom > _ctx.Height) bad.Add("contexto: " + c.Text + " fuera");
            return string.Join("; ", bad);
        }
    }
}
