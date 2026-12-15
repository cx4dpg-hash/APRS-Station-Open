// Piezas de la pantalla unica de Configuracion: filas alineadas con aviso junto al campo, navegacion por categorias, selector grafico de simbolos APRS e incrustacion de paneles.
// Usa la clase T y los controles de ThemedControls: no es un segundo sistema de diseno.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using AprsStation.Core.Position;

namespace AprsStation.App
{
    /// <summary>Fila de ajuste: etiqueta alineada, uno o varios controles y, debajo, el aviso de validacion de ese campo.</summary>
    internal sealed class SettingRow : TableLayoutPanel
    {
        private readonly Label _msg = new Label { UseMnemonic = false, AutoSize = true, Font = T.Small, Visible = false, Margin = new Padding(0, 0, 0, T.S(4)) };
        /// <summary>Rutas del validador que se muestran junto a esta fila.</summary>
        public string[] Paths = new string[0];
        public string Issue { get { return _msg.Text; } }

        public SettingRow(string label, params Control[] controls)
        {
            AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink; ColumnCount = 2; Margin = new Padding(0, T.S(1), 0, T.S(1));
            ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, SettingsUi.LabelW)); ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, SettingsUi.Width - SettingsUi.LabelW));
            Controls.Add(new Label { UseMnemonic = false, Text = label, AutoSize = true, MaximumSize = new Size(SettingsUi.LabelW - T.S(8), 0), ForeColor = T.Muted, Font = T.Ui, Margin = new Padding(0, T.S(6), T.S(8), 0) }, 0, 0);
            var f = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0), MaximumSize = new Size(SettingsUi.Width - SettingsUi.LabelW, 0) };
            foreach (var c in controls) { c.Margin = new Padding(0, c is Label ? T.S(6) : T.S(2), T.S(8), T.S(2)); f.Controls.Add(c); }       // el texto queda a la altura de la etiqueta
            Controls.Add(f, 1, 0); _msg.MaximumSize = new Size(SettingsUi.Width - SettingsUi.LabelW, 0); Controls.Add(_msg, 1, 1);
        }

        public void SetIssue(string text, bool error)
        {
            _msg.Text = text ?? ""; _msg.ForeColor = error ? T.Bad : T.Warn; _msg.Visible = _msg.Text.Length > 0;
        }
    }

    internal static class SettingsUi
    {
        public static int Width { get { return T.S(700); } }
        public static int LabelW { get { return T.S(180); } }

        /// <summary>Pagina desplazable de una columna: las filas ocultas no dejan hueco.</summary>
        public static FlowLayoutPanel Page()
        {
            var p = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, BackColor = T.Panel, Padding = new Padding(T.S(18), T.S(6), T.S(18), T.S(14)) };
            DarkNative.Scrollbars(p); return p;
        }

        /// <summary>Titulo de grupo: texto pequeno y una linea fina (sin recuadros).</summary>
        public static Control Header(string text)
        {
            var h = new Control { Size = new Size(Width, T.S(30)), Margin = new Padding(0, T.S(8), 0, T.S(4)), TabStop = false, Text = text };
            h.Paint += (s, e) =>
            {
                var g = e.Graphics; T.Crisp(g); g.Clear(Back.Of(h));
                using (var b = new SolidBrush(T.Text)) g.DrawString(h.Text.ToUpperInvariant(), T.SmallB, b, new RectangleF(0, 0, h.Width, h.Height - T.S(6)), T.Fmt(StringAlignment.Near, StringAlignment.Far));
                using (var pn = new Pen(T.Line)) g.DrawLine(pn, 0, h.Height - 2, h.Width, h.Height - 2);
            };
            return h;
        }

        public static Label Hint(string text, bool indented = true)
        {
            return new Label { UseMnemonic = false, Text = text, AutoSize = true, Font = T.Small, ForeColor = T.Muted, MaximumSize = new Size(Width - (indented ? LabelW : 0), 0), Margin = new Padding(indented ? LabelW : 0, T.S(1), 0, T.S(5)) };
        }

        public static Label Value(string text = "") { return new Label { UseMnemonic = false, Text = text, AutoSize = true, Font = T.Ui, ForeColor = T.Text, MaximumSize = new Size(Width - LabelW - T.S(10), 0), Margin = new Padding(0, T.S(6), 0, T.S(2)) }; }

        public static FlatBtn Button(string text, int minW = 0) { var b = new FlatBtn { Plain = true, Text = text, MinW = minW, Font = T.Ui, Margin = new Padding(0, T.S(2), T.S(8), T.S(2)) }; b.Fit(); return b; }

        public static ThemedInput Input(int width, int maxLength = 0) { var t = new ThemedInput { Width = T.S(width), Height = T.S(26) }; if (maxLength > 0) t.MaxLength = maxLength; return t; }
        public static ThemedNumber Number(int min, int max, int width = 80) { return new ThemedNumber { Minimum = min, Maximum = max, Width = T.S(width), Height = T.S(26) }; }
        public static ThemedChoice Choice(int width, params string[] items) { var c = new ThemedChoice { Width = T.S(width), Height = T.S(26), Font = T.Ui }; if (items.Length > 0) c.SetItems(items); return c; }
        public static ThemedCheck Check(string text) { return new ThemedCheck { Text = text, MaximumSize = new Size(Width - LabelW, 0), Margin = new Padding(0, T.S(4), 0, T.S(4)) }; }

        /// <summary>Fila de acciones alineada con los controles.</summary>
        public static Control Actions(params Control[] buttons)
        {
            var f = new FlowLayoutPanel { AutoSize = true, WrapContents = true, MaximumSize = new Size(Width, 0), Margin = new Padding(LabelW, T.S(4), 0, T.S(4)) };
            foreach (var b in buttons) { b.Margin = new Padding(0, 0, T.S(8), T.S(2)); f.Controls.Add(b); }
            return f;
        }

        /// <summary>Detalle que solo se muestra a pedido: un boton y, debajo, el contenido.</summary>
        public static Control[] Disclosure(string title, Control content)
        {
            var b = Button(title + " ▸"); content.Visible = false;
            b.Click += (s, e) => { bool open = b.Text.EndsWith("▸"); content.Visible = open; b.Text = title + (open ? " ▾" : " ▸"); };
            b.Margin = new Padding(0, T.S(10), 0, T.S(4)); return new Control[] { b, content };
        }

        /// <summary>Resultado de la ultima accion (vacio = no ocupa lugar).</summary>
        public static Label Result() { var l = Value(); l.Font = T.Ui; l.Margin = new Padding(LabelW, T.S(2), 0, T.S(4)); l.Visible = false; l.TextChanged += (s, e) => l.Visible = l.Text.Length > 0; return l; }

        /// <summary>Muestra dentro de <paramref name="host"/> un panel de ajustes que antes era una ventana: sin borde, sin boton «Cerrar» y sin teclas que lo cierren.</summary>
        public static void Embed(Form f, Control host)
        {
            f.TopLevel = false; f.FormBorderStyle = FormBorderStyle.None; f.MinimumSize = Size.Empty; f.Dock = DockStyle.Fill; f.AcceptButton = null; f.CancelButton = null; f.BackColor = T.Panel;
            host.Controls.Add(f); f.Show();
        }
    }

    /// <summary>Base de los paneles de una categoria: una columna desplazable con los mismos grupos y filas que el resto de la Configuracion.</summary>
    internal class SettingsPanelForm : Form
    {
        private readonly FlowLayoutPanel _page;
        protected SettingsPanelForm(string title)
        {
            T.Ensure(); Text = title; BackColor = T.Panel; ForeColor = T.Text; Font = T.Ui; StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false; AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(T.S(760), T.S(660)); _page = SettingsUi.Page(); Controls.Add(_page);
        }
        protected void Add(Control c) { _page.Controls.Add(c); }
    }

    /// <summary>Barra de uso o de avance (0 a 1).</summary>
    internal sealed class UsageBar : Control
    {
        private double _f; private Color _c = T.Ok;
        public UsageBar() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); TabStop = false; Margin = new Padding(0, T.S(4), 0, T.S(4)); }
        public void Set(double fraction, Color color) { _f = Math.Max(0, Math.Min(1, fraction)); _c = color; Invalidate(); }
        protected override void OnPaint(PaintEventArgs e) { var g = e.Graphics; g.Clear(Back.Of(this)); using (var b = new SolidBrush(T.Track)) g.FillRectangle(b, 0, 0, Width, Height); using (var b = new SolidBrush(_c)) g.FillRectangle(b, 0, 0, (int)(Width * _f), Height); }
    }

    /// <summary>Indicador de estado: un punto de color.</summary>
    internal sealed class StateDot : Control
    {
        private Color _c = T.Off;
        public StateDot() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); TabStop = false; }
        public void Set(Color c) { if (c != _c) { _c = c; Invalidate(); } }
        protected override void OnPaint(PaintEventArgs e) { var g = e.Graphics; T.Crisp(g); g.Clear(Back.Of(this)); int d = T.S(10); using (var b = new SolidBrush(_c)) g.FillEllipse(b, 0, (Height - d) / 2, d, d); }
    }

    /// <summary>Categorias de la pantalla de Configuracion (solo dentro de esta pantalla). Teclado: flechas arriba y abajo.</summary>
    internal sealed class CategoryNav : Control
    {
        private readonly List<string> _names = new List<string>(); private readonly Dictionary<int, Color> _dots = new Dictionary<int, Color>(); private int _sel, _hot = -1;
        public Action<int> Chosen;
        public CategoryNav() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true); TabStop = true; Cursor = Cursors.Hand; BackColor = T.Bg; AccessibleName = "Categorías de configuración"; }
        public void SetItems(params string[] names) { _names.Clear(); _names.AddRange(names); Invalidate(); }
        public IReadOnlyList<string> Items { get { return _names; } }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public int Selected { get { return _sel; } set { if (value != _sel) { _sel = value; Invalidate(); } } }
        public void SetDot(int i, Color? c) { Color old; bool had = _dots.TryGetValue(i, out old); if (c.HasValue) { if (!had || old != c.Value) { _dots[i] = c.Value; Invalidate(); } } else if (had) { _dots.Remove(i); Invalidate(); } }
        private int RowH { get { return T.S(32); } }
        private int At(Point p) { int i = (p.Y - T.S(8)) / RowH; return p.Y >= T.S(8) && i < _names.Count ? i : -1; }
        private void Choose(int i) { if (i >= 0 && i < _names.Count) { Selected = i; if (Chosen != null) Chosen(i); } }
        protected override void OnMouseMove(MouseEventArgs e) { int h = At(e.Location); if (h != _hot) { _hot = h; Invalidate(); } base.OnMouseMove(e); }
        protected override void OnMouseLeave(EventArgs e) { _hot = -1; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { Focus(); int h = At(e.Location); if (h >= 0) Choose(h); base.OnMouseDown(e); }
        protected override bool IsInputKey(Keys k) { return k == Keys.Up || k == Keys.Down || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Down) { Choose(_sel + 1); e.Handled = true; } else if (e.KeyCode == Keys.Up) { Choose(_sel - 1); e.Handled = true; } base.OnKeyDown(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Crisp(g); g.Clear(T.Bg);
            for (int i = 0; i < _names.Count; i++)
            {
                var r = new Rectangle(0, T.S(8) + i * RowH, Width, RowH - T.S(2)); bool sel = i == _sel;
                if (sel || i == _hot) using (var b = new SolidBrush(sel ? T.Head : Color.FromArgb(0x29, 0x29, 0x29))) g.FillRectangle(b, r);
                if (sel) using (var b = new SolidBrush(T.Accent)) g.FillRectangle(b, 0, r.Y, T.S(3), r.Height);
                using (var b = new SolidBrush(sel ? Color.White : T.Text)) g.DrawString(_names[i], sel ? T.UiB : T.Ui, b, new RectangleF(T.S(16), r.Y, Width - T.S(34), r.Height), T.Fmt());
                Color dot; if (_dots.TryGetValue(i, out dot)) using (var b = new SolidBrush(dot)) g.FillEllipse(b, Width - T.S(18), r.Y + (r.Height - T.S(8)) / 2, T.S(8), T.S(8));
                if (sel && Focused) using (var p = new Pen(T.Muted) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dot }) g.DrawRectangle(p, r.X + 1, r.Y + 1, r.Width - 3, r.Height - 3);
            }
            using (var p = new Pen(T.Line)) g.DrawLine(p, Width - 1, 0, Width - 1, Height);
        }
    }

    /// <summary>Simbolo con nombre segun las definiciones oficiales de APRS (APRS101 apendice 2 y «symbols-new.txt» de aprs.org, revision del 17/3/2021). La tabla es «/», «\» o el caracter superpuesto (overlay).</summary>
    internal sealed class SymbolChoice
    {
        public readonly string Group, Table, Code, Name;
        public SymbolChoice(string group, string table, string code, string name) { Group = group; Table = table; Code = code; Name = name; }

        public static readonly SymbolChoice[] Catalog =
        {
            new SymbolChoice("Estaciones fijas", "/", "-", "Casa / estación fija"), new SymbolChoice("Estaciones fijas", "/", "y", "Estación con antena Yagi"), new SymbolChoice("Estaciones fijas", "/", "r", "Repetidor"), new SymbolChoice("Estaciones fijas", "/", "_", "Estación meteorológica"),
            new SymbolChoice("iGates", "R", "&", "iGate solo recepción"), new SymbolChoice("iGates", "T", "&", "iGate bidireccional, 1 salto"), new SymbolChoice("iGates", "2", "&", "iGate bidireccional, 2 saltos"), new SymbolChoice("iGates", "I", "&", "iGate genérico"), new SymbolChoice("iGates", "/", "&", "Pasarela HF"),
            new SymbolChoice("Digipeaters", "/", "#", "Digipeater"), new SymbolChoice("Digipeaters", "1", "#", "Digipeater fill-in WIDE1-1"), new SymbolChoice("Digipeaters", "S", "#", "Digipeater WIDEn-N"), new SymbolChoice("Digipeaters", "I", "#", "Digipeater + iGate"),
            new SymbolChoice("Móviles y otras", "/", ">", "Automóvil"), new SymbolChoice("Móviles y otras", "/", "k", "Camión"), new SymbolChoice("Móviles y otras", "/", "<", "Motocicleta"), new SymbolChoice("Móviles y otras", "/", "b", "Bicicleta"), new SymbolChoice("Móviles y otras", "/", "[", "Persona"),
            new SymbolChoice("Móviles y otras", "/", "s", "Barco"), new SymbolChoice("Móviles y otras", "/", "'", "Avioneta"), new SymbolChoice("Móviles y otras", "/", "O", "Globo"),
        };

        public static string NameOf(string table, string code)
        {
            var hit = Catalog.FirstOrDefault(x => x.Table == table && x.Code == code); if (hit != null) return hit.Name;
            var s = AprsSymbol.Parse(table, code); if (!s.Valid) return "Símbolo no válido";
            return s.Name == null ? "Otro símbolo" : s.HasOverlay ? s.Name + " con «" + s.Overlay + "»" : s.Name;
        }
    }

    /// <summary>Pictograma real del simbolo con su denominacion; se usa como boton (elegido o no).</summary>
    internal sealed class SymbolTile : Control
    {
        private string _table = "/", _code = "-", _label = ""; private bool _on, _hot; public bool Compact;
        private static readonly ToolTip Tips = new ToolTip();
        public SymbolTile() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true); TabStop = true; Cursor = Cursors.Hand; Font = T.Small; AccessibleRole = AccessibleRole.PushButton; }
        public string Table { get { return _table; } } public string Code { get { return _code; } } public string Caption { get { return _label; } }
        public void Set(string table, string code, string label) { _table = table; _code = code; _label = label; AccessibleName = label + " (" + table + code + ")"; Tips.SetToolTip(this, SymbolChoice.NameOf(table, code) + "  ·  " + table + code); Invalidate(); }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public bool On { get { return _on; } set { if (value != _on) { _on = value; Invalidate(); } } }
        protected override void OnMouseEnter(EventArgs e) { _hot = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hot = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { OnClick(EventArgs.Empty); e.Handled = true; } base.OnKeyDown(e); }
        protected override bool IsInputKey(Keys k) { return k == Keys.Enter || base.IsInputKey(k); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Crisp(g); g.Clear(Back.Of(this));
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = UiKit.Round(r, T.S(5)))
            {
                using (var b = new SolidBrush(_on ? T.Sel : _hot && Enabled ? T.Head : T.Track)) g.FillPath(b, path);
                using (var p = new Pen(_on || Focused ? T.Accent : T.Line)) g.DrawPath(p, path);
            }
            int d = T.S(24); float cx = Compact ? Width / 2f : T.S(8) + d / 2f;
            SymbolArt.Draw(g, AprsSymbol.Parse(_table, _code), cx, Height / 2f, d);
            if (!Compact) TextRenderer.DrawText(g, _label, Font, new Rectangle(T.S(14) + d, 0, Width - T.S(18) - d, Height), Enabled ? T.Text : T.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }
    }
}
