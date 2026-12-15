// Comunicaciones (Encargo 03) en la ventana principal: tres areas internas (Mensajes, CQ, Libro de guardia) sin pestanas nuevas. Reutiliza el gestor de mensajeria (_msgs: datos, envio y seguimiento ACK/REJ) y el
// libro/QRZ existentes; la vista de conversaciones (CommsView) y la de CQ (CqView) solo presentan. Aqui se cablea el acceso entre espacios (Mapa, Registro, Libro) y el aviso discreto de mensajes nuevos.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace AprsStation.App
{
    internal sealed partial class MainForm
    {
        private readonly CommsView _comms = new CommsView(); private readonly CqView _cq = new CqView();
        private ToastCard _toast; private string _toastPeer = ""; private DateTime _toastUntil = DateTime.MinValue;
        internal CommsView CommsPage { get { return _comms; } } internal CqView CqPage { get { return _cq; } } internal bool ToastVisible { get { return _toast != null && _toast.Visible; } } internal string ToastText { get { return _toast == null ? "" : _toast.Title + ": " + _toast.Body; } }

        private void InitComms()
        {
            _comms.Rows = ProfileRows; _comms.Own = () => _msgs.Own ?? ""; _comms.LegacyCount = LegacyRowCount;
            _comms.Send = (to, text, m) => m == 0 ? _msgs.Send(to, text) : _msgs.SendRf(to, text);          // el medio lo elige el operador: nunca se cambia solo
            _comms.Avail = m => m == 0 ? _msgs.Availability() : _msgs.AvailabilityRf();
            _comms.QueueInfo = () => _msgs.QueueInfo();
            _comms.MediaOf = r => AprsStation.Runtime.RegistryReader.MessageMedia(DbPath(), r.Peer, _msgs.Own ?? "", r.Text, r.MsgNo, r.CreatedMs);
            _comms.InfoOf = CommsInfoOf; _comms.RegisterQso = RegisterQsoFromMessage; _comms.QsoOf = r => _msgs.RegisteredQso(r);
            _comms.OpenRegistry = c => { SetPage(Pg.Activity); _reg.ShowStation(c); };
            _comms.OpenMap = c => { var i = CommsInfoOf(c); if (i == null || !i.Lat.HasValue || !i.Lon.HasValue) { Ui.Info(this, "Ver en el mapa", "No se recibió una posición de " + c + ": no hay nada que mostrar en el mapa."); return; } SetSpace(Space.Map); _mapR.CenterAt(i.Lat.Value, i.Lon.Value, 13); SelectSummaryTrack(c); };
            _comms.UnreadChanged = n => { SetUnread(n); try { _nav[4]?.SetBadge(n, T.Accent); } catch (Exception) { } _cbMsg.Text = n > 0 ? "Mensajes (" + n + ")" : "Mensajes"; LayoutCommsBar(); };
            _comms.NewMessage = (peer, text) => ShowToast(peer, text);
            _cq.DbPath = DbPath; _cq.Own = () => _msgs.Own ?? ""; _cq.SendCq = text => _msgs.Send(AprsStation.Core.Messaging.CqSrvr.Addressee, text); _cq.Avail = () => _msgs.Availability(); _cq.AvailVia = rf => rf ? _msgs.AvailabilityRf() : _msgs.Availability(); _cq.SendBulletin = (n, t, rf, rep, gap) => _msgs.SendBulletin(n, t, rf, rep, gap); _cq.KnownGroups = CqGroups; _cq.Reply = c => { _commsPage = Pg.Messages; SetPage(Pg.Messages); _comms.ComposeTo(c); };
            _cq.OpenRegistry = c => { SetPage(Pg.Activity); _reg.ShowStation(c); }; _cq.OpenMap = _comms.OpenMap;
            _lb.OpenConversation = c => { _commsPage = Pg.Messages; SetPage(Pg.Messages); _comms.ComposeTo(c); };
            _comms.Visible = false; _cq.Visible = false; _content.Controls.Add(_comms); _content.Controls.Add(_cq);
            _toast = new ToastCard { Visible = false, Size = new Size(T.S(380), ToastCard.CardHeight) }; _toast.Open += (s, e) => OpenToast(); _toast.Dismiss += (s, e) => _toast.Visible = false;
            _content.Controls.Add(_toast); _content.Resize += (s, e) => PlaceToast();
        }

        /// <summary>Estado LOCAL de los grupos de CQSRVR de la identidad activa, a partir de lo que esta estacion le envio (tabla de mensajes, solo lectura). El servidor no se consulta: es lo que se sabe localmente.</summary>
        private IReadOnlyList<AprsStation.Core.Messaging.CqSrvr.GroupInfo> CqGroups()
        {
            try
            {
                string db = DbPath(); if (!System.IO.File.Exists(db)) return new List<AprsStation.Core.Messaging.CqSrvr.GroupInfo>(); string own = _msgs.Own ?? "";
                using (var d = AprsStation.Core.Storage.SqliteDb.Open(db, readOnly: true))
                {
                    var rows = own.Length > 0 ? d.Query("SELECT created_ms,text FROM messages WHERE direction='OUT' AND peer='CQSRVR' AND own=?", own) : d.Query("SELECT created_ms,text FROM messages WHERE direction='OUT' AND peer='CQSRVR'");
                    return AprsStation.Core.Messaging.CqSrvr.GroupsFrom(rows.Select(r => (DateTimeOffset.FromUnixTimeMilliseconds((long)r[0]!).UtcDateTime, (string)r[1]!)));
                }
            }
            catch (Exception) { return new List<AprsStation.Core.Messaging.CqSrvr.GroupInfo>(); }
        }

        private string _ownCacheId = "", _ownCacheCall = "";
        /// <summary>Identidad local (indicativo completo con SSID): la del motor en marcha o, detenido, la del perfil seleccionado. Sin ella las conversaciones de perfiles distintos se mezclarian.</summary>
        private string OwnFullCall(AprsStation.Runtime.RxSnapshot s)
        {
            if (!string.IsNullOrEmpty(s.Callsign)) return s.Callsign.ToUpperInvariant();
            string id = _profiles.SelectedItem as string ?? ""; if (id.Length == 0) return "";
            if (id != _ownCacheId) { _ownCacheId = id; _ownCacheCall = ""; try { var l = new AprsStation.Core.Storage.ProfileStore(Paths()).Load(id); if (l.IsUsable) _ownCacheCall = l.Profile.Station.FullCallsign.ToUpperInvariant(); } catch (Exception) { } }
            return _ownCacheCall;
        }

        /// <summary>Solo los mensajes del PERFIL en uso (indicativo completo con SSID). Los historicos sin identidad local registrada no se atribuyen a ningun perfil: quedan aparte hasta que el operador pida verlos.</summary>
        private IReadOnlyList<MsgRow> ProfileRows()
        {
            string own = (_msgs.Own ?? "").ToUpperInvariant(); if (own.Length == 0) return _msgs.Rows;
            return _msgs.Rows.Where(r => r.Own.Length == 0 ? _comms.ShowLegacy : string.Equals(r.Own, own, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        private int LegacyRowCount() { string own = (_msgs.Own ?? "").ToUpperInvariant(); return own.Length == 0 ? 0 : _msgs.Rows.Count(r => r.Own.Length == 0); }

        /// <summary>Se llama cuando los ajustes ya estan cargados (antes se perderian las preferencias guardadas y se reescribirian por defecto al arrancar: el actualizador lo tomaria por un cambio de ajustes).</summary>
        private void WireRegistryComms()
        {
            if (_set != null) _comms.Prefs = _set.CommsPrefs; _comms.PrefsChanged = p => { if (_set == null) return; _set.CommsPrefs = p; try { _set.Save(UiFile()); } catch (Exception) { } };
            _reg.CommsRequested = peer => { _commsPage = Pg.Messages; SetSpace(Space.Comms); SetPage(Pg.Messages); _comms.ComposeTo(peer); };
        }

        /// <summary>Lo que se sabe de una estacion por lo recibido (libro de estaciones en memoria + historial). Lo ausente queda null: nada se inventa.</summary>
        private CommsInfo CommsInfoOf(string call)
        {
            var st = _book.Get(call); if (st == null) return null; var i = new CommsInfo();
            if (st.LastUtc != default(DateTime)) i.LastUtc = st.LastUtc;
            if (st.Lat.HasValue && st.Lon.HasValue) { i.Lat = st.Lat; i.Lon = st.Lon; i.PosUtc = st.PosUtc ?? (st.LastUtc != default(DateTime) ? st.LastUtc : (DateTime?)null); i.PosVia = OriginOf(st.PosOrigin); }
            return i;
        }

        /// <summary>Aviso discreto (no modal, no roba el foco, se retira solo): quien escribio y acceso directo a la conversacion. No es una alerta del motor.</summary>
        private void ShowToast(string peer, string text)
        {
            if (_toast == null || _page == Pg.Messages && _comms.SelectedPeer == peer) return; _toastPeer = peer; string t = (text ?? "").Replace('\r', ' ').Replace('\n', ' '); if (t.Length > 80) t = t.Substring(0, 80) + "…";
            _toast.Set("Mensaje de " + peer, t); _toastUntil = DateTime.UtcNow.AddSeconds(8); PlaceToast(); _toast.Visible = true; _toast.BringToFront();
        }
        private void PlaceToast()
        {
            if (_toast == null) return; int w = Math.Min(T.S(380), Math.Max(T.S(200), _content.ClientSize.Width - T.S(24)));
            // el aviso nunca tapa controles ni el panel de detalle: en el Libro de guardia va sobre el borde inferior IZQUIERDO de la tabla (sus botones, estado y detalle quedan libres); en el resto, abajo a la derecha
            bool libro = _page == Pg.Logbook; int x = libro ? T.S(12) : _content.ClientSize.Width - w - T.S(12), y = _content.ClientSize.Height - ToastCard.CardHeight - (libro ? T.S(76) : T.S(12));
            _toast.SetBounds(x, y, w, ToastCard.CardHeight);
        }
        private void TickToast() { if (_toast != null && _toast.Visible) { if (DateTime.UtcNow > _toastUntil) _toast.Visible = false; else PlaceToast(); } }
        internal void OpenToast() { string p = _toastPeer; _toast.Visible = false; if (p.Length == 0) return; _commsPage = Pg.Messages; SetSpace(Space.Comms); SetPage(Pg.Messages); _comms.Select(p, true); }
    }
}
