using System.ComponentModel;
using AprsStation.Core.Audio;
using AprsStation.Core.Model;
using AprsStation.Core.Validation;

namespace AprsStation.AudioSetup;

/// <summary>Pantalla de configuracion de audio (parte del futuro asistente). Controles estandar de WinForms; toda la logica vive en
/// <see cref="AudioSetupModel"/>. Abrirla NO abre dispositivos ni inicializa ASIO: solo muestra el inventario ya enumerado.</summary>
public sealed class AudioSetupForm : Form
{
    private sealed record DevItem(AudioDeviceInfo? Device, string Text) { public override string ToString() => Text; }
    private sealed record ChItem(ChannelOption Option) { public override string ToString() => Option.Label; }

    private readonly AudioSetupModel _m;
    private readonly Func<AudioInventory> _capture;
    private Func<string, bool> _confirm;

    private readonly ListView _list = new() { View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false, Dock = DockStyle.Fill, ShowGroups = true };
    private readonly CheckBox _showHidden = new() { Text = "Mostrar desconectados, desactivados e históricos", AutoSize = true };
    private readonly Button _refresh = new() { Text = "Actualizar lista", AutoSize = true };
    private readonly Button _detect = new() { Text = "Detectar canales ASIO…", AutoSize = true };
    private readonly Label _legend = new() { AutoSize = true, ForeColor = SystemColors.GrayText, MaximumSize = new Size(960, 0),
        Text = "Soportado / Planificado / No soportado = lo que el motor puede hacer con esa API. «Detectado, no verificado» = el dispositivo no se ha abierto ni probado." };
    private readonly Button _radio = new() { Text = "Radio y PTT…", AutoSize = true, Visible = false };
    private readonly ToolTip _tip = new();

    private readonly ComboBox _inDev = NewCombo(), _outDev = NewCombo(), _inCh = NewCombo(), _outCh = NewCombo();
    private readonly NumericUpDown _inNum = NewNum(), _outNum = NewNum();
    private readonly Label _inInfo = NewInfo(), _outInfo = NewInfo();
    private readonly ListBox _issues = new() { Dock = DockStyle.Fill, IntegralHeight = false };
    private readonly Label _status = new() { AutoSize = true };
    private readonly Button _save = new() { Text = "Guardar", AutoSize = true };
    private readonly Button _close = new() { Text = "Cerrar", AutoSize = true };
    private bool _loading;

    private static ComboBox NewCombo() => new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, DropDownWidth = 520 };
    private static NumericUpDown NewNum() => new() { Minimum = 1, Maximum = 128, Value = 1, Width = 70 };
    private static Label NewInfo() => new() { AutoSize = true, MaximumSize = new Size(470, 0), ForeColor = SystemColors.GrayText };

    public AudioSetupForm(AudioSetupModel model, Func<AudioInventory> capture, Func<string, bool>? confirm = null, Action? openRadio = null)
    {
        _m = model; _capture = capture;
        _confirm = confirm ?? (text => MessageBox.Show(this, text, "Detectar canales ASIO", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes);
        Text = $"APRS Station 2.0 · Audio · perfil «{_m.ProfileId}»";
        AutoScaleMode = AutoScaleMode.Dpi; Font = SystemFonts.MessageBoxFont ?? Font;
        MinimumSize = new Size(920, 640); Size = new Size(1040, 760); StartPosition = FormStartPosition.CenterScreen;
        BuildLayout();
        _showHidden.CheckedChanged += (_, _) => { if (_loading) return; _m.ShowHidden = _showHidden.Checked; RebuildAll(); };
        _refresh.Click += (_, _) => RefreshInventory();
        _detect.Click += (_, _) => { if (_list.SelectedItems.Count == 1 && _list.SelectedItems[0].Tag is AudioDeviceInfo d && d.Api == AudioApi.Asio) DetectAsio(d); };
        _list.SelectedIndexChanged += (_, _) => UpdateDetectButton();
        _inDev.SelectedIndexChanged += (_, _) => { if (!_loading) { OnDeviceChosen(AudioDirection.Input); } };
        _outDev.SelectedIndexChanged += (_, _) => { if (!_loading) { OnDeviceChosen(AudioDirection.Output); } };
        _inCh.SelectedIndexChanged += (_, _) => { if (!_loading && _inCh.SelectedItem is ChItem c) { _m.SetInputChannel(c.Option.Index); RefreshStatus(); } };
        _outCh.SelectedIndexChanged += (_, _) => { if (!_loading && _outCh.SelectedItem is ChItem c) { _m.SetOutputChannel(c.Option.Index); RefreshStatus(); } };
        _inNum.ValueChanged += (_, _) => { if (!_loading) { _m.SetInputChannel((int)_inNum.Value - 1); RefreshStatus(); } };
        _outNum.ValueChanged += (_, _) => { if (!_loading) { _m.SetOutputChannel((int)_outNum.Value - 1); RefreshStatus(); } };
        _save.Click += (_, _) => { SaveNow(out var msg); _status.Text = msg; };
        _close.Click += (_, _) => Close();
        if (openRadio != null) { _radio.Visible = true; _radio.Click += (_, _) => openRadio(); }
        RebuildAll();
    }

    private bool _inventoryOnly; private Control? _selection;
    /// <summary>Dentro de la aplicacion: solo inventario y deteccion ASIO (la entrada y la salida se eligen en Configuracion › Radio y audio).</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool InventoryOnly
    {
        get => _inventoryOnly;
        set { _inventoryOnly = value; if (_selection != null) _selection.Visible = !value; if (value) Text = "APRS Station 2.0 · Inventario de audio y detección ASIO"; _list.ShowGroups = !value; RebuildAll(); }
    }

    // ---------------------------------------------------------------- interfaz programable (usada por las pruebas)
    public AudioSetupModel GetModel() => _m;
    public void SetConfirmHook(Func<string, bool> confirm) => _confirm = confirm;
    public int ListedDeviceCount() => _list.Items.Count;
    public string[] GroupTitles() => _list.Groups.Cast<ListViewGroup>().Select(g => g.Header).ToArray();
    public string[] IssueTexts() => _issues.Items.Cast<object>().Select(o => o.ToString() ?? "").ToArray();
    public bool DetectButtonEnabled() => _detect.Enabled;
    public string StatusText() => _status.Text;

    public void ChooseInput(AudioDeviceInfo? d, int channel = 0) { _m.SelectInput(d, channel); RebuildAll(); }
    public void ChooseOutput(AudioDeviceInfo? d, int channel = 0) { _m.SelectOutput(d, channel); RebuildAll(); }

    public void RefreshInventory()
    {
        var old = Cursor; Cursor = Cursors.WaitCursor;
        try { _m.SetInventory(_capture()); RebuildAll(); } finally { Cursor = old; }
    }

    public bool SaveNow(out string message)
    {
        var r = _m.Save();
        RebuildAll();
        message = r.Saved ? "Guardado en el perfil." : "No se guardó: " + (r.Issues.FirstOrDefault(i => i.Severity == Severity.Error)?.Message ?? "revise los avisos.");
        _status.Text = message; _status.ForeColor = r.Saved ? Color.FromArgb(0x3D, 0xA8, 0x62) : Color.FromArgb(0xE5, 0x48, 0x4D);
        return r.Saved;
    }

    public void DetectAsio(AudioDeviceInfo d)
    {
        if (!_m.Detector.IsAvailable) { _status.Text = _m.Detector.UnavailableReason; _status.ForeColor = Color.FromArgb(0xE5, 0x48, 0x4D); return; }
        bool ok = _confirm(AudioSetupModel.AsioWarningText);
        var r = _m.DetectChannels(d, ok);
        _status.Text = r.Message; _status.ForeColor = r.Outcome == DetectOutcome.Detected ? Color.FromArgb(0x3D, 0xA8, 0x62) : Color.FromArgb(0xE5, 0x48, 0x4D);
        RebuildAll();
    }

    /// <summary>Dibuja el formulario en un mapa de bits (para revisar el aspecto). Lo muestra un instante FUERA de la pantalla visible.</summary>
    public Bitmap Render()
    {
        StartPosition = FormStartPosition.Manual; Location = new Point(-20000, -20000); ShowInTaskbar = false;
        Show(); Application.DoEvents(); PerformLayout(); Application.DoEvents();
        var bmp = new Bitmap(Width, Height); DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
        Hide(); return bmp;
    }

    // ---------------------------------------------------------------- construccion
    private void BuildLayout()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(10) };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 46));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 24));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        bar.Controls.AddRange(new Control[] { _showHidden, _refresh, _detect, _radio });
        var top = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1 };
        top.Controls.Add(bar); top.Controls.Add(_legend);
        root.Controls.Add(top, 0, 0);

        foreach (var (t, w) in new[] { ("Dispositivo", 270), ("Dirección", 100), ("Canales", 130), ("Estado", 110), ("Capacidad RX", 150), ("Capacidad TX", 130), ("Verificación", 180) })
            _list.Columns.Add(t, w);
        _list.Columns[_list.Columns.Count - 1].Width = -2;   // la última columna ocupa el resto
        root.Controls.Add(_list, 0, 1);

        var sel = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2 };
        sel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50)); sel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        sel.Controls.Add(MakeBox("Entrada RX (recepción)", _inDev, _inCh, _inNum, _inInfo), 0, 0);
        sel.Controls.Add(MakeBox("Salida TX (transmisión)", _outDev, _outCh, _outNum, _outInfo), 1, 0);
        root.Controls.Add(sel, 0, 2); _selection = sel;

        root.Controls.Add(new Label { Text = "Avisos y errores de validación", AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(0, 8, 0, 2) }, 0, 3);
        root.Controls.Add(_issues, 0, 4);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        buttons.Controls.AddRange(new Control[] { _close, _save, _status });
        root.Controls.Add(buttons, 0, 5);
        Controls.Add(root);
        AcceptButton = _save; CancelButton = _close;
    }

    private GroupBox MakeBox(string title, ComboBox dev, ComboBox ch, NumericUpDown num, Label info)
    {
        var g = new GroupBox { Text = title, Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(8), Margin = new Padding(0, 6, 6, 0) };
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2 };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t.Controls.Add(new Label { Text = "Dispositivo", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0); t.Controls.Add(dev, 1, 0);
        t.Controls.Add(new Label { Text = "Canal", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
        var chPanel = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false };
        ch.Dock = DockStyle.None; ch.Width = 300; chPanel.Controls.Add(ch); chPanel.Controls.Add(num);
        t.Controls.Add(chPanel, 1, 1);
        t.SetColumnSpan(info, 2); t.Controls.Add(info, 0, 2);
        g.Controls.Add(t); return g;
    }

    // ---------------------------------------------------------------- refresco
    private void RebuildAll()
    {
        _loading = true;
        try
        {
            _showHidden.Checked = _m.ShowHidden;
            RebuildList(); RebuildCombo(_inDev, _inCh, _inNum, _inInfo, _m.Input, AudioDirection.Input); RebuildCombo(_outDev, _outCh, _outNum, _outInfo, _m.Output, AudioDirection.Output);
        }
        finally { _loading = false; }
        RefreshStatus(); UpdateDetectButton();
    }

    private void RebuildList()
    {
        var selId = (_list.SelectedItems.Count == 1 ? _list.SelectedItems[0].Tag as AudioDeviceInfo : null)?.Id;
        _list.BeginUpdate(); _list.Items.Clear(); _list.Groups.Clear();
        foreach (var g in _m.Groups())
        {
            var grp = new ListViewGroup(g.Key.ToString().ToUpperInvariant() == "WINMM" ? $"WinMM ({g.Count()})" : g.Key == AudioApi.Asio ? $"ASIO ({g.Count()})" : $"WASAPI ({g.Count()})", HorizontalAlignment.Left);
            _list.Groups.Add(grp);
            foreach (var d in g)
            {
                var dir = d.Direction == (AudioDirection.Input | AudioDirection.Output) ? "Entrada y salida" : d.Direction == AudioDirection.Input ? "Entrada" : "Salida";
                var it = new ListViewItem(new[] { (_inventoryOnly ? ApiLabel(d.Api) + " · " : "") + d.Name + (d.IsDefault ? "  (predeterminado)" : ""), dir, _m.ChannelsText(d), AudioSetupModel.StateText(d),
                    AudioSetupModel.SupportText(d.RxSupport), AudioSetupModel.SupportText(d.TxSupport), AudioSetupModel.VerificationText(d) }) { Group = grp, Tag = d };
                if (AudioSetupModel.IsHidden(d)) it.ForeColor = SystemColors.GrayText;
                _list.Items.Add(it); if (d.Id == selId) it.Selected = true;
            }
        }
        _list.EndUpdate();
    }

    private void RebuildCombo(ComboBox dev, ComboBox ch, NumericUpDown num, Label info, EndpointChoice c, AudioDirection dir)
    {
        dev.Items.Clear();
        dev.Items.Add(new DevItem(null, "(sin selección)"));
        foreach (var d in _m.DevicesFor(dir)) dev.Items.Add(new DevItem(d, $"{ApiLabel(d.Api)} · {d.Name}"));
        int idx = 0;
        if (c.Device != null)
        {
            idx = dev.Items.Cast<DevItem>().ToList().FindIndex(x => x.Device != null && x.Device.Api == c.Device.Api && x.Device.Id == c.Device.Id);
            if (idx < 0) { dev.Items.Add(new DevItem(c.Device, $"{ApiLabel(c.Device.Api)} · {c.Device.Name} (oculto)")); idx = dev.Items.Count - 1; }
        }
        dev.SelectedIndex = idx;

        ch.Items.Clear(); ch.Visible = false; num.Visible = false;
        if (c.Device != null)
        {
            var opts = _m.ChannelsFor(c.Device, dir);
            if (opts.Count > 0)
            {
                ch.Visible = true; foreach (var o in opts) ch.Items.Add(new ChItem(o));
                ch.SelectedIndex = Math.Clamp(c.Channel, 0, ch.Items.Count - 1);
                if (c.Channel >= opts.Count) ch.SelectedIndex = -1;
            }
            else { num.Visible = true; num.Value = Math.Clamp(c.Channel + 1, 1, 128); }   // ASIO sin detectar: número manual, marcado como no verificado
        }
        var lines = new List<string>();
        if (c.Unresolved != null) lines.Add($"Guardado: «{c.Unresolved.DeviceName}» ({c.Unresolved.Api}) — no disponible.");
        else if (c.Device != null)
        {
            var d = c.Device;
            lines.Add($"{ApiLabel(d.Api)} · {AudioSetupModel.StateText(d)} · canales: {_m.ChannelsText(d)}");
            lines.Add($"Motor: RX {AudioSetupModel.SupportText(d.RxSupport)} · TX {AudioSetupModel.SupportText(d.TxSupport)} · {AudioSetupModel.VerificationText(d)}");
            if (d.Api == AudioApi.Asio)
            {
                var det = _m.DetectionFor(d);
                if (det == null) lines.Add("Canal sin verificar: use «Detectar canales ASIO…» (" + (_m.Detector.IsAvailable ? "pide confirmación" : "deshabilitado") + ").");
                else lines.Add($"Detectado el {det.DetectedAtUtc.ToLocalTime():dd/MM/yyyy HH:mm}: {det.SampleRate:0} Hz, búfer {det.BufferSize}" +
                               (det.Caps is { } k ? $" (mín. {k.BufferMin}, máx. {k.BufferMax}), latencia {k.LatencyInSamples}/{k.LatencyOutSamples} muestras, frecuencias {string.Join(" ", k.SupportedRates.Select(r => r.ToString("0")))}" : ""));
            }
        }
        if (c.Note != null) lines.Add(c.Note);
        info.Text = string.Join("\n", lines);
    }

    private void OnDeviceChosen(AudioDirection dir)
    {
        var combo = dir == AudioDirection.Input ? _inDev : _outDev;
        if (combo.SelectedItem is not DevItem item) return;
        var cur = dir == AudioDirection.Input ? _m.Input : _m.Output;
        if (item.Device == null && cur.Device == null && cur.Unresolved == null) return;
        if (dir == AudioDirection.Input) _m.SelectInput(item.Device, 0); else _m.SelectOutput(item.Device, 0);
        RebuildAll();
    }

    private void RefreshStatus()
    {
        _issues.Items.Clear();
        var issues = _m.Check();
        foreach (var i in issues) _issues.Items.Add((i.Severity == Severity.Error ? "ERROR  " : "Aviso  ") + i.Message);
        if (issues.Count == 0) _issues.Items.Add("Sin avisos.");
        _save.Enabled = !issues.Any(i => i.Severity == Severity.Error);
    }

    private void UpdateDetectButton()
    {
        bool asioSelected = _list.SelectedItems.Count == 1 && _list.SelectedItems[0].Tag is AudioDeviceInfo { Api: AudioApi.Asio };
        _detect.Enabled = asioSelected && _m.Detector.IsAvailable;
        _tip.SetToolTip(_detect, !_m.Detector.IsAvailable ? _m.Detector.UnavailableReason : asioSelected ? "Inicializa el driver ASIO seleccionado (pide confirmación)." : "Seleccione un driver ASIO de la lista.");
    }

    private static string ApiLabel(AudioApi a) => a switch { AudioApi.WinMM => "WinMM", AudioApi.Wasapi => "WASAPI", AudioApi.Asio => "ASIO", _ => a.ToString() };
}
