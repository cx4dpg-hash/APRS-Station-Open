// Configuracion › Transmision › Digipeater: modalidad, rutas admitidas, indicativos excluidos, limites y estado. El operador no escribe expresiones ni comandos.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using AprsStation.Core.Model;

namespace AprsStation.App
{
    internal sealed partial class ProfileEditorForm
    {
        internal readonly ThemedChoice DigiMode = SettingsUi.Choice(420, "Desactivado", "Fill-in: cobertura local (WIDE1-1)", "Regional: cobertura amplia (WIDEn-N)");
        internal readonly ThemedCheck DigiWide1 = SettingsUi.Check("Atender también WIDE1-1");
        internal readonly ThemedChoice DigiWide2 = SettingsUi.Choice(260, "WIDE2-1 y WIDE2-2", "Solo WIDE2-1", "Ninguna");
        internal readonly ThemedInput DigiExcluded = SettingsUi.Input(420, 200), DigiOther = SettingsUi.Input(420, 100);
        internal readonly ThemedNumber DigiPerMin = SettingsUi.Number(1, 20), DigiPerHour = SettingsUi.Number(1, 360), DigiExpiry = SettingsUi.Number(2, 30), DigiHops = SettingsUi.Number(1, 7);
        private readonly FlatBtn _digiAdv = SettingsUi.Button("Opciones avanzadas ▸");
        private readonly Label _digiRoutes = SettingsUi.Value(), _digiNote = SettingsUi.Hint("");
        private SettingRow _rDigiRoutes, _rDigiWide, _rDigiExcluded, _rDigiOther, _rDigiPerMin, _rDigiPerHour, _rDigiExpiry, _rDigiHops;
        private bool _digiAdvOpen; private string _loadedDigi = "";

        /// <summary>Estado operativo del digipeater para el perfil editado (lo da la ventana principal).</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Func<string, string> DigiStatus { get; set; }

        private void BuildDigipeater(FlowLayoutPanel p)
        {
            p.Controls.Add(SettingsUi.Header("Digipeater"));
            Row(p, "Modalidad", "tx.digipeater.enabled,tx.digipeater.mode", DigiMode);
            Row(p, "Estado", "tx.digipeater", _digiState);
            _rDigiRoutes = Row(p, "Rutas admitidas", "", _digiRoutes);
            _rDigiWide = Row(p, "Rutas admitidas", "tx.digipeater.aliases", DigiWide2, DigiWide1);
            _rDigiExcluded = Row(p, "Indicativos excluidos", "tx.digipeater.excluded", DigiExcluded);
            p.Controls.Add(_digiNote);
            p.Controls.Add(_digiAdv);
            _rDigiPerMin = Row(p, "Máximo por minuto", "tx.digipeater.maxPerMinute", DigiPerMin);
            _rDigiPerHour = Row(p, "Máximo por hora", "tx.digipeater.maxPerHour", DigiPerHour);
            _rDigiExpiry = Row(p, "Caducidad (segundos)", "tx.digipeater.expirySeconds", DigiExpiry);
            _rDigiHops = Row(p, "Saltos pedidos (máximo)", "tx.digipeater.maxHops", DigiHops);
            _rDigiOther = Row(p, "Otras rutas (regional)", "", DigiOther);
        }

        internal void TestDigiAdvanced(bool open) { _digiAdvOpen = open; UpdateVisibility(); }

        private void WireDigipeater()
        {
            DigiMode.SelectedIndexChanged += OnEdit; DigiWide2.SelectedIndexChanged += OnEdit; DigiWide1.CheckedChanged += OnEdit;
            DigiExcluded.TextChanged += OnEdit; DigiOther.TextChanged += OnEdit;
            foreach (var n in new[] { DigiPerMin, DigiPerHour, DigiExpiry, DigiHops }) n.ValueChanged += OnEdit;
            _digiAdv.Click += (s, e) => { _digiAdvOpen = !_digiAdvOpen; UpdateVisibility(); };
        }

        private static List<string> Words(string s) { return Regex.Split((s ?? "").ToUpperInvariant(), @"[,;\s]+").Where(x => x.Length > 0).Distinct().ToList(); }

        private void LoadDigipeater(Profile p)
        {
            var d = p.Tx.Digipeater; bool regional = d.EffectiveMode() == DigipeaterMode.Regional;
            DigiMode.SelectedIndex = !d.Enabled ? 0 : regional ? 2 : 1;
            var a = regional ? d.EffectiveAliases().ToList() : DigipeaterSettings.DefaultRegionalAliases.ToList();
            DigiWide1.Checked = a.Contains("WIDE1-1"); DigiWide2.SelectedIndex = a.Contains("WIDE2-2") ? 0 : a.Contains("WIDE2-1") ? 1 : 2;
            DigiOther.Text = string.Join(", ", a.Where(x => x != "WIDE1-1" && x != "WIDE2-1" && x != "WIDE2-2"));
            DigiExcluded.Text = string.Join(", ", d.EffectiveExcluded());
            DigiPerMin.Value = Math.Max(1, Math.Min(20, d.MaxPerMinute)); DigiPerHour.Value = Math.Max(1, Math.Min(360, d.EffectivePerHour()));
            DigiExpiry.Value = Math.Max(2, Math.Min(30, d.EffectiveExpirySeconds())); DigiHops.Value = Math.Max(1, Math.Min(7, d.EffectiveMaxHops()));
            _loadedDigi = DigiSignature();
        }

        private string DigiSignature()
        {
            return string.Join("|", DigiMode.SelectedIndex, DigiWide1.Checked, DigiWide2.SelectedIndex, DigiOther.Text, DigiExcluded.Text, (int)DigiPerMin.Value, (int)DigiPerHour.Value, (int)DigiExpiry.Value, (int)DigiHops.Value);
        }

        /// <summary>Escribe en el perfil lo editado; sin cambios en estos controles, los ajustes guardados quedan exactamente como estaban.</summary>
        private void CollectDigipeater(Profile p)
        {
            if (DigiSignature() == _loadedDigi) return;
            var d = p.Tx.Digipeater; int mode = DigiMode.SelectedIndex;
            d.Enabled = mode > 0;
            if (mode > 0) d.Mode = mode == 2 ? DigipeaterMode.Regional : DigipeaterMode.FillIn;
            if (mode == 2)
            {
                var a = new List<string>(); if (DigiWide1.Checked) a.Add("WIDE1-1");
                if (DigiWide2.SelectedIndex == 0) a.Add("WIDE2-2"); else if (DigiWide2.SelectedIndex == 1) a.Add("WIDE2-1");
                a.AddRange(Words(DigiOther.Text).Where(x => !a.Contains(x))); d.Aliases = a;
            }
            else if (mode == 1 && d.Aliases.Count == 0) d.Aliases = new List<string> { "WIDE1-1" };
            var ex = Words(DigiExcluded.Text); d.Excluded = ex.Count > 0 ? ex : null;
            d.MaxPerMinute = (int)DigiPerMin.Value;
            d.MaxPerHour = Optional((int)DigiPerHour.Value, DigipeaterSettings.DefaultPerHour, d.MaxPerHour);
            d.ExpirySeconds = Optional((int)DigiExpiry.Value, DigipeaterSettings.DefaultExpirySeconds, d.ExpirySeconds);
            d.MaxHops = Optional((int)DigiHops.Value, DigipeaterSettings.DefaultMaxHops, d.MaxHops);
        }

        private static int? Optional(int value, int fallback, int? saved) { return value == fallback && saved == null ? (int?)null : value; }

        private void ShowDigipeater(StationRole role, bool tnc)
        {
            bool can = Array.IndexOf(AprsStation.Core.Tx.TxReadiness.TxRoles, role) >= 0 && !tnc; int mode = DigiMode.SelectedIndex;
            DigiMode.Enabled = can || mode > 0;
            _rDigiRoutes.Visible = mode == 1; _digiRoutes.Text = "WIDE1-1 (solo el primer salto pendiente) y el indicativo propio";
            _rDigiWide.Visible = mode == 2; _rDigiExcluded.Visible = _digiAdv.Visible = mode > 0;
            _digiAdv.Text = _digiAdvOpen ? "Opciones avanzadas ▾" : "Opciones avanzadas ▸";
            _rDigiPerMin.Visible = _rDigiPerHour.Visible = _rDigiExpiry.Visible = _rDigiHops.Visible = _digiAdvOpen && mode > 0; _rDigiOther.Visible = _digiAdvOpen && mode == 2;
            _digiNote.Text = !can ? (tnc ? "No disponible con TNC KISS externo: sin detección de portadora no se retransmite." : "No disponible: la función del perfil no transmite. Se cambia en «Estación».")
                : mode == 0 ? "Desactivado: no se retransmiten paquetes de otras estaciones."
                : _profile.Audio.Input.Api is not (AprsStation.Core.Model.AudioApi.Asio or AprsStation.Core.Model.AudioApi.WinMM or AprsStation.Core.Model.AudioApi.Wasapi) ? "No va a retransmitir: para saber si el canal está libre necesita una entrada de audio ASIO, WinMM o WASAPI (Radio y audio)."
                : "Excluidos: «QX1HH» cubre todos sus SSID; «QX1HH-2», solo ese. Retransmite apenas el canal queda sin portadora (deje abierto el silenciador de la radio); nunca con la transmisión general apagada.";
            _digiState.Text = DigiStatus != null && !_isNew ? DigiStatus(_profile.Id) : _profile.Tx.Digipeater.Enabled ? "Activado en el perfil" : "Desactivado";
        }
    }
}
