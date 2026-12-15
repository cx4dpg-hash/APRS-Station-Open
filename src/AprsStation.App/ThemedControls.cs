// Controles del tema oscuro que faltaban para las pantallas de configuracion (numero, casilla, pestanas, campo de texto, indicador de verificacion). Usan los mismos colores y fuentes que el resto de
// la aplicacion (clase T) y el mismo estilo plano de FlatBtn / ThemedChoice / PanelBox: no son un segundo sistema de diseno.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using AprsStation.Core.Radio;

namespace AprsStation.App
{
    /// <summary>Ayudas nativas del tema oscuro de Windows: barras de desplazamiento oscuras y barra de titulo oscura.</summary>
    internal static class DarkNative
    {
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] private static extern int SetWindowTheme(IntPtr hwnd, string app, string ids);
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);

        public static void Scrollbars(Control c)
        {
            Action apply = () => { try { SetWindowTheme(c.Handle, "DarkMode_Explorer", null); } catch (Exception) { } };
            if (c.IsHandleCreated) apply(); c.HandleCreated += (s, e) => apply();
        }

        public static void TitleBar(Form f)
        {
            Action apply = () => { try { int v = 1; DwmSetWindowAttribute(f.Handle, 20, ref v, 4); } catch (Exception) { } };
            if (f.IsHandleCreated) apply(); f.HandleCreated += (s, e) => apply();
        }
    }

    /// <summary>Campo numerico oscuro: texto editable (sin borde del sistema) y flechas arriba/abajo del tema. Rueda, flechas del teclado e Intro confirman. Misma interfaz que NumericUpDown (Minimum, Maximum, Increment, DecimalPlaces, Value, ValueChanged).</summary>
    internal sealed class ThemedNumber : Control
    {
        private readonly TextBox _tb = new TextBox { BorderStyle = BorderStyle.None, TextAlign = HorizontalAlignment.Right };
        private decimal _v, _min, _max = 100, _inc = 1; private int _dp; private bool _hotUp, _hotDn;
        public event EventHandler ValueChanged;

        public ThemedNumber()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Font = T.Ui; Height = T.S(24); Width = T.S(92); BackColor = T.Track; ForeColor = T.Text; TabStop = false;
            _tb.BackColor = T.Track; _tb.ForeColor = T.Text; _tb.Font = T.Ui; Controls.Add(_tb);
            _tb.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Up) { Step(1); e.Handled = true; } else if (e.KeyCode == Keys.Down) { Step(-1); e.Handled = true; }
                else if (e.KeyCode == Keys.Enter) { Commit(); e.Handled = true; e.SuppressKeyPress = true; }
            };
            _tb.Leave += (s, e) => Commit(); _tb.GotFocus += (s, e) => Invalidate(); _tb.LostFocus += (s, e) => Invalidate();
            _tb.MouseWheel += (s, e) => Step(e.Delta > 0 ? 1 : -1);
            Fit(); Show_();
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public decimal Minimum { get { return _min; } set { _min = value; Value = _v; } }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public decimal Maximum { get { return _max; } set { _max = value; Value = _v; } }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public decimal Increment { get { return _inc; } set { _inc = value; } }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public int DecimalPlaces { get { return _dp; } set { _dp = value; Show_(); } }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public decimal Value
        {
            get { return _v; }
            set
            {
                decimal n = Math.Round(Math.Max(_min, Math.Min(_max, value)), _dp); bool changed = n != _v; _v = n; Show_();
                if (changed) { var h = ValueChanged; if (h != null) h(this, EventArgs.Empty); }
            }
        }

        /// <summary>Confirma el texto escrito que aun no se haya aplicado (al guardar sin salir del campo).</summary>
        public void Flush() { Commit(); }
        private void Show_() { _tb.Text = _v.ToString("F" + _dp, CultureInfo.CurrentCulture); }
        private void Step(int dir) { Commit(); Value = _v + dir * _inc; }
        private void Commit()
        {
            decimal d; var t = _tb.Text.Trim();
            if (AprsStation.Core.Model.NumberInput.TryParse(t, _dp, CultureInfo.CurrentCulture, out d) && (_dp == 0 || (d >= _min && d <= _max))) Value = d; else Show_();     // un decimal fuera de rango no se recorta (una frecuencia mal escrita acababa en el maximo)
        }
        private void Fit() { int aw = T.S(18); _tb.SetBounds(T.S(5), Math.Max(0, (Height - _tb.PreferredHeight) / 2), Math.Max(10, Width - aw - T.S(8)), _tb.PreferredHeight); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); Fit(); }
        protected override void OnEnabledChanged(EventArgs e) { _tb.Enabled = Enabled; Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnMouseMove(MouseEventArgs e) { bool onArr = e.X >= Width - T.S(18); bool u = onArr && e.Y < Height / 2, d = onArr && e.Y >= Height / 2; if (u != _hotUp || d != _hotDn) { _hotUp = u; _hotDn = d; Invalidate(); } base.OnMouseMove(e); }
        protected override void OnMouseLeave(EventArgs e) { _hotUp = _hotDn = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left && e.X >= Width - T.S(18)) Step(e.Y < Height / 2 ? 1 : -1); base.OnMouseDown(e); }
        protected override void OnMouseWheel(MouseEventArgs e) { Step(e.Delta > 0 ? 1 : -1); base.OnMouseWheel(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Crisp(g); g.Clear(Enabled ? T.Track : T.Bg);
            int aw = T.S(18); var arr = new Rectangle(Width - aw, 0, aw, Height);
            using (var b = new SolidBrush(T.Head)) g.FillRectangle(b, arr);
            if (_hotUp) using (var b = new SolidBrush(T.Sel)) g.FillRectangle(b, arr.X, 0, aw, Height / 2);
            if (_hotDn) using (var b = new SolidBrush(T.Sel)) g.FillRectangle(b, arr.X, Height / 2, aw, Height - Height / 2);
            Color c = Enabled ? T.Muted : T.Line; float cx = arr.X + aw / 2f, w = T.S(3.5f);
            using (var b = new SolidBrush(c))
            {
                g.FillPolygon(b, new[] { new PointF(cx - w, Height / 4f + w / 2), new PointF(cx + w, Height / 4f + w / 2), new PointF(cx, Height / 4f - w / 2) });
                g.FillPolygon(b, new[] { new PointF(cx - w, Height * 0.75f - w / 2), new PointF(cx + w, Height * 0.75f - w / 2), new PointF(cx, Height * 0.75f + w / 2) });
            }
            using (var p = new Pen(T.Line)) { g.DrawLine(p, arr.X, 0, arr.X, Height); g.DrawLine(p, arr.X, Height / 2, Width, Height / 2); }
            using (var p = new Pen(_tb.Focused ? T.Accent : T.Line)) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
        }
    }

    internal static class Back
    {
        /// <summary>Color de fondo real de un control transparente: el del primer ascendiente opaco (los paneles de disposicion son transparentes).</summary>
        public static Color Of(Control c) { for (var p = c == null ? null : c.Parent; p != null; p = p.Parent) if (p.BackColor.A == 255) return p.BackColor; return T.Bg; }
    }

    /// <summary>Casilla oscura con texto que se ajusta al ancho. Misma interfaz que CheckBox (Checked, CheckedChanged).</summary>
    internal sealed class ThemedCheck : Control
    {
        private bool _checked, _hot;
        public event EventHandler CheckedChanged;

        public ThemedCheck()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.SupportsTransparentBackColor, true);
            Font = T.Ui; TabStop = true; Cursor = Cursors.Hand; AutoSize = true; BackColor = Color.Transparent; ForeColor = T.Text;
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool Checked { get { return _checked; } set { if (value == _checked) return; _checked = value; Invalidate(); var h = CheckedChanged; if (h != null) h(this, EventArgs.Empty); } }

        public override Size GetPreferredSize(Size proposed)
        {
            int maxW = MaximumSize.Width > 0 ? MaximumSize.Width : (proposed.Width > 0 && proposed.Width < 100000 ? proposed.Width : 600);
            int box = T.S(16) + T.S(8); var sz = TextRenderer.MeasureText(Text, Font, new Size(Math.Max(40, maxW - box), 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
            return new Size(box + sz.Width + 2, Math.Max(T.S(20), sz.Height + T.S(4)));
        }
        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); PerformLayout(); Invalidate(); }
        protected override void OnMouseEnter(EventArgs e) { _hot = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hot = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnClick(EventArgs e) { Focus(); if (Enabled) Checked = !_checked; base.OnClick(e); }
        protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Space) { Checked = !_checked; e.Handled = true; } base.OnKeyDown(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnEnabledChanged(EventArgs e) { Cursor = Enabled ? Cursors.Hand : Cursors.Default; Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Crisp(g);
            g.Clear(Back.Of(this));
            int box = T.S(16), y = T.S(2); var r = new Rectangle(0, y, box, box);
            using (var b = new SolidBrush(!Enabled ? T.Bg : _checked ? T.Sel : T.Track)) g.FillRectangle(b, r);
            using (var p = new Pen(!Enabled ? T.Line : Focused || _checked ? T.Accent : _hot ? T.Muted : T.Line)) g.DrawRectangle(p, r.X, r.Y, r.Width - 1, r.Height - 1);
            if (_checked) using (var p = new Pen(Enabled ? T.Ok : T.Off, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                g.DrawLines(p, new[] { new PointF(r.X + box * 0.2f, r.Y + box * 0.52f), new PointF(r.X + box * 0.42f, r.Y + box * 0.74f), new PointF(r.X + box * 0.8f, r.Y + box * 0.26f) });
            TextRenderer.DrawText(g, Text, Font, new Rectangle(box + T.S(8), 0, Width - box - T.S(8), Height), Enabled ? T.Text : T.Off, TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.Top);
        }
    }

    /// <summary>Campo de texto oscuro de una linea (TextBox sin borde del sistema dentro de un marco del tema).</summary>
    internal sealed class ThemedInput : Control
    {
        private readonly TextBox _tb = new TextBox { BorderStyle = BorderStyle.None };
        public ThemedInput()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Font = T.Ui; Height = T.S(24); BackColor = T.Track; _tb.BackColor = T.Track; _tb.ForeColor = T.Text; _tb.Font = T.Ui; Controls.Add(_tb);
            _tb.TextChanged += (s, e) => OnTextChanged(e); _tb.GotFocus += (s, e) => Invalidate(); _tb.LostFocus += (s, e) => Invalidate();
        }
        public override string Text { get { return _tb.Text; } set { if (_tb.Text != value) _tb.Text = value; } }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public int MaxLength { get { return _tb.MaxLength; } set { _tb.MaxLength = value; } }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public bool UseSystemPasswordChar { get { return _tb.UseSystemPasswordChar; } set { _tb.UseSystemPasswordChar = value; } }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public CharacterCasing Casing { get { return _tb.CharacterCasing; } set { _tb.CharacterCasing = value; } }
        /// <summary>Solo lectura legible (a diferencia de deshabilitado, el texto se puede seleccionar y copiar).</summary>
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public bool ReadOnly { get { return _tb.ReadOnly; } set { _tb.ReadOnly = value; BackColor = _tb.BackColor = value ? T.Panel : T.Track; _tb.ForeColor = value ? T.Muted : T.Text; Invalidate(); } }
        protected override void OnResize(EventArgs e) { base.OnResize(e); _tb.SetBounds(T.S(6), Math.Max(0, (Height - _tb.PreferredHeight) / 2), Math.Max(10, Width - T.S(12)), _tb.PreferredHeight); }
        protected override void OnEnabledChanged(EventArgs e) { _tb.Enabled = Enabled; Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.Clear(!Enabled ? T.Bg : ReadOnly ? T.Panel : T.Track);
            using (var p = new Pen(_tb.Focused ? T.Accent : T.Line)) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
        }
    }

    /// <summary>Pestanas del tema (cabecera propia + paginas): la seleccionada con la barra de acento, como la navegacion de la ventana principal.</summary>
    internal sealed class ThemedTabs : Panel
    {
        private readonly List<string> _names = new List<string>(); private readonly List<Panel> _pages = new List<Panel>(); private int _sel, _hot = -1;
        public event EventHandler SelectedIndexChanged;
        public static int HeaderH { get { return T.S(32); } }

        public ThemedTabs() { DoubleBuffered = true; ResizeRedraw = true; BackColor = T.Bg; Padding = new Padding(0, HeaderH, 0, 0); }

        public Panel AddPage(string title)
        {
            var p = new Panel { Dock = DockStyle.Fill, BackColor = T.Bg, Visible = _pages.Count == 0 };
            _pages.Add(p); _names.Add(title); Controls.Add(p); Invalidate(); return p;
        }
        public int TabCount { get { return _pages.Count; } }
        public string[] TabNames { get { return _names.ToArray(); } }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int SelectedIndex
        {
            get { return _sel; }
            set
            {
                if (value < 0 || value >= _pages.Count || value == _sel) return; _sel = value;
                for (int i = 0; i < _pages.Count; i++) _pages[i].Visible = i == _sel;
                Invalidate(); var h = SelectedIndexChanged; if (h != null) h(this, EventArgs.Empty);
            }
        }

        private Rectangle TabRect(int i)
        {
            int x = 0; for (int k = 0; k < i; k++) x += TabW(k);
            return new Rectangle(x, 0, TabW(i), HeaderH);
        }
        private int TabW(int i) { return TextRenderer.MeasureText(_names[i], T.UiB).Width + T.S(36); }
        private int HitTab(Point p) { for (int i = 0; i < _pages.Count; i++) if (TabRect(i).Contains(p)) return i; return -1; }
        protected override void OnMouseMove(MouseEventArgs e) { int h = HitTab(e.Location); if (h != _hot) { _hot = h; Invalidate(new Rectangle(0, 0, Width, HeaderH)); Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; } base.OnMouseMove(e); }
        protected override void OnMouseLeave(EventArgs e) { _hot = -1; Invalidate(new Rectangle(0, 0, Width, HeaderH)); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { int h = HitTab(e.Location); if (h >= 0) SelectedIndex = h; base.OnMouseDown(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Crisp(g);
            using (var b = new SolidBrush(T.Bg)) g.FillRectangle(b, 0, 0, Width, HeaderH);
            for (int i = 0; i < _pages.Count; i++)
            {
                var r = TabRect(i); bool sel = i == _sel;
                using (var b = new SolidBrush(sel ? T.Head : i == _hot ? Color.FromArgb(0x2E, 0x2E, 0x2E) : T.Bg)) g.FillRectangle(b, r);
                if (sel) using (var b = new SolidBrush(T.Accent)) g.FillRectangle(b, r.X, 0, r.Width, T.S(3));
                using (var b = new SolidBrush(sel ? Color.White : T.Muted)) g.DrawString(_names[i], sel ? T.UiB : T.Ui, b, new RectangleF(r.X, T.S(2), r.Width, r.Height - T.S(2)), T.Fmt(StringAlignment.Center));
            }
            using (var p = new Pen(T.Line)) g.DrawLine(p, 0, HeaderH - 1, Width, HeaderH - 1);
        }
    }

    /// <summary>Indicador de verificacion del PTT: gris (sin verificar), actividad (probando), verde con ✔ (serie correcta: aro; confirmado por el usuario: relleno), ambar (aviso) o rojo (error / liberacion no confirmada).</summary>
    internal sealed class CheckBadge : Control
    {
        private PttCheckKind _kind = PttCheckKind.Unverified; private double _phase;
        public PttCheckKind Kind { get { return _kind; } }
        public CheckBadge() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true); Size = new Size(T.S(28), T.S(28)); BackColor = Color.Transparent; }
        public void Set(PttCheckKind k) { if (k != _kind) { _kind = k; Invalidate(); } }
        /// <summary>Latido del indicador de actividad (solo mientras se prueba).</summary>
        public void Pulse(DateTime now) { if (_kind == PttCheckKind.Testing) { _phase = (now.Ticks / 10000 % 800) / 800.0; Invalidate(); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Crisp(g); g.Clear(Back.Of(this));
            int s = Math.Min(Width, Height) - T.S(4); var r = new Rectangle((Width - s) / 2, (Height - s) / 2, s, s); float u = s / 16f;
            switch (_kind)
            {
                case PttCheckKind.Unverified:
                    using (var p = new Pen(T.Off, 2f)) { g.DrawEllipse(p, r); g.DrawLine(p, r.X + 4 * u, r.Y + 8 * u, r.X + 12 * u, r.Y + 8 * u); }
                    break;
                case PttCheckKind.Testing:
                    {
                        double a = 0.35 + 0.65 * (0.5 + 0.5 * Math.Sin(_phase * 2 * Math.PI));
                        using (var p = new Pen(T.Accent, 2f)) g.DrawEllipse(p, r);
                        using (var b = new SolidBrush(Color.FromArgb((int)(255 * a), T.Accent))) g.FillEllipse(b, r.X + 4 * u, r.Y + 4 * u, 8 * u, 8 * u);
                    }
                    break;
                case PttCheckKind.SerialOk:
                    using (var p = new Pen(T.Ok, 2f)) { g.DrawEllipse(p, r); DrawTick(g, p, r, u); }
                    break;
                case PttCheckKind.UserConfirmed:
                    using (var b = new SolidBrush(T.Ok)) g.FillEllipse(b, r);
                    using (var p = new Pen(Color.White, 2.2f)) DrawTick(g, p, r, u);
                    break;
                case PttCheckKind.Warning:
                    using (var b = new SolidBrush(T.Warn)) g.FillPolygon(b, new[] { new PointF(r.X + 8 * u, r.Y + 1 * u), new PointF(r.X + 15.5f * u, r.Y + 14.5f * u), new PointF(r.X + 0.5f * u, r.Y + 14.5f * u) });
                    using (var p = new Pen(Color.FromArgb(0x14, 0x15, 0x17), 2f)) { g.DrawLine(p, r.X + 8 * u, r.Y + 6 * u, r.X + 8 * u, r.Y + 10 * u); g.DrawLine(p, r.X + 8 * u, r.Y + 12.2f * u, r.X + 8 * u, r.Y + 12.3f * u); }
                    break;
                default:
                    using (var b = new SolidBrush(T.Bad)) g.FillEllipse(b, r);
                    using (var p = new Pen(Color.White, 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round }) { g.DrawLine(p, r.X + 5 * u, r.Y + 5 * u, r.X + 11 * u, r.Y + 11 * u); g.DrawLine(p, r.X + 11 * u, r.Y + 5 * u, r.X + 5 * u, r.Y + 11 * u); }
                    break;
            }
        }
        private static void DrawTick(Graphics g, Pen p, Rectangle r, float u)
        {
            p.StartCap = LineCap.Round; p.EndCap = LineCap.Round; p.LineJoin = LineJoin.Round;
            g.DrawLines(p, new[] { new PointF(r.X + 4 * u, r.Y + 8.5f * u), new PointF(r.X + 7 * u, r.Y + 11.5f * u), new PointF(r.X + 12.5f * u, r.Y + 5 * u) });
        }
    }
}
