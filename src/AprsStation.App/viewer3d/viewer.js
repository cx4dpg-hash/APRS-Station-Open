// Visor 3D de APRS Station 2.0. Reutiliza de PICHON-IV-3D (solo lectura): escena CesiumJS, relieve de Cesium Ion, motor temporal con interpolacion PCHIP (playback.js), correccion visual al terreno (floor.js)
// y camara perseguidora (chasecam.js). Los datos llegan de la aplicacion (WebView2) con el MISMO modelo que el Mapa, el Registro y los guardados: cada observacion original se conserva (ninguna se descarta por
// repetir coordenadas, hora, altitud o procedencia). Lo interpolado se dibuja y se rotula como tal; lo desconocido no se inventa.

import { Playback, SPEEDS } from "./playback.js";
import { CHASE, motionDirection, viewTarget, stepChase, isTimeJump } from "./chasecam.js";
import { createPath, MAX_SMOOTH_MS } from "./path.js";
import { createCameraRig } from "./camera.js";
import { analyzeBalloon, stageAt, driftWind, isa, STAGE_TEXT, BURST_SHOW_MS } from "./balloonflight.js";
import { createBalloon, extent, BALLOON_REF_H } from "./balloon.js";
import { createWeather } from "./weather.js";
import { terrainFloorAltitudes } from "./floor.js";
import { PHASE_TEXT } from "./flightops.js";
import { detectFlight, haversineKm } from "./flightops.js";
import { createCharts } from "./charts.js";
import { TYPES, VIEW, typeFromSymbol, createModel } from "./models.js";
import { createLabels } from "./labels.js";
import { createTrail, insideSpan } from "./trail.js";
import { prepareObservations, buildFrames, counts as countsOf, motionSeries, findGaps, classify, findEvents, buildChannels, rampColor, receiversOf, KIND_TEXT, POS_TEXT } from "./analysis.js";

const Cesium = window.Cesium;
const $ = (id) => document.getElementById(id);
const host = window.chrome && window.chrome.webview;
const post = (m) => { try { if (host) host.postMessage(m); } catch { /* sin anfitrion (pagina abierta sola) */ } };
const DEG = Math.PI / 180;
const REAL = "#c084fc", INTERP = "#ffb000", GAPC = "#8a8a92";
const LINK_COLOR = { rf: "#58d68d", digi: "#ffb454", igate: "#5ec8e8", inet: "#9a9aa3" };

const pageErrors = []; window.addEventListener("error", (e) => pageErrors.push(String(e.message) + " @" + e.lineno)); window.addEventListener("unhandledrejection", (e) => pageErrors.push("promesa: " + String(e.reason && e.reason.stack || e.reason)));
const clock = { sim: false, t: 0, now() { return this.sim ? this.t : Date.now(); } };
const PATH_W = [["2", "Fino"], ["3.4", "Normal"], ["5", "Grueso"], ["7", "Muy grueso"]];
const store = { get(k, d) { try { const v = localStorage.getItem("v3d." + k); return v == null ? d : JSON.parse(v); } catch { return d; } }, set(k, v) { try { localStorage.setItem("v3d." + k, JSON.stringify(v)); } catch { /* sin almacenamiento */ } } };

const S = {
  meta: { title: "", call: "", source: "", id: 0, segText: "", filterText: "", note: "" }, own: null, tracks: [], activeTrack: "",
  raw: 0, invalid: 0, obs: [], frames: [], frameTimes: [], alts: [], terrainH: [], dispAlt: [], motion: [], gaps: [], gapThr: 0, events: [], channels: [], kindInfo: { kind: "ground", reason: "" }, kindPref: "auto",
  mode: "reproduccion", delayS: 15, playback: null, userSpeed: 1, skipGaps: true, token: "", baseMode: "basic", terrainSampled: 0, floorCorrected: 0,
  tDisp: 0, interpolated: false, inGap: false, heading: 0, cur: null, selIdx: -1, camMode: "follow", camGeom: null, discarded: 0,
  layers: Object.assign({ obs: true, path: true, links: true, receivers: true, events: true, labels: true, altitude: true }, store.get("layers", {})), colorBy: store.get("colorBy", "auto"),
  fl: null, dispAltF: [], pathPoints: 0, path: null, bf: null, stage: null, smooth: store.get("smooth", true), pathW: [2, 3.4, 5, 7].includes(Number(store.get("pathWidth", 3.4))) ? Number(store.get("pathWidth", 3.4)) : 3.4, clouds: store.get("clouds", false), model: null, models: {}, modelPref: "auto", modelScale: 1, dropPos: [], footPos: null, midPos: null, dropText: "", rxMarkers: new Map(), linkSig: "", counts: null,
};

if (!window.Cesium) {
  const st = $("status"); st.textContent = "No se pudo cargar CesiumJS (falta la carpeta cesium de la instalación). El visor 3D no está disponible."; st.hidden = false;
  post({ type: "error", message: "cesium-no-cargado" }); throw new Error("Cesium no disponible");
}

// ------------------------------------------------------------------ escena
let baseLayer = null;
const viewer = new Cesium.Viewer("cesiumContainer", { baseLayer: false, baseLayerPicker: false, geocoder: false, homeButton: false, sceneModePicker: false, navigationHelpButton: false, animation: false, timeline: false, fullscreenButton: false, infoBox: false, selectionIndicator: false, msaaSamples: 4, useBrowserRecommendedResolution: false });
viewer.scene.globe.maximumScreenSpaceError = 1.5;      // mas detalle de la imagen y del relieve del mismo proveedor (sin costo adicional)
viewer.scene.globe.depthTestAgainstTerrain = false; viewer.scene.globe.baseColor = Cesium.Color.fromCssColorString("#26303a");
const scene = viewer.scene, camera = viewer.camera;
const points = scene.primitives.add(new Cesium.PointPrimitiveCollection());
const links = scene.primitives.add(new Cesium.PolylineCollection());
const pulses = scene.primitives.add(new Cesium.PointPrimitiveCollection());
let eventEntities = [], terrainProvider = null;
const trail = createTrail(Cesium, scene), labels = createLabels($("labels")), rig = createCameraRig(Cesium, viewer);
scene.skyAtmosphere.show = true; scene.globe.showGroundAtmosphere = true; scene.fog.enabled = true;      // atmosfera y horizonte (representacion visual, sin datos meteorologicos)
const cart = (lat, lon, h) => Cesium.Cartesian3.fromDegrees(lon, lat, h);
const col = (rgb, a = 1) => new Cesium.Color(rgb[0] / 255, rgb[1] / 255, rgb[2] / 255, a);

const markerPos = new Cesium.Cartesian3(); let markerReady = false;
S.marker = viewer.entities.add({
  id: "mobile", show: false, position: new Cesium.CallbackProperty(() => markerPos, false),
  point: { pixelSize: 8, color: new Cesium.CallbackProperty(() => (S.inGap ? Cesium.Color.TRANSPARENT : Cesium.Color.fromCssColorString(S.interpolated ? INTERP : REAL)), false), outlineColor: new Cesium.CallbackProperty(() => (S.inGap ? Cesium.Color.fromCssColorString(GAPC) : Cesium.Color.WHITE), false), outlineWidth: new Cesium.CallbackProperty(() => (S.inGap ? 2.5 : 1.5), false), disableDepthTestDistance: Number.POSITIVE_INFINITY },
});
// El cuerpo del movil es una representacion ILUSTRATIVA (models.js) escogida por el simbolo APRS; con simbolo desconocido, un marcador neutro. Permanece oculto hasta que update() fija una posicion valida.
S.markerBody = { get show() { return !!(S.model && S.model.prim.show); }, set show(v) { if (S.model) S.model.prim.show = !!v; } };
// Altura sobre el terreno (solo aereo): cordon vertical punteado hasta el suelo, huella en el suelo y su rotulo. Es una ayuda visual: la altura de dibujo no reemplaza lo recibido.
S.dropLine = scene.primitives.add(new Cesium.PolylineCollection()).add({ show: false, width: 1, material: Cesium.Material.fromType("PolylineDash", { color: Cesium.Color.WHITE.withAlpha(0.5), dashLength: 12 }) });
S.foot = viewer.entities.add({ id: "foot", show: false, position: new Cesium.CallbackProperty(() => S.footPos || markerPos, false), point: { pixelSize: 4, color: Cesium.Color.WHITE.withAlpha(0.7), disableDepthTestDistance: Number.POSITIVE_INFINITY } });

// ------------------------------------------------------------------ base cartografica
function setBadge(text, terrain, title) { const b = $("badge"); b.textContent = text; b.title = title || ""; b.classList.toggle("terrain", !!terrain); }
/** Atribucion de OpenStreetMap (ODbL): visible en pantalla sin interaccion y con enlace a la informacion de licencia. Sin esto Cesium muestra su texto por omision («MapQuest, Open Street Map and contributors»), oculto tras «Data attribution». */
function osmCredit() { return new Cesium.Credit('<a href="https://www.openstreetmap.org/copyright" target="_blank" rel="noopener">© OpenStreetMap contributors</a>', true); }
function setImagery(url) {
  const layer = new Cesium.ImageryLayer(new Cesium.UrlTemplateImageryProvider({ url, maximumLevel: 17, credit: osmCredit() }));
  viewer.imageryLayers.add(layer, 0); if (baseLayer) viewer.imageryLayers.remove(baseLayer, true); baseLayer = layer; setBadge("Mapa de la caché local · sin relieve", false, "Teselas de OpenStreetMap de la caché local; sin relieve.");
}
/** Base por defecto: OpenStreetMap (se crea al recibir datos, no antes: una pagina sin recorrido no pide teselas). */
function ensureOsm() { if (baseLayer) return; baseLayer = viewer.imageryLayers.addImageryProvider(new Cesium.OpenStreetMapImageryProvider({ url: "https://tile.openstreetmap.org/", credit: osmCredit() })); }
function setOsmBase(dark) {
  if (baseLayer) viewer.imageryLayers.remove(baseLayer, true); baseLayer = viewer.imageryLayers.addImageryProvider(new Cesium.OpenStreetMapImageryProvider({ url: "https://tile.openstreetmap.org/", credit: osmCredit() }), 0);
  if (dark) { baseLayer.brightness = 0.55; baseLayer.contrast = 1.15; baseLayer.saturation = 0.25; baseLayer.gamma = 1.1; }
}
const BASE_TEXT = { sat: "Satélite", satlabels: "Satélite con referencias", osm: "OpenStreetMap", dark: "Mapa oscuro" };
/** Cartografia del visor: la elegida en Configuracion (S.baseSel). Satelite y relieve exigen el token de Cesium Ion; sin el, o si Ion no responde, OpenStreetMap. El relieve es independiente de la capa de imagen. */
async function activateBase(token) {
  const sel = S.baseSel || "sat"; const wantTerrain = S.terrainOn !== false && !!token; S.terrainApplied = wantTerrain; S.baseApplied = sel; S.tokenApplied = token || "";
  const useIon = !!token && (sel === "sat" || sel === "satlabels");
  if (!token) { S.baseMode = "basic"; if (sel === "dark") setOsmBase(true); else if (!baseLayer) ensureOsm(); setBadge(sel === "dark" ? "Mapa oscuro · sin relieve" : "Mapa básico · sin relieve", false, "Sin token de Cesium Ion: OpenStreetMap sobre el elipsoide, sin satélite ni relieve."); return; }
  try {
    Cesium.Ion.defaultAccessToken = token;
    const [imagery, terrain] = await Promise.all([useIon ? Cesium.createWorldImageryAsync({ style: sel === "satlabels" ? Cesium.IonWorldImageryStyle.AERIAL_WITH_LABELS : Cesium.IonWorldImageryStyle.AERIAL }) : Promise.resolve(null), wantTerrain ? Cesium.createWorldTerrainAsync() : Promise.resolve(null)]);
    if (imagery) { viewer.imageryLayers.addImageryProvider(imagery, 0); if (baseLayer) viewer.imageryLayers.remove(baseLayer, true); baseLayer = viewer.imageryLayers.get(0); } else setOsmBase(sel === "dark");
    if (terrain) { scene.globe.terrainProvider = terrain; terrainProvider = terrain; } else { scene.globe.terrainProvider = new Cesium.EllipsoidTerrainProvider(); terrainProvider = null; S.terrainH = new Array(S.obs.length).fill(null); S.terrainSampled = 0; recomputeAlt(); rebuildGeometry(); }
    S.baseMode = imagery ? "ion" : "osm"; setBadge(BASE_TEXT[sel] + (terrain ? " + relieve 3D" : " · sin relieve"), !!terrain, (imagery ? "Cesium World Imagery (Cesium Ion)" : "OpenStreetMap") + (terrain ? " + Cesium World Terrain" : "") + "."); if (terrain) await sampleTerrain(0);
  } catch (e) { S.ionError = String((e && e.message) || e).split(token).join("***").slice(0, 160); S.baseMode = "basic"; ensureOsm(); setBadge("OpenStreetMap · sin relieve (Cesium Ion no disponible)", false); }       // no se registra el error completo: podria contener la URL con el token
}
async function sampleTerrain(from) {
  if (!terrainProvider) return; const n = S.obs.length;
  for (let i = from; i < n; i += 200) {
    const chunk = S.obs.slice(i, Math.min(n, i + 200)).map((s) => Cesium.Cartographic.fromDegrees(s.lon, s.lat));
    try { const out = await Cesium.sampleTerrainMostDetailed(terrainProvider, chunk); out.forEach((c, k) => { S.terrainH[i + k] = Number.isFinite(c.height) ? c.height : null; }); } catch { /* ese tramo queda sin relieve */ }
  }
  S.terrainSampled = S.terrainH.filter((h) => h != null).length; recomputeAlt(); rebuildGeometry(); refreshPanels(true);
}

// ------------------------------------------------------------------ datos
const kindNow = () => (S.kindPref !== "auto" ? S.kindPref : S.kindInfo.kind);
const isAir = () => kindNow() === "air";

/** Eventos del recorrido; en un globo se agregan los ESTIMADOS del vuelo (lanzamiento, estallido, paracaidas, contacto con el suelo), siempre rotulados como tales. */
function eventsNow(gi) {
  let ev = findEvents(S.obs, kindNow(), S.alts, S.motion, gi); const a = S.bf;
  if (!a || !isBalloon()) return ev; const at = (t) => { let k = 0; while (k < S.obs.length - 1 && S.obs[k + 1].t <= t) k++; return k; }, hm = (t) => new Date(t).toISOString().slice(11, 19);
  const add = (id, t, label, detail) => ev.push({ id, type: id, idx: at(t), t, level: "calculado", label, detail });
  if (a.launch) { ev = ev.filter((e) => e.type !== "ascent"); add("launch", a.launch.t, "Lanzamiento (estimado)", "Entre las " + hm(a.launch.t0) + " y las " + hm(a.launch.t1) + " UTC; estimado hacia atrás con la velocidad de ascenso observada."); }
  if (a.burst) { ev = ev.filter((e) => e.type !== "descent"); add("burst", a.burst.t, "Estallido (estimado)", "Entre la altitud máxima registrada (" + hm(a.burst.t0) + ") y la primera observación en caída (" + hm(a.burst.t1) + " UTC). Se infiere por el cambio brusco de velocidad vertical."); }
  const c = a.chute;
  if (c && c.status === "cambio") add("chute", c.t1, "Paracaídas: cambio de velocidad (estimado)", "La velocidad equivalente baja de " + c.eqBefore.toFixed(0) + " a " + c.eq.toFixed(0) + " m/s entre las " + hm(c.t0) + " y las " + hm(c.t1) + " UTC.");
  else if (c && c.status === "regimen") add("chute", c.stableFrom, "Descenso estable (estimado)", "Desde las " + hm(c.stableFrom) + " UTC la caída equivale a " + c.eq.toFixed(1).replace(".", ",") + " m/s al nivel del mar, compatible con un paracaídas. El instante de apertura no se puede identificar.");
  if (a.landing && a.landing.touchdownEst) add("touchdown", a.landing.touchdownEst, "Contacto con el suelo (estimado)", "Calculado desde la última observación en el aire (" + hm(a.landing.lastAirT) + " UTC) y su velocidad de descenso; no se recibió ninguna posición en ese momento.");
  return ev.sort((x, y) => x.t - y.t);
}
const isBalloon = () => isAir() && modelType() === "balloon";

/** Altitudes de DIBUJO (solo visual; nunca reemplazan lo recibido): aereo = altitud reportada con la correccion al terreno de floor.js; terrestre/embarcacion = sobre el terreno (o el elipsoide si no hay relieve). */
function recomputeAlt() {
  const k = kindNow(); let last = null; const raw = S.alts.map((a) => { if (Number.isFinite(a)) { last = a; return a; } return last == null ? 0 : last; });
  if (k === "air") { const r = terrainFloorAltitudes(raw, S.terrainH.map((h) => (h == null ? NaN : h))); S.dispAlt = r.display; S.floorCorrected = r.corrections.filter((c) => c > 0.05).length; }
  else { S.dispAlt = S.obs.map((_, i) => (Number.isFinite(S.terrainH[i]) ? S.terrainH[i] + (k === "marine" ? 0 : 1.0) : 1.0)); S.floorCorrected = 0; }      // sin relieve, 1 m sobre el elipsoide: a ras, las lineas desaparecian bajo el mapa
  S.dispAltF = S.frames.map((f) => S.dispAlt[f.rep]); rebuildPath();
}
/** La geometria del movimiento (una sola para el movil y la trayectoria); `S.gapFrames` marca los tramos sin datos entre cuadros. */
function rebuildPath() {
  const f = S.frames; S.gapFrames = new Set(); for (let i = 0; i + 1 < f.length; i++) if (gapAt(i)) S.gapFrames.add(i);
  S.path = f.length ? createPath(f.map((x) => S.obs[x.rep]), S.frameTimes, S.dispAltF, S.gapFrames, S.smooth) : null; S.lodDirty = true;
}

function setObservations(list) {
  const { obs, invalid } = prepareObservations(list); S.raw = (list || []).length; S.invalid = invalid; S.discarded = invalid;
  if (invalid) { const msg = invalid + " observación(es) sin coordenadas o instante válidos: no se dibujan (se cuentan)"; if (!pageErrors.includes(msg)) pageErrors.push(msg); post({ type: "data-warning", discarded: invalid }); }
  S.obs = obs; S.frames = buildFrames(obs); S.frameTimes = S.frames.map((f) => f.t); S.terrainH = new Array(obs.length).fill(null);
  S.alts = obs.map((s) => (s.alt == null ? NaN : s.alt)); S.motion = motionSeries(obs);
  S.kindInfo = classify(obs, S.alts, S.motion); const gi = findGaps(obs); S.gaps = gi.gaps; S.gapThr = gi.thresholdMs;
  recomputeAlt(); S.bf = analyzeBalloon(obs.map((s) => s.t), S.alts); S.events = eventsNow(gi); S.channels = buildChannels(obs, S.alts, S.motion); S.fl = detectFlight(obs.map((s) => s.t), S.alts);
  S.selIdx = -1; S.cur = null; S.linkSig = ""; rebuildPlayback(); rebuildGeometry(); rebuildReceivers(); rebuildEvents(); refreshCharts(); applyKind();
}

function rebuildPlayback() {
  const was = S.playback; const off = was ? was.offset : 0; const playing = !!(was && was.playing); if (was) was.pause();
  S.playback = S.frames.length ? new Playback(S.frames.length === 1 ? [S.frameTimes[0], S.frameTimes[0] + 1] : S.frameTimes) : null;
  if (S.playback) { S.playback.speed = S.userSpeed; S.playback.offset = Math.min(off, S.playback.totalDuration); if (playing && S.mode === "reproduccion") S.playback.play(); }
}

const MAX_LEG_POINTS = 400;
function rampFor(i) {
  const useAlt = S.colorBy === "alt" || (S.colorBy === "auto" && isAir());
  if (useAlt) { const a = S.alts[i]; const r = S.altRange; return Number.isFinite(a) && r ? rampColor((a - r[0]) / Math.max(1, r[1] - r[0])) : [150, 150, 158]; }
  const m = S.motion[i]; const r = S.spdRange; return m && Number.isFinite(m.v) && r ? rampColor(m.v / Math.max(1, r[1])) : [150, 150, 158];
}
function computeRanges() {
  const a = S.alts.filter(Number.isFinite); S.altRange = a.length ? [Math.min(...a), Math.max(...a)] : null;
  const v = S.motion.map((m) => m.v).filter(Number.isFinite); S.spdRange = v.length ? [0, Math.max(10, Math.ceil(Math.max(...v) / 10) * 10)] : null;
}

function rebuildGeometry() {
  S.lodDirty = true; points.removeAll(); computeRanges();
  const n = S.obs.length; S.pathPoints = 0; S.pos = S.obs.map((s, i) => cart(s.lat, s.lon, S.dispAlt[i]));
  S.obs.forEach((s, i) => points.add({ position: S.pos[i], pixelSize: 3.2, color: col(rampFor(i), 0.95), outlineWidth: 0, disableDepthTestDistance: isAir() ? 0 : 3e4, id: "o" + i, show: S.layers.obs, scaleByDistance: new Cesium.NearFarScalar(300, 1.3, 6e5, 0.75) }));
  S.pointsDone = n; S.gapAfter = new Set(S.gaps.map((g) => g.a)); updateLegend(); if (n < 2) return;
  // Vertices del trayecto (la linea que une dos observaciones consecutivas es solo visual; los intervalos sin datos no se unen con linea continua).
  let prev = null; for (let i = 0; i < n; i++) { if (!prev || !Cesium.Cartesian3.equals(prev, S.pos[i])) S.pathPoints++; prev = S.gapAfter.has(i) ? null : S.pos[i]; }
}

function updateLegend() {
  const L = $("legend"); const n = S.obs.length; if (!n) { L.hidden = true; return; } L.hidden = false;
  const useAlt = S.colorBy === "alt" || (S.colorBy === "auto" && isAir()); const stops = [0, 0.25, 0.5, 0.75, 1].map((f) => { const c = rampColor(f); return "rgb(" + c.join(",") + ") " + f * 100 + "%"; }).join(",");
  const r = useAlt ? S.altRange : S.spdRange; const fm = (v) => Math.round(v).toLocaleString("es-UY"); const unit = useAlt ? "m" : "km/h";
  let h = r ? '<div class="lg"><span>' + (useAlt ? "Altitud" : "Velocidad") + " (" + unit + ")</span><span>" + fm(r[0]) + '</span><div class="bar" style="background:linear-gradient(90deg,' + stops + ')"></div><span>' + fm(r[1]) + "</span></div>" : '<div class="lg"><span>sin datos de ' + (useAlt ? "altitud" : "velocidad") + "</span></div>";
  h += '<div class="lg2"><span><i style="border-color:' + REAL + '"></i>observación</span><span><i style="border-color:' + INTERP + '"></i>posición interpolada</span><span><i style="border-top-style:dashed;border-color:#d8dde6"></i>tramo interpolado (más de 90 s entre observaciones)</span><span>intervalo sin datos: sin línea</span></div>';
  L.innerHTML = h;
}

const KEY_EVENTS = ["first", "apogee", "last", "landing", "burst"]; const LABEL_RANGE = { stop: 1500, tel: 25000, ascent: 40000, descent: 40000 };       // rotulos siempre visibles; el resto aparece al acercarse (evita el apilamiento)
function rebuildEvents() {
  for (const e of eventEntities) viewer.entities.remove(e); eventEntities = [];
  const stops = []; S.stopGroups = 0; S.lastMerged = false;
  for (const ev0 of S.events) {
    if (ev0.type === "gap" || ev0.type === "touchdown" || ev0.type === "launch") continue; const i = ev0.idx; if (!S.pos || !S.pos[i]) continue; let ev = ev0;
    if (ev.type === "stop") {          // detenciones en el mismo lugar (< 80 m): un solo marcador con el numero de veces; evita la acumulacion de rotulos
      const o = S.obs[i]; const near = stops.find((g) => Math.hypot((g.lat - o.lat) * 111320, (g.lon - o.lon) * 111320 * Math.cos(o.lat * DEG)) < 80); if (near) { near.n++; if (near.entity) near.entity.__lab.title = "Detención (×" + near.n + ")"; continue; }
      const g = { lat: o.lat, lon: o.lon, n: 1, entity: null }; stops.push(g); S.stopGroups++; g.entity = addEventEntity({ ...ev0 }, i); eventEntities.push(g.entity); continue;
    }
    if (ev.type === "last") {          // aterrizaje estimado y ultima posicion en el mismo lugar (< 150 m): un solo marcador con las dos afirmaciones, cada una con su certeza
      const land = eventEntities.find((e) => e.__landing != null); const o = S.obs[i];
      if (land) { const l = S.obs[land.__landing]; if (Math.hypot((l.lat - o.lat) * 111320, (l.lon - o.lon) * 111320 * Math.cos(o.lat * DEG)) < 150) { land.__lab = { title: "Posible aterrizaje (estimado)", sub: "Última posición recibida (observada)", tone: "calc" }; S.lastMerged = true; continue; } }
    }
    const ent = addEventEntity(ev, i); if (ev.type === "landing") ent.__landing = i; eventEntities.push(ent);
  }
}
const EVENT_PRIO = { landing: 60, apogee: 58, burst: 56, last: 54, first: 52 };
function addEventEntity(ev, i) {
  const calc = ev.level === "calculado", key = KEY_EVENTS.includes(ev.type);
  // observado = disco verde lleno; calculado o estimado = anillo ambar hueco (no parece un hecho); la ultima posicion recibida = disco claro con borde oscuro (nunca el aterrizaje)
  const last = ev.type === "last", fill = last ? Cesium.Color.fromCssColorString("#e8edf4") : calc ? Cesium.Color.fromCssColorString("#e5a13a").withAlpha(0.18) : Cesium.Color.fromCssColorString("#58d68d"), line = last ? Cesium.Color.fromCssColorString("#1c1c1e") : calc ? Cesium.Color.fromCssColorString("#ffb000") : Cesium.Color.WHITE;
  const ent = viewer.entities.add({ id: "ev-" + ev.id, show: S.layers.events, position: S.pos[i], point: { pixelSize: key ? 12 : 7, color: fill, outlineColor: line, outlineWidth: calc ? 3 : 2, disableDepthTestDistance: Number.POSITIVE_INFINITY, scaleByDistance: new Cesium.NearFarScalar(2e3, 1, 4e5, key ? 0.85 : 0.55) } });
  const cut = ev.label.indexOf(" (");                                   // «Máxima altitud (30.375 m)»: lo accesorio pasa a la segunda linea
  const certainty = { observado: "observado", calculado: "calculado", declarado: "declarado" }[ev.level] || "";
  ent.__lab = cut > 0 && !/estimado|×/.test(ev.label) ? { title: ev.label.slice(0, cut), sub: ev.label.slice(cut + 2).replace(/\)$/, "") + " · " + certainty, tone: calc ? "calc" : "event" } : { title: ev.label, sub: key ? certainty : "", tone: calc ? "calc" : "event" };
  ent.__pos = S.pos[i]; ent.__prio = EVENT_PRIO[ev.type] || 20; ent.__range = key ? 4e6 : (LABEL_RANGE[ev.type] || 2e4); return ent;
}

// ------------------------------------------------------------------ receptores y enlaces (evidencia acreditada; nada se inventa)
const keyOf = (r) => r.kind + "|" + r.call + "|" + (r.lat == null ? "" : r.lat.toFixed(4) + "," + r.lon.toFixed(4));
function rebuildReceivers() {
  for (const m of S.rxMarkers.values()) viewer.entities.remove(m.entity); S.rxMarkers.clear();
  const freq = new Map(); S.obs.forEach((s) => { for (const r of receiversOf(s, S.own)) if (r.lat != null) { const k = keyOf(r); const e = freq.get(k) || { r, n: 0 }; e.n++; freq.set(k, e); } });
  const list = [...freq.values()].sort((a, b) => b.n - a.n).slice(0, 60); S.rxTotal = freq.size;
  for (const { r, n } of list) {
    const ent = viewer.entities.add({ id: "rxm-" + keyOf(r), show: S.layers.receivers, position: new Cesium.CallbackProperty(() => (S.rxMarkers.get(keyOf(r)) || {}).pos || Cesium.Cartesian3.ZERO, false),
      point: { pixelSize: 7, color: r.cls === "acreditada" ? Cesium.Color.fromCssColorString(LINK_COLOR[r.kind] || "#999") : Cesium.Color.fromCssColorString("#1c1c1e").withAlpha(0.35), outlineColor: r.cls === "acreditada" ? Cesium.Color.BLACK : Cesium.Color.fromCssColorString(LINK_COLOR[r.kind] || "#999"), outlineWidth: r.cls === "acreditada" ? 1 : 2, disableDepthTestDistance: Number.POSITIVE_INFINITY } });
    const pos = cart(r.lat, r.lon, 5); S.rxMarkers.set(keyOf(r), { entity: ent, r, n, pos, h: 5 });
    if (terrainProvider) Cesium.sampleTerrainMostDetailed(terrainProvider, [Cesium.Cartographic.fromDegrees(r.lon, r.lat)]).then((o) => { const m = S.rxMarkers.get(keyOf(r)); if (m && Number.isFinite(o[0].height)) { m.h = o[0].height + 5; m.pos = cart(r.lat, r.lon, m.h); } }).catch(() => { /* sin relieve */ });
  }
}

const LINK_POOL = 12; const linkLines = [], linkPulse = [];
for (let k = 0; k < LINK_POOL; k++) {
  linkLines.push(links.add({ positions: [Cesium.Cartesian3.ZERO, Cesium.Cartesian3.ZERO], width: 1.5, show: false, material: Cesium.Material.fromType("Color", { color: Cesium.Color.WHITE }) }));
  linkPulse.push(pulses.add({ position: Cesium.Cartesian3.ZERO, pixelSize: 3, color: Cesium.Color.WHITE, outlineWidth: 0, show: false, disableDepthTestDistance: Number.POSITIVE_INFINITY }));
}
const tmpA = new Cesium.Cartesian3();
/** Recepciones del cuadro vigente (todas las observaciones que comparten su instante) con su posicion si es verificable. */
function currentReceivers() {
  if (!S.cur || !S.frames.length) return []; const f = S.frames[S.cur.frame]; const out = []; const seen = new Set();
  for (const i of f.idx) for (const r of receiversOf(S.obs[i], S.own)) { const k = r.kind + "|" + r.call; if (seen.has(k)) continue; seen.add(k); out.push(r); }
  return out;
}
function ttlMs() { const d = []; for (let i = 1; i < S.frameTimes.length; i++) d.push(S.frameTimes[i] - S.frameTimes[i - 1]); d.sort((a, b) => a - b); const m = d.length ? d[d.length >> 1] : 15000; return Math.min(120000, Math.max(15000, 2.2 * m)); }
function linkFrame() {
  const act = S.layers.links && markerReady && !S.inGap ? currentReceivers().filter((r) => r.lat != null) : []; const age = S.cur ? S.tDisp - S.frames[S.cur.frame].t : 0; const fade = Math.max(0.15, 1 - age / ttlMs());
  const alive = age <= ttlMs() * 1.0001 || S.mode === "inmediato";
  const drawn = new Set(); const uniq = alive ? act.filter((r) => { const key = r.lat.toFixed(4) + "," + r.lon.toFixed(4); if (drawn.has(key)) return false; drawn.add(key); return true; }) : [];
  for (let k = 0; k < LINK_POOL; k++) {
    const r = uniq[k]; const L = linkLines[k], P = linkPulse[k]; if (!r) { L.show = false; P.show = false; continue; }
    const m = S.rxMarkers.get(keyOf(r)); const target = m ? m.pos : cart(r.lat, r.lon, 5); const c = Cesium.Color.fromCssColorString(LINK_COLOR[r.kind] || "#999").withAlpha(fade);
    const sure = r.cls === "acreditada"; const from = outsideBody(markerPos, target); L.positions = [from, target]; L.show = true; L.material.uniforms.color = sure ? c.withAlpha(c.alpha * 0.85) : c.withAlpha(c.alpha * 0.45); L.width = sure ? (r.kind === "rf" ? 1.7 : 1.4) : 1;
    const f = ((performance.now() / 1800) + k / LINK_POOL) % 1; Cesium.Cartesian3.lerp(from, target, f, tmpA); P.position = tmpA.clone(); P.color = c; P.pixelSize = 2 + 2 * Math.sin(Math.PI * f); P.show = true;
  }
  const sig = S.cur ? S.cur.frame + "|" + act.length : ""; if (sig !== S.linkSig) { S.linkSig = sig; renderReceptions(); }
  for (const m of S.rxMarkers.values()) { const on = act.some((r) => keyOf(r) === keyOf(m.r)); m.entity.point.pixelSize = on ? 9 : 6; }
}

// ------------------------------------------------------------------ tiempo mostrado y posicion
const idxAt = (t) => { let lo = 0, hi = S.frameTimes.length - 1; while (lo < hi) { const m = (lo + hi + 1) >> 1; if (S.frameTimes[m] <= t) lo = m; else hi = m - 1; } return lo; };
function displayTime() {
  const n = S.frameTimes.length; if (!n) return null; const last = S.frameTimes[n - 1];
  if (S.mode === "inmediato") return last; if (S.mode === "fluido") return Math.min(Math.max(clock.now() - S.delayS * 1000, S.frameTimes[0]), last);
  return S.playback ? S.playback.absoluteMs : last;
}
const posAtAbs = (t) => S.path.at(t);
const gapAt = (fi) => S.gaps.find((g) => g.t0 === S.frameTimes[fi] || (S.obs[g.a] && S.obs[g.a].t === S.frameTimes[fi])) || null;
function setMarkerReady(on) { if (markerReady === on) return; markerReady = on; S.marker.show = on; S.markerBody.show = on; for (const e of [S.dropLine, S.foot]) if (!on) e.show = false; if (!on) { S.cur = null; S.stage = null; S.dropShown = false; if (S.shadow) S.shadow.prim.show = false; if (S.model) S.model.prim.show = false; } }
/** Tipo de representacion: el elegido en el menu o el que indica el simbolo APRS; sin simbolo identificable, marcador neutro (no se afirma nada del objeto). */
function modelType() { return S.modelPref !== "auto" ? S.modelPref : typeFromSymbol(S.meta.symbol) || "neutral"; }
function ensureModel() {
  const key = modelType(); if (S.model && S.model.key === key) return; if (S.model) S.model.prim.show = false;
  S.model = S.models[key] || (S.models[key] = key === "balloon" ? createBalloon(Cesium, scene, createModel) : Object.assign(createModel(Cesium, scene, key), { key })); S.model.type = key; S.model.prim.show = markerReady;
}
const hpr = new Cesium.HeadingPitchRoll(), poseM = new Cesium.Matrix4(), shadowM = new Cesium.Matrix4(), footScale = new Cesium.Cartesian3();
const viewOf = () => (S.model && VIEW[S.model.key]) || VIEW.neutral;
const pxPerMeter = (dist) => Math.max(200, viewer.canvas.clientHeight) / (2 * dist * Math.tan((camera.frustum.fovy || 1.0) / 2));
/** Tamaño (px) buscado para el movil: en seguimiento, el propio de cada tipo (crece poco al acercarse); en las demas camaras, el real acotado para que no sea ni invisible ni gigante. */
function targetPx(px1) {
  const vw = viewOf(); if (following()) return Math.min(380, Math.max(px1, vw.px * Math.pow(rig.user.zoom, -0.35), 36));
  const small = S.model && S.model.type === "neutral", min = small ? 34 : S.model && S.model.type === "balloon" ? 84 : 40; return Math.min(Math.max(px1, min), small ? 54 : 120);
}
/** Coloca el modelo con el rumbo del movimiento y un tamaño legible segun la distancia de la camara. La escala es solo visual: no altera coordenadas ni altitud. */
function poseModel() {
  if (markerReady) ensureModel();
  const m = S.model; S.bodyRect = null; if (!m) return; if (!markerReady) { m.prim.show = false; if (S.shadow) S.shadow.prim.show = false; return; }
  const dist = Math.max(1, Cesium.Cartesian3.distance(camera.positionWC, markerPos)), ppm = pxPerMeter(dist), px1 = m.nominalH * ppm;
  const target = targetPx(px1), sc = Math.min(4000, target / px1); S.modelScale = sc; S.modelPx = target;
  hpr.heading = S.heading - Math.PI / 2; Cesium.Transforms.headingPitchRollToFixedFrame(markerPos, hpr, undefined, undefined, poseM);
  // El globo conserva su forma reconocible a cualquier distancia (se amplia y, a escala geografica, pasa a su propio simbolo): nunca se reemplaza por un punto.
  if (m.composite) {
    if (S.shadow) S.shadow.prim.show = false; Cesium.Matrix4.multiplyByUniformScale(poseM, sc, poseM); S.marker.point.show = S.inGap; S.lod = sc <= 1.5 ? "real" : "ampliado";
    if (S.inGap) { m.prim.show = false; return; }
    m.draw(poseM, markerPos, dist, S.stage); S.lod = m.info.lod === "detallado" ? S.lod : m.info.lod; if (m.info.lod !== "simbolo") S.bodyRect = bodyRect(poseM); return;
  }
  // Si habria que inflarlo demasiado para verlo, el objeto pasa a ser un simbolo compacto: nunca un vehiculo gigante sobre el mapa.
  const symAt = following() ? 45 : 14; S.lod = sc <= 1.5 ? "real" : sc <= symAt ? "reducido" : "simbolo"; const far = sc > symAt && m.type !== "neutral"; m.prim.show = markerReady && !far && !S.inGap; S.marker.point.show = far || S.inGap;
  const ground = !isAir() && kindNow() !== "marine" && m.type !== "neutral";
  if (ground && !S.shadow) S.shadow = createModel(Cesium, scene, "shadow");
  if (S.shadow) { S.shadow.prim.show = ground && m.prim.show; if (S.shadow.prim.show) { const d = viewOf().dim; footScale.x = d[0] * 1.35 * sc; footScale.y = Math.max(d[1], d[0] * 0.3) * 1.5 * sc; footScale.z = 1; Cesium.Matrix4.multiplyByScale(poseM, footScale, shadowM); S.shadow.prim.modelMatrix = shadowM; } }
  Cesium.Matrix4.multiplyByUniformScale(poseM, sc, poseM); m.prim.modelMatrix = poseM;
  if (m.prim.show) S.bodyRect = bodyRect(poseM);
}
const corner = new Cesium.Cartesian3(), world = new Cesium.Cartesian3();
/** Rectangulo que ocupa el movil en pantalla (caja aproximada del tipo, algo recogida porque las esquinas sobran en vista oblicua). Lo usan los rotulos y el recorte de lineas y puntos. */
function bodyRect(matrix) {
  let box;
  if (S.model.composite) {       // globo: el conjunto completo, para que ningun rotulo tape la carga util (la trayectoria no se recorta contra el globo)
    const x = extent(S.stage), r = x.radius; box = [-r, r, -r, r, x.bottom, x.top];
  } else { const d = viewOf().dim, foot = (viewOf().foot || 0) * S.model.nominalH; box = [-d[0] / 2, d[0] / 2, -d[1] / 2, d[1] / 2, foot, foot + d[2]]; }
  let l = 1e9, t = 1e9, r = -1e9, b = -1e9;
  for (let k = 0; k < 8; k++) {
    Cesium.Cartesian3.fromElements(box[k & 1], box[2 + ((k >> 1) & 1)], box[4 + ((k >> 2) & 1)], corner); Cesium.Matrix4.multiplyByPoint(matrix, corner, world);
    const w = Cesium.SceneTransforms.worldToWindowCoordinates(scene, world); if (!w) return null; l = Math.min(l, w.x); t = Math.min(t, w.y); r = Math.max(r, w.x); b = Math.max(b, w.y);
  }
  const ix = (r - l) * (S.model.composite ? 0.06 : 0.02), iy = (b - t) * 0.01; return { l: l + ix, t: t + iy, r: r - ix, b: b - iy };
}
/** Primer punto fuera del cuerpo del movil en la direccion a→b (los enlaces nacen en su borde, no lo atraviesan). */
function outsideBody(a, b) {
  const r = S.bodyRect; if (!r || S.model.composite) return a; const wa = Cesium.SceneTransforms.worldToWindowCoordinates(scene, a), wb = Cesium.SceneTransforms.worldToWindowCoordinates(scene, b); if (!wa || !wb) return a;
  const span = insideSpan(wa, wb, r); return span && span[1] < 1 ? Cesium.Cartesian3.lerp(a, b, span[1], new Cesium.Cartesian3()) : a;
}
const gA = new Cesium.Cartesian3(), gB = new Cesium.Cartesian3();
/** Cordon de altura (aereo): del movil al suelo; el rotulo indica la altura de dibujo sobre el terreno (o el nivel de referencia si no hay relieve). */
function dropFrame() {
  const p = S.cur; const down = S.stage && (S.stage.stage === "landed" || S.stage.stage === "ground"); const on = markerReady && p && isAir() && !down && S.layers.altitude !== false; if (!on) { for (const e of [S.dropLine, S.foot]) e.show = false; S.dropShown = false; return; }
  const th = Number.isFinite(S.terrainH[p.obs]) ? S.terrainH[p.obs] : 0; const h = p.altM - th; const show = h > 40; S.dropLine.show = S.foot.show = S.dropShown = show; if (!show) return;
  Cesium.Cartesian3.fromDegrees(p.lon, p.lat, th, undefined, gA); Cesium.Cartesian3.lerp(markerPos, gA, 0.45, gB); S.footPos = gA.clone(); S.midPos = gB.clone(); S.dropPos = [outsideBody(markerPos, S.footPos), S.footPos]; S.dropLine.positions = S.dropPos;
  S.dropTitle = "↕ ≈ " + nf(h) + " m"; const ref = Number.isFinite(S.terrainH[p.obs]) ? "sobre el terreno (estimada)" : "sobre el nivel de referencia (estimada)"; S.dropSub = ref; S.dropText = S.dropTitle + " " + ref;
}


function update() {
  const t = displayTime(); if (t == null) { setMarkerReady(false); return; } S.tDisp = t; const fi = idxAt(t); const f = S.frames[fi];
  const g = fi < S.frames.length - 1 ? gapAt(fi) : null; S.inGap = !!g && t > f.t && t < S.frameTimes[fi + 1];
  const p = posAtAbs(t);                                          // en un intervalo sin datos la geometria devuelve la ultima posicion recibida
  if (!p || !Number.isFinite(p.lat) || !Number.isFinite(p.lon) || !Number.isFinite(p.altM)) { setMarkerReady(false); const msg = "posicion no valida en el instante " + t + " (cuadro " + fi + ")"; if (!pageErrors.includes(msg)) pageErrors.push(msg); return; }
  S.interpolated = !S.inGap && S.mode !== "inmediato" && S.frames.length > 1 && t < S.frameTimes[S.frames.length - 1] && t > S.frameTimes[0] && Math.abs(t - f.t) > 700;
  // Movil terrestre: se apoya sobre el relieve que se esta dibujando (el muestreado puede diferir y dejarlo flotando o hundido). Solo afecta al dibujo.
  let drawAlt = p.altM; if (terrainProvider && kindNow() === "ground") { const gh = scene.globe.getHeight(Cesium.Cartographic.fromDegrees(p.lon, p.lat, 0, gC)); if (Number.isFinite(gh)) drawAlt = gh + 0.25; }
  Cesium.Cartesian3.fromDegrees(p.lon, p.lat, drawAlt, undefined, markerPos); S.cur = { lat: p.lat, lon: p.lon, altM: drawAlt, frame: fi, obs: f.rep }; S.stage = isBalloon() ? stageAt(S.bf, t, drawAlt) : null; setMarkerReady(true);
  const d = motionDirection((off) => posAtAbs(S.frameTimes[0] + off), t - S.frameTimes[0], S.frameTimes[S.frameTimes.length - 1] - S.frameTimes[0], 2500); if (d && d.hSpeed >= CHASE.minHSpeedMps) S.heading = d.heading;
}
const gC = new Cesium.Cartographic();
let lastTrailAt = 0;
/** Seguimiento de un movil terrestre: el trayecto completo y todos los puntos «invaden» la escena, asi que se muestra solo el entorno de la posicion actual (estela reciente y las proximas observaciones). Al salir, se restaura todo. */
const lodOn = () => following() && !isAir();
const GAP_RGB = [170, 170, 178], INTERP_RGB = [255, 176, 0];
const quant = (c) => c.map((x) => Math.min(255, Math.round(x / 16) * 16));
const hC = new Cesium.Cartographic();
/** Vertice de dibujo: la posicion de la geometria unica; en tierra, apoyada sobre el relieve dibujado (igual que el movil). */
function vertex(q, drape) {
  let h = q.altM; if (drape) { const g = scene.globe.getHeight(Cesium.Cartographic.fromDegrees(q.lon, q.lat, 0, hC)); if (Number.isFinite(g)) h = g + 0.25; }
  return cart(q.lat, q.lon, h);
}
/** Dibuja trayecto y puntos del instante mostrado (a lo sumo 12 veces por segundo; la cabeza, hasta el movil, en cada cuadro). */
function trailFrame() {
  const n = S.obs.length; if (!n || !S.pos || !S.cur || !S.path) { trail.draw([], null, false); S.runs = []; return; }
  const now = performance.now(), full = now - lastTrailAt >= 80 || S.lodDirty, cf = S.cur.frame, rep = S.cur.obs, nf2 = S.frames.length, clip = S.bodyRect;
  const lo = lodOn() ? Math.max(0, cf - 28) : 0, hi = lodOn() ? Math.min(nf2 - 1, cf + 10) : nf2 - 1, drape = !!terrainProvider && kindNow() === "ground" && lodOn();
  if (full) {
    lastTrailAt = now; S.lodDirty = false; const runs = []; let run = null; S.segDrawn = new Set(); S.segDash = 0;
    for (let i = lo; i < hi; i++) {
      if (i === cf) { run = null; }
      const past = i < cf, a = S.frames[i + 1].rep;
      if (S.gapFrames.has(i)) { run = null; continue; }               // intervalo sin datos: no se une con ninguna linea (la posicion en ese lapso se desconoce)
      const direct = S.frameTimes[i + 1] - S.frameTimes[i] > MAX_SMOOTH_MS; if (i !== cf) { S.segDrawn.add(i); if (direct) S.segDash++; }            // sin observaciones intermedias: la linea es una interpolacion directa y se dibuja discontinua
      const rgb = quant(rampFor(a)), isPast = past, key = (isPast ? "p" : "f") + (direct ? "d" : "s") + rgb.join(",");
      if (i === cf) continue;                                       // el tramo en curso se agrega en cada cuadro
      const pts = S.path.segment(i).map((q) => vertex(q, drape));
      if (!run || run.key !== key) { run = { key, kind: direct ? "dash" : isPast ? "past" : "future", rgb, alpha: isPast ? 1 : lodOn() ? 0.3 : 0.6, width: isPast ? S.pathW : Math.max(1.8, S.pathW * 0.62), pts }; runs.push(run); }
      else for (let k = 1; k < pts.length; k++) run.pts.push(pts[k]);
    }
    S.runs = runs;
  }
  // (en el globo no se recorta: la trayectoria llega hasta la carga util y el modelo tapa lo que queda detras)
  // tramo en curso: de la ultima observacion recibida a la posicion dibujada (lo estimado, en ambar discontinuo) y de ahi a la siguiente (atenuado)
  const head = [];
  if (cf >= lo && cf < hi && !S.gapFrames.has(cf)) {
    const t = S.tDisp, t0 = S.frameTimes[cf], t1 = S.frameTimes[cf + 1], rgb = quant(rampFor(S.frames[cf + 1].rep));
    const done = t > t0 ? S.path.segment(cf, Math.min(t, t1)).map((q) => vertex(q, drape)) : [];
    if (done.length) { done[done.length - 1] = markerPos.clone(); head.push({ kind: S.interpolated ? "dash" : "past", rgb: S.interpolated ? INTERP_RGB : rgb, alpha: 1, width: S.pathW, pts: done }); }
    if (t < t1) { const rest = []; for (let k = 0; k <= 6; k++) rest.push(vertex(S.path.at(t + ((t1 - t) * k) / 6), drape)); rest[0] = markerPos.clone(); head.push({ kind: "future", rgb, alpha: lodOn() ? 0.3 : 0.6, width: Math.max(1.8, S.pathW * 0.62), pts: rest }); }
  }
  trail.draw((S.runs || []).concat(head), S.model && S.model.composite ? null : clip, !!S.layers.path);
  S.head = head.length && head[0].kind !== "future" ? head[0].pts[head[0].pts.length - 1] : null;
  if (!full) return;
  // marcadores de eventos: tampoco se dibujan encima del cuerpo del movil
  for (const e of eventEntities) { const w = clip && S.layers.events ? Cesium.SceneTransforms.worldToWindowCoordinates(scene, e.__pos) : null; e.show = !!S.layers.events && !(w && w.x >= clip.l && w.x <= clip.r && w.y >= clip.t && w.y <= clip.b); }
  // puntos: se separan al menos unos pixeles en pantalla (siempre la primera, la ultima y la seleccionada); ninguno sobre el cuerpo del movil
  let lx = -1e9, ly = -1e9; const lob = lodOn() ? Math.max(0, rep - 28) : 0, hib = lodOn() ? Math.min(n - 1, rep + 10) : n - 1;
  for (let i = 0; i < points.length; i++) {
    const pt = points.get(i); let show = !!S.layers.obs && i >= lob && i <= hib; const keep = i === 0 || i === n - 1 || i === S.selIdx;
    if (show) { const w = Cesium.SceneTransforms.worldToWindowCoordinates(scene, S.pos[i]); if (w) { if (clip && w.x >= clip.l && w.x <= clip.r && w.y >= clip.t && w.y <= clip.b && i !== S.selIdx) show = false; else if (!keep && Math.hypot(w.x - lx, w.y - ly) < 13) show = false; else { lx = w.x; ly = w.y; } } }
    pt.show = show; if (show) { pt.color = col(rampFor(i), i <= rep ? 0.98 : 0.4); pt.pixelSize = i === S.selIdx ? 11 : isAir() ? 5 : 6.5; pt.outlineColor = i === S.selIdx ? Cesium.Color.WHITE : Cesium.Color.WHITE.withAlpha(i <= rep ? 0.85 : 0.35); pt.outlineWidth = i === S.selIdx ? 2 : 1; if (drape) pt.position = vertex({ lat: S.obs[i].lat, lon: S.obs[i].lon, altM: S.dispAlt[i] }, true); else if (pt.position !== S.pos[i]) pt.position = S.pos[i]; }
  }
}

// ------------------------------------------------------------------ rotulos
const PANEL_IDS = ["rail", "info", "telemetry", "receptions", "timeline", "legend", "badge", "cloudBadge", "charts", "toast", "menuTracks", "menuCam", "menuLayers"];
let panelRects = [], panelRectsAt = 0;
function obstacles() {
  const now = performance.now(); if (now - panelRectsAt > 200) {
    panelRectsAt = now; panelRects = [];
    const add = (e) => { if (!e || e.hidden) return; const b = e.getBoundingClientRect(); if (b.width > 0 && b.height > 0 && getComputedStyle(e).visibility !== "hidden") panelRects.push({ l: b.left, t: b.top, r: b.right, b: b.bottom }); };
    PANEL_IDS.forEach((id) => add($(id))); add(document.querySelector(".cesium-viewer-bottom"));
  }
  return panelRects;
}
const labelScreen = new Cesium.Cartesian2();
const screenOf = (p) => Cesium.SceneTransforms.worldToWindowCoordinates(scene, p, labelScreen);
/** Rotulo del movil: indicativo; debajo, tipo, un dato util y el estado de la posicion (observada, interpolada o sin datos). */
function subjectLabel() {
  const o = S.obs[S.cur.obs], type = S.model && S.model.type !== "neutral" ? (TYPES[S.model.type] || {}).label : "";
  if (S.inGap) return { title: S.meta.call, sub: "Sin datos · última " + hmsUtc(o.t) + " UTC", tone: "gap" };
  const parts = []; if (isAir()) { const a = S.alts[S.cur.obs]; if (Number.isFinite(a)) parts.push(nf(a) + " m"); if (S.stage) parts.push(STAGE_TEXT[S.stage.stage].toLowerCase()); else { const ph = S.fl && S.fl.phaseOf(S.cur.obs); if (ph === "ascent") parts.push("ascenso"); else if (ph === "descent") parts.push("descenso"); } }
  else { const mv = S.motion[S.cur.obs]; if (type) parts.push(type); if (mv && Number.isFinite(mv.v)) parts.push(nf(mv.v) + " km/h"); }
  parts.push(S.interpolated ? "interpolada" : "observada"); return { title: S.meta.call, sub: parts.join(" · "), tone: S.interpolated ? "interp" : "obs" };
}
function labelsFrame() {
  const items = [], W = viewer.canvas.clientWidth, H = viewer.canvas.clientHeight; const D = markerReady ? Math.max(60, Cesium.Cartesian3.distance(camera.positionWC, markerPos)) : 0;
  const obs = obstacles().slice(); if (S.bodyRect) obs.push(S.bodyRect);
  if (markerReady && S.cur && S.layers.labels !== false) {
    const w = screenOf(markerPos); if (w) items.push({ id: "subject", x: w.x, y: w.y, rect: S.bodyRect, prio: 100, must: true, ...subjectLabel() });
    if (S.dropShown) { const d = screenOf(S.midPos); if (d) items.push({ id: "drop", x: d.x, y: d.y, prio: 10, title: S.dropTitle, sub: S.dropSub, tone: "plain" }); }
  }
  if (S.layers.labels !== false) {
    if (S.layers.events) for (const e of eventEntities) {
      const dc = Cesium.Cartesian3.distance(camera.positionWC, e.__pos); if (dc > e.__range || (markerReady && Cesium.Cartesian3.distance(e.__pos, markerPos) <= 0.3 * D)) continue;      // junto al movil sobra: lleva su propio rotulo
      const w = screenOf(e.__pos); if (w) items.push({ id: e.id, x: w.x, y: w.y, prio: e.__prio, ...e.__lab });
    }
    if (S.layers.receivers) { const on = new Set(S.layers.links ? currentReceivers().map(keyOf) : []); for (const [k, m] of S.rxMarkers) {
      const active = on.has(k); if (!active && Cesium.Cartesian3.distance(camera.positionWC, m.pos) > 3e5) continue; const w = screenOf(m.pos);
      if (w) items.push({ id: "rx-" + k, x: w.x, y: w.y, prio: active ? 40 : 8, title: m.r.call + (m.r.cls === "acreditada" ? "" : " ~"), sub: active ? KIND_SHORT[m.r.kind] || "" : "", tone: m.r.kind });
    } }
  }
  labels.frame(items, obs, W, H);
}
const KIND_SHORT = { rf: "recepción RF", digi: "digipeater", igate: "iGate", inet: "internet" };

// ------------------------------------------------------------------ camaras: un solo sistema de controles (camera.js); el modo decide que se mira y desde donde. Cambiar de camara NO toca el instante ni la reproduccion.
// Perspectivas del seguimiento: acimut respecto de «detras» y elevacion (grados). El cambio entre ellas es progresivo; arrastrar y la rueda ajustan sobre la elegida.
const VIEWS = { natural: { az: 40, el: 22, airEl: 17 }, rear: { az: 0, el: 31, airEl: 26 }, side: { az: 74, el: 15, airEl: 8 }, orbit: { az: 40, el: 22, airEl: 17 } };
const cam = { mode: "free", state: null, target: null, prevOffset: null, prevNow: 0, prevHeading: null, view: VIEWS[store.get("followView", "natural")] ? store.get("followView", "natural") : "natural", cur: null, spin: 0, prevFrame: 0, fixed: null, mid: null };
const following = () => cam.mode === "follow";
const payload = new Cesium.Cartesian3(), look = new Cesium.Cartesian3(), upAxis = new Cesium.Cartesian3();
const trackBounds = () => { const bs = Cesium.BoundingSphere.fromPoints(S.pos && S.pos.length ? S.pos : [markerPos]); bs.radius = Math.max(bs.radius, 150); return bs; };       // estacion fija o un solo punto: radio 0 daria un encuadre degenerado
const fitDist = (r) => { const fy = camera.frustum.fovy || 1, ar = camera.frustum.aspectRatio || 1.6, fx = 2 * Math.atan(Math.tan(fy / 2) * ar); return (r / Math.sin(Math.min(fy, fx) / 2)) * 1.02; };
/** Perspectiva base de las camaras que miran un punto fijo. */
function fixedBase(mode) {
  if (mode === "overview" || mode === "top") {
    const bs = trackBounds(), c = Cesium.Cartographic.fromCartesian(bs.center), alts = S.dispAlt.filter(Number.isFinite), h = alts.length ? (Math.min(...alts) + Math.max(...alts)) / 2 : 0;
    const target = Cesium.Cartesian3.fromRadians(c.longitude, c.latitude, Math.max(0, h));
    return mode === "top" ? { target, az: Math.PI, el: 89.7 * DEG, dist: bs.radius * 2.6 } : { target, az: overviewAz(), el: 27 * DEG, dist: fitDist(bs.radius) * 1.25 };
  }
  const r = isAir() ? 4000 : 350; return { target: Cesium.Cartesian3.clone(S.cur ? markerPos : trackBounds().center), az: S.heading + Math.PI, el: 35 * DEG, dist: r * 3.2 };
}
/** Azimut de la vista general: de costado respecto de la direccion general del recorrido (primero a ultimo punto), para que la altura se aprecie; sin desplazamiento horizontal apreciable, desde el sur. */
function overviewAz() {
  const n = S.obs.length; if (n < 2) return Math.PI; const a = S.obs[0], b = S.obs[n - 1], dx = (b.lon - a.lon) * Math.cos(((a.lat + b.lat) / 2) * DEG) * 111320, dy = (b.lat - a.lat) * 111320;
  if (Math.hypot(dx, dy) < 300) return Math.PI; const bearing = Math.atan2(dx, dy); return bearing + Math.PI / 2;
}
/** La vista actual convertida en base de la camara libre (no salta). */
function currentAsBase() {
  const mid = new Cesium.Cartesian2(viewer.canvas.clientWidth / 2, viewer.canvas.clientHeight / 2), ray = camera.getPickRay(mid);
  let target = ray && scene.globe.pick(ray, scene); const g = rig.current(); if (g && following() === false) target = g.target;
  if (!target) target = Cesium.Cartesian3.add(camera.positionWC, Cesium.Cartesian3.multiplyByScalar(camera.directionWC, 5e4, new Cesium.Cartesian3()), new Cesium.Cartesian3());
  const inv = Cesium.Matrix4.inverseTransformation(Cesium.Transforms.eastNorthUpToFixedFrame(target), new Cesium.Matrix4()), p = Cesium.Matrix4.multiplyByPoint(inv, camera.positionWC, new Cesium.Cartesian3()), d = Cesium.Cartesian3.magnitude(p);
  return { target: Cesium.Cartesian3.clone(target), az: Math.atan2(p.x, p.y), el: Math.asin(Math.max(-1, Math.min(1, p.z / Math.max(1, d)))), dist: d };
}
function cameraFrame() {
  if (!following()) { if (cam.fixed) { rig.apply(cam.fixed); camInfo(); } return; }
  if (!S.cur || !S.frameTimes.length) return;
  const now = performance.now(), t0 = S.frameTimes[0], total = Math.max(1, S.frameTimes[S.frameTimes.length - 1] - t0), offset = S.tDisp - t0;
  const playing = S.mode === "reproduccion" ? !!(S.playback && S.playback.playing) : S.mode === "fluido"; const speed = S.mode === "reproduccion" && S.playback ? S.playback.speed : 1; const dtMs = cam.prevNow ? now - cam.prevNow : Infinity;
  const jump = isTimeJump({ prevOffsetMs: cam.prevOffset, offsetMs: offset, dtRealMs: dtMs, playing, speed });
  if (!(offset === cam.prevOffset && !jump && cam.state && cam.target)) cam.target = viewTarget(motionDirection((o) => posAtAbs(t0 + o), offset, total, CHASE.windowMs * Math.sqrt(Math.max(1, speed))), cam.prevHeading) ?? cam.target;
  if (!cam.target) cam.target = { heading: S.heading, pitch: 0 };
  cam.prevOffset = offset; cam.prevNow = now;
  cam.state = stepChase(cam.state, cam.target, Math.min(dtMs, 250) / 1000, speed, jump || dtMs > 400); cam.prevHeading = cam.state.heading;
  const p = S.cur, air = isAir(), th = Number.isFinite(S.terrainH[p.obs]) ? S.terrainH[p.obs] : 0, agl = Math.max(0, p.altM - th), h = cam.state.heading, vw = viewOf(), view = VIEWS[cam.view];
  const frameS = Math.min(0.1, cam.prevFrame ? (now - cam.prevFrame) / 1000 : 0); cam.prevFrame = now; if (cam.view === "orbit") cam.spin += frameS * 7;
  const wantAz = view.az + (cam.view === "orbit" ? cam.spin : 0), wantEl = air ? view.airEl : view.el, k = cam.cur ? 1 - Math.exp(-frameS / 0.45) : 1;
  if (!cam.cur) cam.cur = { az: wantAz, el: wantEl }; else { cam.cur.az += (cam.view === "orbit" ? wantAz - cam.cur.az : wrapDeg(wantAz - cam.cur.az)) * k; cam.cur.el += (wantEl - cam.cur.el) * k; }
  // Distancia SEGUN EL TIPO: aereo = crece con la altura (se ve el terreno y el recorrido); terrestre y embarcacion = la de cada vehiculo (a decenas de metros).
  const base = air ? Math.min(4500, Math.max(vw.dist, 380 + agl * 0.045)) : kindNow() === "marine" ? Math.max(150, vw.dist) : vw.dist;
  // Se mira al centro del cuerpo dibujado (no a su punto de apoyo): el objeto queda entero y centrado.
  const m = S.model, ref = m ? m.nominalH : 1, D = Math.max(6, base * rig.user.zoom), px = m ? targetPx(ref * pxPerMeter(D)) : 0;
  let frac = vw.mid; if (m && m.composite && S.stage) { const x = extent(S.stage), want = ((x.bottom + x.top) / 2) / ref; cam.mid = cam.mid == null || jump ? want : cam.mid + (want - cam.mid) * k; frac = cam.mid; }
  const au = (frac * px) / pxPerMeter(base * rig.user.zoom || base);
  Cesium.Cartesian3.fromDegrees(p.lon, p.lat, p.altM, undefined, payload); Cesium.Ellipsoid.WGS84.geodeticSurfaceNormal(payload, upAxis); Cesium.Cartesian3.add(payload, Cesium.Cartesian3.multiplyByScalar(upAxis, au, look), look);
  const g = rig.apply({ target: look, az: h + Math.PI + cam.cur.az * DEG, el: cam.cur.el * DEG, dist: base });
  camInfo({ moveHeadingDeg: h / DEG, kind: air ? "air" : "ground", aglM: agl, view: cam.view, azDeg: cam.cur.az, backM: g.dist * Math.cos(g.el) * Math.cos(g.az - h - Math.PI), aboveM: au + g.dist * Math.sin(g.el) });
}
/** Geometria aplicada (la leen las autopruebas). */
function camInfo(extra) {
  const g = rig.current(); S.camGeom = g ? Object.assign({ mode: S.camMode, distM: g.dist, elDeg: g.el / DEG, azFromNorthDeg: g.az / DEG, viewHeadingDeg: camera.heading / DEG, viewPitchDeg: camera.pitch / DEG, onTerrain: g.terrain, eyeHeightM: g.eyeHeight }, extra) : null;
}
const wrapDeg = (d) => ((((d + 180) % 360) + 360) % 360) - 180;
/** Grosor de la trayectoria (px): uno de los valores del menu; se recuerda. */
function setPathWidth(v) { const w = Number(v); if (!PATH_W.some(([k]) => Number(k) === w)) return; S.pathW = w; store.set("pathWidth", w); S.lodDirty = true; }
/** Cambia de perspectiva dentro del seguimiento (se recuerda). */
function setView(view) { if (!VIEWS[view]) return; cam.view = view; cam.spin = 0; if (view !== "orbit" && cam.cur) cam.cur.az = wrapDeg(cam.cur.az); store.set("followView", view); }
function setCamera(mode, opt) {
  if (VIEWS[mode]) { setView(mode); mode = "follow"; }
  if (!S.obs.length && mode !== "free") return; const instant = !!(opt && opt.instant);
  const fixed = mode === "follow" ? null : mode === "free" ? currentAsBase() : fixedBase(mode);
  rig.enter(instant); cam.mode = S.camMode = mode; cam.fixed = fixed; S.lodDirty = true; markCam();
  if (mode === "follow") Object.assign(cam, { state: null, target: null, prevOffset: null, prevNow: 0, prevHeading: null, cur: null, spin: 0, prevFrame: 0, mid: null });
}
/** Centrar: en la observacion seleccionada (camara libre sobre ella) o, sin seleccion, volver a la perspectiva predeterminada del modo actual. */
function centerOnSubject() {
  const i = S.selIdx; if (i < 0 || !S.pos) { rig.reset(); toast("Perspectiva predeterminada"); return; }
  const dist = Math.max(300, Math.min(2e4, Cesium.Cartesian3.distance(camera.positionWC, S.pos[i]))), base = { target: Cesium.Cartesian3.clone(S.pos[i]), az: camera.heading + Math.PI, el: Math.max(0.35, -camera.pitch), dist };
  rig.enter(false); cam.mode = S.camMode = "free"; cam.fixed = base; S.lodDirty = true; markCam();
}
rig.onUser((what) => { if (what === "reset") { cam.spin = 0; S.lodDirty = true; } });
function applyKind() {
  const k = kindNow(); recomputeAlt(); ensureModel();
  // Rumbo y suavizado por tipo: un movil terrestre usa una ventana mas larga y un umbral de rumbo mayor (el GPS parado «baila»: no debe girar la camara en las detenciones).
  if (k === "air") Object.assign(CHASE, { tauS: 1.3, windowMs: 4000, minHSpeedMps: 0.4, pitchGain: 0, maxBankDeg: 0 }); else Object.assign(CHASE, { tauS: 2.4, windowMs: 7000, minHSpeedMps: 1.5, pitchGain: 0, maxBankDeg: 0 });
}

// ------------------------------------------------------------------ interfaz: formatos
const pad2 = (n) => String(n).padStart(2, "0"); const nf = (v, d = 0) => (Number.isFinite(v) ? v.toLocaleString("es-UY", { minimumFractionDigits: d, maximumFractionDigits: d }) : "—");
const dtLocal = (ms) => { const d = new Date(ms); return pad2(d.getDate()) + "/" + pad2(d.getMonth() + 1) + "/" + d.getFullYear() + " " + pad2(d.getHours()) + ":" + pad2(d.getMinutes()) + ":" + pad2(d.getSeconds()); };
const hmsUtc = (ms) => new Date(ms).toISOString().slice(11, 19);
const dur = (ms) => { const s = Math.max(0, Math.round(ms / 1000)); const h = Math.floor(s / 3600), m = Math.floor((s % 3600) / 60); return (h ? h + " h " : "") + pad2(m) + " min " + pad2(s % 60) + " s"; };
const durShort = (ms) => { const s = Math.max(0, Math.round(ms / 1000)); return pad2(Math.floor(s / 3600)) + ":" + pad2(Math.floor((s % 3600) / 60)) + ":" + pad2(s % 60); };
const tagHtml = (t, calc) => '<span class="tag' + (calc ? " calc" : "") + '">' + t + "</span>";
const el = (tag, cls, txt) => { const e = document.createElement(tag); if (cls) e.className = cls; if (txt != null) e.textContent = txt; return e; };
const compass = (d) => ["N", "NNE", "NE", "ENE", "E", "ESE", "SE", "SSE", "S", "SSO", "SO", "OSO", "O", "ONO", "NO", "NNO"][Math.round(d / 22.5) % 16] + " (" + Math.round(d) + "°)";
const medText = (m) => (m === "RF" ? "RF (esta estación)" : m === "IS" ? "APRS-IS" : m === "RF+IS" ? "RF + APRS-IS" : "no registrada");

function subjectIndex() { return S.selIdx >= 0 ? S.selIdx : S.cur ? S.cur.obs : -1; }

function renderInfo() {
  const n = S.obs.length; const i = subjectIndex(); $("infoTitle").textContent = S.meta.title || S.meta.call || "Sin estación";
  const mt = S.model ? (TYPES[S.model.type] || TYPES.neutral).label : "";
  $("infoKind").textContent = ""; if (n) for (const chip of [{ air: "Aéreo", ground: "Terrestre", marine: "Embarcación" }[kindNow()], S.kindPref === "auto" ? "automático" : "elegido", mt]) if (chip) $("infoKind").appendChild(el("span", null, chip)); $("infoKind").title = ""; $("infoKind").title = n ? "Clasificación " + (S.kindPref === "auto" ? "automática: " + S.kindInfo.reason + ". " : "manual. ") + "Representación del objeto: " + (S.modelPref === "auto" ? (S.meta.symbol ? "según el símbolo APRS «" + S.meta.symbol + "»" : "símbolo APRS desconocido: marcador neutro") : "elegida manualmente") + "; es ilustrativa y no afirma características físicas." : "";
  const tb = $("infoTable"); tb.textContent = ""; $("infoGo").hidden = S.selIdx < 0;
  // row(rotulo, valor, nota visible solo si es del instante, etiquetas, ayuda contextual): la ayuda (ⓘ) reemplaza a las explicaciones permanentes
  const row = (a, b, small, tags, help) => { const tr = el("tr"); const td1 = el("td", null, a); const td2 = el("td"); td2.append(document.createTextNode(b)); if (tags) td2.insertAdjacentHTML("beforeend", tags); if (help) { const i = el("span", "hlp", "ⓘ"); i.title = help; td2.appendChild(i); } if (small) td2.appendChild(el("small", null, small)); tr.append(td1, td2); tb.appendChild(tr); };
  if (i < 0 || !n) { row("Estado", "Sin observaciones"); $("infoCounts").textContent = ""; return; }
  const s = S.obs[i], sel = S.selIdx >= 0;
  const state = sel ? "Observación seleccionada" : S.inGap ? "Intervalo sin datos" : S.interpolated ? "Posición interpolada" : "Observación recibida"; row("Estado", state, sel ? null : S.interpolated ? "Entre dos observaciones: no es un paquete recibido." : S.inGap ? "Posición desconocida; última conocida a las " + hmsUtc(s.t) + " UTC." : null, S.interpolated && !sel ? tagHtml("calculado", true) : "");
  row("Indicativo", S.meta.call || "—"); row(S.interpolated || S.inGap ? "Última recibida" : "Recibida", dtLocal(s.t), hmsUtc(s.t) + " UTC");
  const a = S.alts[i]; row("Altitud", Number.isFinite(a) ? nf(a) + " m" : "desconocida", Number.isFinite(a) ? null : "La estación no la informó.", "", Number.isFinite(a) ? "Altitud reportada por la estación (" + (s.altSrc || "APRS") + "). La referencia vertical (nivel del mar, elipsoide u otra) no está identificada." : "");
  const th = S.terrainH[i]; row("Terreno", Number.isFinite(th) ? nf(th) + " m" : "no disponible", null, Number.isFinite(th) ? tagHtml("Cesium", true) : "", Number.isFinite(th) ? "Elevación del terreno según Cesium; no la transmitió la estación." : "Sin relieve cargado: no hay elevación del terreno.");
  if (Number.isFinite(a) && Number.isFinite(th)) { row("Sobre el terreno", "≈ " + nf(a - th) + " m", null, tagHtml("estimado", true), "Estimación: altitud reportada menos elevación del terreno. La referencia vertical de la altitud reportada no está identificada, así que puede diferir."); }
  row("Altura de dibujo", nf(S.dispAlt[i]) + " m", null, tagHtml("visual", false), S.floorCorrected && isAir() ? "Solo para dibujar; ajustada al terreno en " + S.floorCorrected + " observaciones. El dato original no se modifica." : "Solo para dibujar; no altera los datos.");
  const m = S.motion[i]; row("Velocidad", m && Number.isFinite(m.v) ? nf(m.v, m.derived ? 1 : 0) + " km/h" : "—", null, m && m.derived && Number.isFinite(m.v) ? tagHtml("calculado", true) : "", m && m.derived && Number.isFinite(m.v) ? "Calculada con la posición anterior; la estación no la declaró." : "");
  row("Rumbo", Number.isFinite(s.crs) ? Math.round(s.crs) + "°" : "—"); row("Posición", s.lat.toFixed(5) + ", " + s.lon.toFixed(5));
  row("Procedencia", medText(s.med), null, "", (s.origin ? "Origen del dato: " + ({ db: "historial local", log: "log de Dire Wolf", live: "en vivo", "aprs.fi": "aprs.fi (importado)" }[s.origin] || s.origin) + ". " : "") + (s.path ? "Ruta: " + s.path : ""));
  if (S.stage && !sel) {
    row("Fase", STAGE_TEXT[S.stage.stage], null, tagHtml("estimado", true), "Fase estimada: " + S.stage.certainty + ".");
    if (S.stage.envelope > 0 && ["ground", "ascent"].includes(S.stage.stage)) row("Diámetro del globo", "≈ " + nf(S.stage.envelope, 1) + " m", null, tagHtml("estimado", true), "Modelo: gas ideal con presión y temperatura de la atmósfera estándar y un diámetro de lanzamiento representativo de 1,7 m. No es una medición; el dibujo se amplía para reconocerlo.");
  } else if (isAir() && S.fl && !sel) { const ph = S.fl.phaseOf(i); if (ph && ph !== "unknown") row("Fase", PHASE_TEXT[ph], null, tagHtml("calculado", true)); }
  if (isAir() && Number.isFinite(a)) {
    if (S.stage && ["ascent", "descent", "opening", "burst"].includes(S.stage.stage) && !S.inGap) { const w = driftWind(S.obs, i); if (w) row("Viento", nf(w.kmh) + " km/h" + (w.fromDeg == null ? "" : " del " + compass(w.fromDeg)), null, tagHtml("calculado", true), "Estimado con la deriva horizontal del globo en ±45 s: se mueve con el aire. Corresponde a esa altura y ese momento."); }
    const st = isa(a); row("Aire (estándar)", nf(st.T - 273.15) + " °C · " + nf(st.P / 100, st.P < 10000 ? 1 : 0) + " hPa", null, tagHtml("modelo", true), "Atmósfera estándar (OACI) para la altitud reportada: valores típicos, no medidos ese día.");
  }
  $("infoEvText").textContent = s.ev || "Sin evidencia de recepción registrada para esta observación.";
  const c = S.counts; $("infoCounts").textContent = c ? c.original + " observaciones originales · " + c.representable + " representables · " + c.instants + " instantes distintos" + (c.sharedInstant ? " (" + c.sharedInstant + " comparten instante)" : "") + " · " + c.renderPoints + " vértices de dibujo" + (c.invalid ? " · " + c.invalid + " sin coordenadas válidas" : "") : "";
}

function renderReceptions() {
  const body = $("rxBody"); body.textContent = ""; const list = S.selIdx >= 0 ? receiversOf(S.obs[S.selIdx], S.own) : currentReceivers();
  $("rxTitle").textContent = "Recepciones (" + list.length + ")";
  if (!S.obs.length) { body.appendChild(el("div", "emptyNote", "Sin recorrido.")); return; }
  if (!list.length) { body.appendChild(el("div", "emptyNote", "Esta observación no documenta receptores: no hay evidencia de quién la recibió.")); return; }
  for (const r of list) {
    const row = el("div", "rxRow"); const dot = el("span", "dot"); dot.style.background = LINK_COLOR[r.kind] || "#999"; const mid = el("div"); mid.appendChild(el("b", null, r.call)); mid.appendChild(el("small", null, (KIND_TEXT[r.kind] || r.kind) + (r.also ? " + reenvío a APRS-IS" : ""))); const t = el("small", r.lat == null ? "noPos" : r.cls === "acreditada" ? "" : "approx", r.lat == null ? "sin posición" : r.cls === "acreditada" ? "histórica" : r.cls === "actual" ? "actual ~" : r.cls === "posterior" ? "ref. posterior ~" : r.cls === "anterior" ? "ref. anterior ~" : "aprox. ~"); t.title = r.lat == null ? "No hay posición verificable de este receptor: no se dibuja el enlace." : (POS_TEXT[r.cls] || "") + (r.ps ? " · " + r.ps : ""); const right = el("div"); right.appendChild(t); { const ob = S.selIdx >= 0 ? S.obs[S.selIdx] : (S.cur ? S.obs[S.cur.obs] : null); if (r.lat != null && ob && ob.lat != null) { const dk = haversineKm(r.lat, r.lon, ob.lat, ob.lon); right.appendChild(el("small", null, dk.toFixed(dk < 10 ? 1 : 0) + " km")); } }
    row.title = r.evidence || ""; row.append(dot, mid, right); body.appendChild(row);
  }
  const hlp = $("rxHelp"); if (hlp) hlp.title = "iGate (qAR/qAO) = reenvío a APRS-IS: el código q no prueba por sí solo una recepción RF. Solo se dibujan enlaces a receptores con posición verificable; «histórica» = posición acreditada para ese momento, «actual» = la posición conocida hoy, que puede no ser la de entonces.";
}

function renderTelemetry() {
  const body = $("telBody"); body.textContent = ""; const n = S.obs.length; if (!n) { body.appendChild(el("div", "emptyNote", "Sin recorrido.")); return; }
  const i = subjectIndex(); S.telRows = []; const stale = S.selIdx < 0 && (S.inGap || S.interpolated);
  if (stale && i >= 0) { const b = el("div", "staleNote"); b.textContent = (S.inGap ? "Intervalo sin datos" : "Entre observaciones") + " · últimos valores conocidos (" + hmsUtc(S.obs[i].t) + " UTC), no los de este instante"; body.appendChild(b); }
  for (const ch of S.channels) {
    const v = i >= 0 ? ch.series[i] : null; const row = el("div", "chRow" + (stale ? " stale" : "") + (S.charts && S.charts.st.active.includes(ch.id) ? " sel" : "")); const nm = el("span", "n", ch.name + (ch.src === "calculado" ? " (calc.)" : "")); nm.title = ch.note; const val = el("span", "v", v == null ? "—" : (stale ? "últ. " : "") + nf(v, Math.abs(v) >= 100 ? 0 : 1) + " " + ch.unit); if (stale && v != null) val.title = "Último valor conocido; no corresponde a este instante."; const cv = document.createElement("canvas"); row.append(nm, val, cv);
    row.addEventListener("click", () => { if (!S.charts) return; const a = S.charts.st.active; S.charts.setActive(a.includes(ch.id) ? a.filter((x) => x !== ch.id) : a.concat([ch.id]).slice(-3)); if ($("charts").hidden) toggleCharts(true); renderTelemetry(); }); body.appendChild(row); S.telRows.push({ ch, cv });
  }
  const raw = i >= 0 ? S.obs[i].raw : ""; if (raw) { const row = el("div", "chRow"); const nm = el("span", "n", "Campos sin definición"); nm.title = "Tokens P/S/C del comentario: no tienen significado verificado; se muestran tal como llegaron."; row.append(nm, el("span", "v", raw)); body.appendChild(row); }
  if (!S.channels.length && !raw) body.appendChild(el("div", "emptyNote", "La estación no informó telemetría ni altitud en estas observaciones."));
  drawSparks();
}
function drawSparks() {
  const n = S.obs.length; if (!n || !S.telRows) return; const t0 = S.obs[0].t, span = Math.max(1, S.obs[n - 1].t - t0); const gapAfter = new Set(S.gaps.map((g) => g.b)); const i = subjectIndex();
  for (const { ch, cv } of S.telRows) {
    const dpr = window.devicePixelRatio || 1, w = cv.clientWidth, h = cv.clientHeight; if (!w || !h) continue; if (cv.width !== Math.round(w * dpr)) { cv.width = Math.round(w * dpr); cv.height = Math.round(h * dpr); }
    const g = cv.getContext("2d"); g.setTransform(dpr, 0, 0, dpr, 0, 0); g.clearRect(0, 0, w, h); const vals = ch.series.filter((x) => x != null); if (!vals.length) continue;
    const lo = Math.min(...vals), hi = Math.max(...vals), rg = hi - lo || 1; const X = (t) => ((t - t0) / span) * (w - 2) + 1, Y = (v) => h - 2 - ((v - lo) / rg) * (h - 4);
    g.strokeStyle = ch.color; g.lineWidth = 1.2; g.beginPath(); let pen = false; ch.series.forEach((v, k) => { if (v == null || gapAfter.has(k)) pen = false; if (v == null) return; const x = X(S.obs[k].t), y = Y(v); if (pen) g.lineTo(x, y); else g.moveTo(x, y); pen = true; }); g.stroke();
    if (i >= 0) { g.strokeStyle = "rgba(255,255,255,.8)"; g.beginPath(); const x = X(S.obs[i].t); g.moveTo(x, 0); g.lineTo(x, h); g.stroke(); }
  }
}

let panelSig = "";
function refreshPanels(force) {
  const sig = [S.cur ? S.cur.frame : -1, S.selIdx, S.interpolated, S.inGap, S.obs.length, S.terrainSampled, S.kindPref, S.mode, S.stage ? S.stage.stage : ""].join("|"); if (!force && sig === panelSig) return; panelSig = sig;
  renderInfo(); renderTelemetry(); renderReceptions(); updateLegend();
  const empty = !S.obs.length; $("empty").hidden = !empty; if (empty) $("emptyText").textContent = S.tracks.length ? "Elija un recorrido guardado o seleccione una estación en el mapa." : "Seleccione una estación en el mapa o abra un recorrido guardado.";
}

// ------------------------------------------------------------------ graficos, linea temporal y reproduccion
function refreshCharts() {
  if (!S.charts) S.charts = createCharts($("chartsHost"), $("chartChips"), (t) => seekAbs(t));
  const marks = S.events.filter((e) => ["apogee", "landing", "burst"].includes(e.type)).map((e) => ({ t: e.t, color: e.type === "apogee" ? "rgba(255,225,77,.7)" : "rgba(255,123,123,.7)" }));
  S.charts.setData(S.obs.map((s) => s.t), S.channels, S.gaps, marks); if (S.chartsOn === undefined) S.chartsOn = store.get("charts", false); applyCharts();
}
function applyCharts() { const on = !!S.chartsOn && S.obs.length > 0 && S.channels.length > 0; $("charts").hidden = !on; $("tCharts").setAttribute("aria-pressed", String(!!S.chartsOn)); document.body.classList.toggle("withCharts", on); }
function toggleCharts(v) { S.chartsOn = v === undefined ? !S.chartsOn : v; store.set("charts", S.chartsOn); applyCharts(); }

function seekAbs(ms) { if (!S.obs.length) return; if (S.mode !== "reproduccion") setMode("reproduccion"); if (S.playback) S.playback.seek(ms - S.frameTimes[0]); }
function seekIdx(i) { if (S.playback && i >= 0 && i < S.frames.length) { if (S.mode !== "reproduccion") setMode("reproduccion"); S.playback.seekToIndex(i); } }
function setMode(m) { S.mode = m; if (S.playback && m !== "reproduccion") S.playback.pause(); cam.prevOffset = null; cam.state = null; post({ type: "mode", mode: m }); buildMenus(); }
function setDelay(v) { S.delayS = Math.max(5, Math.min(300, Math.round(Number(v) || 15))); post({ type: "delay", seconds: S.delayS }); }

const tc = $("tCanvas"); let dragging = false;
function tX(ms, w) { const n = S.frameTimes.length; if (n < 2) return 0; return 3 + ((ms - S.frameTimes[0]) / (S.frameTimes[n - 1] - S.frameTimes[0])) * (w - 6); }
function drawTimeline() {
  const dpr = window.devicePixelRatio || 1, w = tc.clientWidth, h = tc.clientHeight; if (!w || !h) return; if (tc.width !== Math.round(w * dpr) || tc.height !== Math.round(h * dpr)) { tc.width = Math.round(w * dpr); tc.height = Math.round(h * dpr); }
  const g = tc.getContext("2d"); g.setTransform(dpr, 0, 0, dpr, 0, 0); g.clearRect(0, 0, w, h); const n = S.frameTimes.length; const mid = h - 10;
  g.fillStyle = "#3a3a3f"; g.fillRect(3, mid - 1, w - 6, 3); if (!n) return;
  g.fillStyle = "rgba(138,138,146,.28)"; for (const gp of S.gaps) g.fillRect(tX(gp.t0, w), mid - 6, Math.max(2, tX(gp.t1, w) - tX(gp.t0, w)), 12);                 // intervalos sin datos
  const bucket = new Map(); for (const t of S.frameTimes) { const x = Math.round(tX(t, w)); bucket.set(x, (bucket.get(x) || 0) + 1); }
  for (const [x, c] of bucket) { g.fillStyle = "rgba(192,132,252," + Math.min(1, 0.45 + c * 0.1) + ")"; g.fillRect(x, mid - 5, 1, 10); }                                      // una marca por observacion (agrupadas por pixel)
  const pf = S.tDisp ? tX(S.tDisp, w) : 3; g.fillStyle = "rgba(212,212,216,.85)"; g.fillRect(3, mid - 1, Math.max(0, pf - 3), 3);
  for (const ev of S.events) { if (ev.type === "gap") continue; const x = tX(ev.t, w); g.fillStyle = ev.level === "calculado" ? "#e5a13a" : "#58d68d"; g.beginPath(); g.moveTo(x, 2); g.lineTo(x + 4, 7); g.lineTo(x, 12); g.lineTo(x - 4, 7); g.closePath(); g.fill(); }
  g.fillStyle = "#fff"; g.beginPath(); g.arc(pf, mid, 5.5, 0, 6.3); g.fill(); g.strokeStyle = "#d4d4d8"; g.lineWidth = 2; g.stroke();
}
function timeFromEvent(e) { const r = tc.getBoundingClientRect(); const n = S.frameTimes.length; if (n < 2) return null; const f = Math.min(1, Math.max(0, (e.clientX - r.left - 3) / Math.max(1, r.width - 6))); return S.frameTimes[0] + f * (S.frameTimes[n - 1] - S.frameTimes[0]); }
tc.addEventListener("pointerdown", (e) => { const t = timeFromEvent(e); if (t == null) return; dragging = true; tc.setPointerCapture(e.pointerId); seekAbs(t); });
tc.addEventListener("pointermove", (e) => { const t = timeFromEvent(e); if (t == null) return; if (dragging) seekAbs(t); const tip = $("tTip"); const r = tc.getBoundingClientRect(); const fi = idxAt(t); tip.textContent = dtLocal(t) + " · observación " + (S.frames[fi].rep + 1) + " de " + S.obs.length; tip.hidden = false; tip.style.left = Math.max(8, Math.min(window.innerWidth - 270, e.clientX - 100)) + "px"; void r; });
tc.addEventListener("pointerup", () => { dragging = false; }); tc.addEventListener("pointerleave", () => { $("tTip").hidden = true; });
function updateTransport() {
  const n = S.frameTimes.length; const pl = S.playback; $("icPlay").hidden = !!(pl && pl.playing); $("icPause").hidden = !(pl && pl.playing);
  $("tNow").textContent = n ? dtLocal(S.tDisp) : "—"; const total = n ? S.frameTimes[n - 1] - S.frameTimes[0] : 0;
  $("tElapsed").textContent = n ? "transcurrido " + durShort(S.tDisp - S.frameTimes[0]) + (S.mode !== "reproduccion" ? " · " + (S.mode === "fluido" ? "en vivo fluido" : "en vivo inmediato") : "") : "";
  $("tTotal").textContent = n ? "duración " + durShort(total) : "";
}
$("tPlay").addEventListener("click", () => { if (!S.playback) return; if (S.mode !== "reproduccion") setMode("reproduccion"); if (S.playback.playing) S.playback.pause(); else S.playback.play(); });
$("tReset").addEventListener("click", () => { if (S.playback) { S.playback.pause(); S.playback.seek(0); } });
$("tPrev").addEventListener("click", () => { if (S.playback) { if (S.mode !== "reproduccion") setMode("reproduccion"); S.playback.previous(); } });
$("tNext").addEventListener("click", () => { if (S.playback) { if (S.mode !== "reproduccion") setMode("reproduccion"); S.playback.next(); } });
$("tCharts").addEventListener("click", () => toggleCharts());
$("chartsClose").addEventListener("click", () => toggleCharts(false));
for (const sp of SPEEDS.concat([128, 256, 512])) { const o = document.createElement("option"); o.value = String(sp); o.textContent = "×" + sp; $("speed").appendChild(o); }
$("speed").addEventListener("change", (e) => { S.userSpeed = Number(e.target.value); if (S.playback) S.playback.setSpeed(S.userSpeed); });
document.addEventListener("keydown", (e) => { if (e.key === "F11") { e.preventDefault(); post({ type: "fullscreen" }); return; } if (/INPUT|SELECT|TEXTAREA/.test((e.target.tagName || ""))) return; if (e.key === " ") { e.preventDefault(); $("tPlay").click(); } else if (e.key === "r" || e.key === "R") rig.reset(); else if (e.key === "ArrowRight") $("tNext").click(); else if (e.key === "ArrowLeft") $("tPrev").click(); });

/** Intervalos sin datos durante la reproduccion: si se omiten, se atraviesan a gran velocidad (el hueco se sigue viendo y la camara no se queda esperando). */
function gapSkip() {
  const pl = S.playback; if (!pl || !pl.playing) return; const fi = idxAt(S.tDisp); const g = S.skipGaps && fi < S.frames.length - 1 ? gapAt(fi) : null;
  const want = g && S.tDisp > S.frames[fi].t ? Math.max(S.userSpeed, Math.ceil((g.t1 - g.t0) / 1500)) : S.userSpeed; if (pl.speed !== want) pl.speed = want;
}

// ------------------------------------------------------------------ paneles, menus y seleccion
function togglePanel(id, key) { const p = $(id); p.classList.toggle("collapsed"); store.set(key, p.classList.contains("collapsed")); }
$("telToggle").addEventListener("click", () => togglePanel("telemetry", "telCollapsed")); $("rxToggle").addEventListener("click", () => togglePanel("receptions", "rxCollapsed"));
$("infoClose").addEventListener("click", () => { $("info").hidden = true; store.set("infoHidden", true); setRailOn(); }); $("infoEv").addEventListener("click", () => { const t = $("infoEvText"); t.hidden = !t.hidden; $("infoEv").setAttribute("aria-expanded", String(!t.hidden)); });
$("infoGo").addEventListener("click", () => { if (S.selIdx >= 0) seekIdx(S.frames.findIndex((f) => f.idx.includes(S.selIdx))); });
$("infoReg").addEventListener("click", () => { const i = subjectIndex(); if (i >= 0) post({ type: "locate-registry", call: S.meta.call, t: S.obs[i].t }); });
if (store.get("telCollapsed", false)) $("telemetry").classList.add("collapsed"); if (store.get("rxCollapsed", false)) $("receptions").classList.add("collapsed"); $("info").hidden = store.get("infoHidden", false);

const menus = { tracks: $("menuTracks"), cam: $("menuCam"), layers: $("menuLayers") }; const railBtn = { tracks: $("bTracks"), cam: $("bCam"), layers: $("bLayers") };
function setRailOn() { for (const k of Object.keys(menus)) railBtn[k].classList.toggle("on", !menus[k].hidden); document.body.classList.toggle("menuOpen", Object.values(menus).some((m) => !m.hidden)); }
function openMenu(k) { const was = !menus[k].hidden; for (const m of Object.values(menus)) m.hidden = true; if (!was) { buildMenus(); menus[k].hidden = false; const b = railBtn[k].getBoundingClientRect(); menus[k].style.left = (b.right + 8) + "px"; menus[k].style.top = b.top + "px"; } setRailOn(); }
$("bTracks").addEventListener("click", () => openMenu("tracks")); $("bCam").addEventListener("click", () => openMenu("cam")); $("bLayers").addEventListener("click", () => openMenu("layers")); $("emptyPick").addEventListener("click", () => openMenu("tracks"));
$("bFit").addEventListener("click", () => setCamera("overview")); $("bPanels").addEventListener("click", () => setPanelsHidden(!document.body.classList.contains("noPanels"))); $("bNorth").addEventListener("click", () => rig.northUp()); $("bCenter").addEventListener("click", centerOnSubject); $("bBack").addEventListener("click", () => post({ type: "back-to-map" })); $("bFull").addEventListener("click", () => post({ type: "fullscreen" }));
document.addEventListener("pointerdown", (e) => { if (!e.target.closest(".menu") && !e.target.closest("#rail")) { for (const m of Object.values(menus)) m.hidden = true; setRailOn(); } });
function toast(t, ms = 3500) { const e = $("toast"); e.textContent = t; e.hidden = false; clearTimeout(toast.h); toast.h = setTimeout(() => { e.hidden = true; }, ms); }
function markCam() { if (!menus.cam.hidden) buildMenus(); }

function buildMenus() {
  // recorridos
  const mt = menus.tracks; mt.textContent = ""; mt.appendChild(el("h4", null, "Estación seleccionada en el mapa"));
  const live = S.tracks.filter((t) => t.kind === "live"); const saved = S.tracks.filter((t) => t.kind === "saved");
  const item = (t) => { const b = el("button", "item" + (t.key === S.activeTrack ? " on" : ""), t.title); const sm = el("small", null, t.sub || ""); b.appendChild(sm); b.addEventListener("click", () => { mt.hidden = true; setRailOn(); post({ type: "open-track", kind: t.kind, id: t.id, call: t.call }); }); return b; };
  if (live.length) live.forEach((t) => mt.appendChild(item(t))); else mt.appendChild(el("div", "note", "Ninguna estación seleccionada con recorrido."));
  mt.appendChild(el("h4", null, "Recorridos guardados (" + saved.length + ")")); if (saved.length) saved.forEach((t) => mt.appendChild(item(t))); else mt.appendChild(el("div", "note", "No hay recorridos guardados."));
  mt.appendChild(el("div", "note", "Un recorrido guardado conserva su conjunto de observaciones: las recepciones posteriores no lo modifican. Ampliarlo es una acción explícita."));
  // camara
  const mc = menus.cam; mc.textContent = ""; mc.appendChild(el("h4", null, "Cámara"));
  for (const [k, t, d] of [["natural", "Seguimiento · tres cuartos", "Perspectiva oblicua natural"], ["rear", "Seguimiento · posterior elevada", "Detrás y por encima, en el sentido de la marcha"], ["side", "Seguimiento · lateral", "De costado y a baja altura"], ["orbit", "Seguimiento · orbital", "Gira lentamente alrededor del objeto"], ["overview", "Vista general", "Encuadra todo el recorrido"], ["top", "Cenital", "Desde arriba, norte arriba"], ["oblique", "Oblicua fija", "Perspectiva inclinada sobre la posición actual"], ["free", "Libre", "Parte de la vista actual y no sigue al objeto"]]) {
    const on = VIEWS[k] ? S.camMode === "follow" && cam.view === k : S.camMode === k; const b = el("button", "item" + (on ? " on" : ""), t); b.appendChild(el("small", null, d)); b.addEventListener("click", () => { setCamera(k); mc.hidden = true; setRailOn(); }); mc.appendChild(b);
  }
  const back = el("button", "item", "Restablecer la perspectiva"); back.appendChild(el("small", null, "Doble clic en el visor o tecla R")); back.addEventListener("click", () => { rig.reset(); mc.hidden = true; setRailOn(); }); mc.appendChild(back);
  mc.appendChild(el("div", "note keys", "En todas las cámaras: arrastrar gira e inclina (hasta mirar desde abajo) · botón derecho o central desplaza · rueda acerca y aleja."));
  mc.appendChild(el("div", "note", "Cambiar de cámara no reinicia el recorrido ni el instante."));
  // capas y ajustes
  const ml = menus.layers; ml.textContent = ""; ml.appendChild(el("h4", null, "Capas"));
  for (const [k, t] of [["obs", "Observaciones (puntos)"], ["path", "Trayecto entre observaciones"], ["links", "Enlaces a receptores"], ["receivers", "Estaciones receptoras"], ["events", "Eventos del recorrido"], ["labels", "Etiquetas"], ["altitude", "Cordón de altura (aéreo)"]]) {
    const l = el("label", "chk"); const c = document.createElement("input"); c.type = "checkbox"; c.checked = !!S.layers[k]; c.addEventListener("change", () => { S.layers[k] = c.checked; store.set("layers", S.layers); applyLayers(); }); l.append(c, document.createTextNode(t)); ml.appendChild(l);
  }
  const check = (text, val, on, note) => { const l = el("label", "chk"); const c = document.createElement("input"); c.type = "checkbox"; c.checked = val; c.addEventListener("change", () => on(c.checked)); l.append(c, document.createTextNode(text)); ml.appendChild(l); if (note) ml.appendChild(el("div", "note", note)); };
  ml.appendChild(el("h4", null, "Movimiento"));
  check("Suavizar el movimiento entre observaciones", S.smooth, (v) => { S.smooth = v; store.set("smooth", v); rebuildPath(); }, "Solo dibujo: pasa exactamente por cada observación. Sin marcar, tramos rectos.");
  ml.appendChild(el("h4", null, "Meteorología"));
  check("Nubosidad regional 3D (en evaluación)", S.meteo.enabled, (v) => { meteoSet("enabled", v); buildMenus(); });
  if (S.meteo.enabled) {
    const st = el("div", "note", meteoStatus(weather.info())); st.id = "meteoStatus"; ml.appendChild(st);
    const choose = (label, opts, val, on) => { const l = el("label", "chk"); l.appendChild(document.createTextNode(label)); const x = document.createElement("select"); for (const [v, t] of opts) { const o = document.createElement("option"); o.value = v; o.textContent = t; x.appendChild(o); } x.value = val; x.addEventListener("change", () => on(x.value)); l.appendChild(x); ml.appendChild(l); };
    choose("Calidad gráfica", [["auto", "Automática"], ["baja", "Baja"], ["media", "Media"], ["alta", "Alta"]], S.meteo.quality, (v) => meteoSet("quality", v));
    choose("Datos guardados (máximo)", [["50", "50 MB"], ["200", "200 MB"], ["500", "500 MB"]], String(S.meteo.limitMb), (v) => meteoSet("limitMb", Number(v)));
    check("Aclarar las nubes delante del objeto", S.meteo.assist, (v) => meteoSet("assist", v));
    const d = document.createElement("details"); d.className = "note"; d.appendChild(el("summary", null, "Fuentes y qué es estimado"));
    for (const t of ["Fuente: NOAA GOES-East, productos de nivel 2 (altura de cima, espesor óptico y fase), de uso libre; un mapa cada 20 minutos.", "Observado por satélite: dónde hay nube y la altura de su cima, que no se modifica. La textura ondula alrededor de ella.", "Terreno rayado: sin información (fuera de la región obtenida o sin medición válida). No es cielo despejado.", "Límites: solo América (satélite GOES-East), datos desde 2018, publicados con unos 15 a 35 minutos de demora.", "Estimado: el espesor y, por lo tanto, la base. El satélite solo ve la capa superior: puede haber nubes debajo que no se dibujan.", "Ilustrativo: forma, textura y sombreado. No es la posición exacta de cada nube.", "No se representan lluvia ni tormentas: no hay una fuente gratuita vigente que permita hacerlo con fundamento."]) d.appendChild(el("div", null, t));
    ml.appendChild(d);
  }
  ml.appendChild(el("h4", null, "Ajustes"));
  const sel = (label, opts, val, on) => { const l = el("label", "chk"); l.appendChild(document.createTextNode(label)); const s = document.createElement("select"); for (const [v, t] of opts) { const o = document.createElement("option"); o.value = v; o.textContent = t; s.appendChild(o); } s.value = val; s.addEventListener("change", () => on(s.value)); l.appendChild(s); ml.appendChild(l); };
  sel("Tipo de móvil", [["auto", "Automático"], ["air", "Aéreo"], ["ground", "Terrestre"], ["marine", "Embarcación"]], S.kindPref, (v) => changeKind(v));
  sel("Representación", [["auto", "Según el símbolo APRS" + (S.meta.symbol ? " («" + S.meta.symbol + "»)" : "")]].concat(Object.entries(TYPES).map(([k, v]) => [k, v.label])), S.modelPref, (v) => setModelPref(v));
  ml.appendChild(el("div", "note credit", "Modelo 3D: " + (TYPES[modelType()] || TYPES.neutral).credit + "."));
  sel("Cartografía", [["sat", "Satélite"], ["satlabels", "Satélite con referencias"], ["osm", "OpenStreetMap"], ["dark", "Mapa oscuro"]], S.baseSel || "sat", (v) => { S.baseSel = v; post({ type: "base", base: v }); activateBase(S.token); });
  sel("Color del trayecto", [["auto", "Según el tipo"], ["alt", "Altitud"], ["spd", "Velocidad"]], S.colorBy, (v) => { S.colorBy = v; store.set("colorBy", v); rebuildGeometry(); });
  sel("Grosor del trayecto", PATH_W, String(S.pathW), (v) => setPathWidth(v));
  sel("Modo", [["reproduccion", "Reproducción"], ["fluido", "En vivo fluido"], ["inmediato", "En vivo inmediato"]], S.mode, (v) => setMode(v));
  const dl = el("label", "chk"); dl.appendChild(document.createTextNode("Retraso en vivo (s)")); const di = document.createElement("input"); di.type = "number"; di.min = "5"; di.max = "300"; di.value = String(S.delayS); di.addEventListener("change", () => { setDelay(di.value); di.value = String(S.delayS); }); dl.appendChild(di); ml.appendChild(dl);
  const gl = el("label", "chk"); const gc = document.createElement("input"); gc.type = "checkbox"; gc.checked = S.skipGaps; gc.addEventListener("change", () => { S.skipGaps = gc.checked; }); gl.append(gc, document.createTextNode("Atravesar rápido los intervalos sin datos")); ml.appendChild(gl);
  ml.appendChild(el("div", "note", S.baseMode === "ion" ? "Relieve y satélite de Cesium Ion." : "Sin relieve: terreno plano; la elevación del terreno no está disponible."));
  ml.appendChild(el("div", "note", S.kindInfo.reason ? "Clasificación automática: " + S.kindInfo.reason + "." : ""));
}
/** Cambia el tipo de movil (automatico/aereo/terrestre/embarcacion): se recalculan las alturas de dibujo, el color, los eventos y la camara. Los datos recibidos no cambian. */
function changeKind(k) {
  S.kindPref = k; applyKind(); rebuildGeometry();
  S.events = eventsNow({ gaps: S.gaps }); rebuildEvents(); refreshCharts(); post({ type: "kind", kind: k }); panelSig = ""; refreshPanels(true); buildMenus();
}
/** El tipo elegido cambia tambien los eventos estimados (solo un globo tiene estallido y paracaidas). */
function setModelPref(v) { S.modelPref = v; ensureModel(); S.events = eventsNow({ gaps: S.gaps }); rebuildEvents(); refreshCharts(); buildMenus(); panelSig = ""; refreshPanels(true); }
function setPanelsHidden(h) { document.body.classList.toggle("noPanels", !!h); $("bPanels").classList.toggle("on", !h); store.set("noPanels", !!h); }
if (store.get("noPanels", false)) document.body.classList.add("noPanels");
function applyLayers() {
  S.lodDirty = true; points.show = true; for (let i = 0; i < points.length; i++) points.get(i).show = !!S.layers.obs;
  eventEntities.forEach((e) => { e.show = !!S.layers.events; }); for (const m of S.rxMarkers.values()) m.entity.show = !!S.layers.receivers;
}

// seleccion de una observacion con clic (los puntos llevan id «o<indice>»)
{
  const h = new Cesium.ScreenSpaceEventHandler(viewer.canvas);
  h.setInputAction((m) => { const p = scene.pick(m.position); if (p && typeof p.id === "string" && p.id[0] === "o" && /^o\d+$/.test(p.id)) { selectObs(Number(p.id.slice(1))); } else if (S.selIdx >= 0 && !p) selectObs(-1); }, Cesium.ScreenSpaceEventType.LEFT_CLICK);
}
function selectObs(i) {
  S.selIdx = i; S.lodDirty = true; if (i >= 0 && points.get(i)) { points.get(i).show = true; points.get(i).pixelSize = 10; } if (i >= 0) $("info").hidden = false; refreshPanels(true);
}

// ------------------------------------------------------------------ bucle y mensajes del anfitrion
// Luz de los modelos: principal desde arriba y a un lado de la camara (modela volumenes), igual de dia y de noche. No altera la imagen satelital (el globo no usa iluminacion).
const keyLight = new Cesium.DirectionalLight({ direction: new Cesium.Cartesian3(1, 0, 0), intensity: 3.4 }); scene.light = keyLight; const lightDir = new Cesium.Cartesian3(), lightSide = new Cesium.Cartesian3();
function lightFrame() { Cesium.Cartesian3.multiplyByScalar(camera.upWC, -0.9, lightDir); Cesium.Cartesian3.multiplyByScalar(camera.rightWC, 0.75, lightSide); Cesium.Cartesian3.add(lightDir, lightSide, lightDir); Cesium.Cartesian3.add(camera.directionWC, lightDir, lightDir); Cesium.Cartesian3.normalize(lightDir, keyLight.direction); }
// ------------------------------------------------------------------ meteorologia regional 3D (weather.js). Apagada por defecto. La aplicacion obtiene los mapas; el visor solo pide instante y posicion.
S.meteo = { enabled: store.get("meteo", false), quality: store.get("meteoQuality", "auto"), assist: store.get("meteoAssist", true), limitMb: store.get("meteoLimit", 200) };
const weather = createWeather(Cesium, scene, (t) => toast(t, 6000), (url) => post({ type: "meteo-bad", url })); let meteoAsked = 0, meteoPending = false, meteoUi = 0, meteoKey = "", meteoError = "";
weather.setQuality(S.meteo.quality); weather.setAssist(S.meteo.assist); weather.setEnabled(S.meteo.enabled);
// si la capa no se puede dibujar en este equipo, se apaga sola y el visor continua
scene.renderError.addEventListener((_s, error) => {
  if (!S.meteo.enabled) return; S.meteo.enabled = false; store.set("meteo", false); weather.fail(); post({ type: "meteo-stop" });
  setTimeout(() => { const panel = document.querySelector(".cesium-widget-errorPanel"); if (panel) panel.remove(); viewer.useDefaultRenderLoop = true; toast("Meteorología desactivada: este equipo no pudo dibujarla", 8000); meteoError = String((error && error.message) || error).slice(0, 200); }, 50);
});
function meteoReset() { weather.forget(); meteoAsked = 0; meteoPending = false; meteoUi = 0; meteoKey = ""; }
function meteoSet(key, value) {
  S.meteo[key] = value; store.set({ enabled: "meteo", quality: "meteoQuality", assist: "meteoAssist", limitMb: "meteoLimit" }[key], value);
  if (key === "enabled") { weather.setEnabled(value); if (!value) post({ type: "meteo-stop" }); } else if (key === "quality") weather.setQuality(value); else if (key === "assist") weather.setAssist(value);
  meteoReset();
}
function meteoText(w) {
  if (!w.enabled) return "";
  if (w.paused) return "Meteorología en pausa por rendimiento (rayado: sin datos); se reintenta sola";
  if (w.visible) return "Nubes: " + w.sat + " " + w.date.slice(8) + "/" + w.date.slice(5, 7) + " " + w.from + (w.to ? "–" + w.to : "") + " UTC · base estimada · rayado: sin datos" + (w.ageMin > 20 ? " · último dato, de hace " + w.ageMin + " min" : "");
  return w.reason ? "Meteorología no disponible: " + w.reason : "Obteniendo datos satelitales…";
}
function meteoStatus(w) {
  if (!w.enabled) return "Desactivada.";
  if (!w.visible) return meteoText(w) || "Sin recorrido.";
  const p = (v) => Math.round(v * 100) + " %", q = w.stats;
  return meteoText(w) + (q ? ". En la región: nube " + p(q.cover) + " (baja " + p(q.low) + ", media " + p(q.mid) + ", alta " + p(q.high) + "); sin altura determinada " + p(q.noHeight) + "; sin información " + p(q.unknown) + "; cima típica " + q.topP50 + " m" : "") + ". El terreno rayado no tiene datos (fuera de la región obtenida o sin medición): no significa cielo despejado.";
}
/** Enlaces vigentes, para repasarlos sobre las nubes. */
const linksOver = () => linkLines.filter((l) => l.show).map((l) => { const c = l.material.uniforms.color; return { a: l.positions[0], b: l.positions[1], rgb: [Math.round(c.red * 255), Math.round(c.green * 255), Math.round(c.blue * 255)], alpha: c.alpha, width: l.width }; });
function meteoFrame() {
  const on = S.meteo.enabled && markerReady && !!S.cur;
  weather.setSubject(on ? markerPos : null); weather.frame(on ? S.tDisp : null, on ? S.cur.lat : 0, on ? S.cur.lon : 0);
  const now = performance.now(), cloudy = on && weather.state.visible;
  trail.over(cloudy, cloudy ? linksOver() : []); if (S.model && S.model.setSolid) S.model.setSolid(cloudy);
  // se pide lo que falta; si cambia el intervalo o la zona mientras se espera, se pide de inmediato (la aplicacion cancela lo que ya no sirve)
  if (on && now - meteoAsked > 1500 && !weather.has(S.tDisp, S.cur.lat, S.cur.lon)) {
    const key = Math.floor(S.tDisp / 1200000) + ":" + Math.round(S.cur.lat / 2) + ":" + Math.round(S.cur.lon / 2);
    if (!meteoPending || key !== meteoKey || now - meteoAsked > 90000) { meteoKey = key; meteoAsked = now; meteoPending = true; post({ type: "meteo-need", t: Math.round(S.tDisp), lat: S.cur.lat, lon: S.cur.lon, limitMb: S.meteo.limitMb }); }
  }
  if (now - meteoUi < 500) return; meteoUi = now;
  const w = weather.info(), c = $("cloudBadge"), text = on ? meteoText(w) : ""; c.hidden = !text; if (c.textContent !== text) c.textContent = text;
  c.title = text ? "Observado por satélite: presencia y altura de la cima. Estimado: espesor y base. Ilustrativo: forma, textura y sombreado. Terreno rayado: sin información (no es cielo despejado)." : "";
  const m = $("meteoStatus"); if (m) m.textContent = meteoStatus(w);
}
scene.preRender.addEventListener(() => { gapSkip(); update(); cameraFrame(); poseModel(); trailFrame(); dropFrame(); linkFrame(); lightFrame(); meteoFrame(); labelsFrame(); });
let lastUi = 0, fpsN = 0, fpsAt = performance.now(); S.fps = 0;
function uiLoop() {
  const now = performance.now(); fpsN++; $("northDial").style.transform = "rotate(" + (-camera.heading) + "rad)"; if (now - fpsAt >= 1000) { S.fps = Math.round((fpsN * 1000) / (now - fpsAt)); fpsN = 0; fpsAt = now; } if (now - lastUi > 100) { lastUi = now; updateTransport(); drawTimeline(); refreshPanels(false); if (S.charts && !$("charts").hidden) S.charts.draw(S.tDisp, S.cur ? S.cur.obs : -1); if (now % 2 < 1) drawSparks(); }
  requestAnimationFrame(uiLoop);
}
requestAnimationFrame(uiLoop);

function init(m) {
  const meta = m.meta || {}; const prevKey = S.activeTrack, hadObs = S.obs.length > 0, sameTrack = !!meta.key && meta.key === prevKey && hadObs;      // el mismo recorrido recargado (se actualiza en vivo): no se pierde el instante, el modo ni la camara
  S.meta = { title: meta.title || m.call || "", call: m.call || "", source: meta.source || "", id: meta.id || 0, segText: meta.segText || "", filterText: meta.filterText || "", note: meta.note || "", symbol: meta.symbol || "" }; if (!sameTrack) S.modelPref = "auto"; S.activeTrack = meta.key || "";
  S.own = m.own && m.own.lat != null ? m.own : (m.own || null); if (Array.isArray(m.tracks)) S.tracks = m.tracks; S.kindPref = m.kind && m.kind !== "auto" ? m.kind : "auto"; S.delayS = m.delayS || S.delayS;
  if (m.imagery) setImagery(m.imagery); else if (!m.token) ensureOsm();
  setObservations(m.samples || []); const wantTerrain = m.terrain !== false, wantBase = m.base || "sat"; if (m.token !== undefined && (m.token !== S.tokenApplied || wantBase !== S.baseApplied || (S.baseMode === "ion" && wantTerrain !== S.terrainApplied))) { S.terrainOn = wantTerrain; S.baseSel = wantBase; S.token = m.token; activateBase(S.token); } else if (terrainProvider) sampleTerrain(0);
  if (!sameTrack) meteoReset();
  const n = S.frameTimes.length;
  if (!sameTrack) {
    const fresh = n > 0 && clock.now() - S.frameTimes[n - 1] < 10 * 60 * 1000; setMode(m.mode || (fresh && S.meta.source === "live" ? "fluido" : "reproduccion"));
    // Un recorrido que se abre para revisarlo aparece COMPLETO, encuadrado entero, en pausa y con perspectiva oblicua (se aprecia la altura); en vivo, el seguimiento de siempre.
    if (S.playback && S.mode === "reproduccion") { S.playback.pause(); S.playback.seek(S.playback.totalDuration); }
    setCamera(m.camera || (n ? (S.mode === "reproduccion" ? "overview" : "follow") : "free"), { instant: true });                       // recorrido nuevo: encuadre limpio (sin el acercamiento u orbita del anterior) 
  } else if (m.mode && m.mode !== S.mode) setMode(m.mode);
  applyLayers(); buildMenus(); S.counts = countsOf(S.raw, S.obs, S.frames, S.invalid, S.pathPoints); refreshPanels(true); post({ type: "loaded", samples: S.obs.length, original: S.raw, instants: S.frames.length });
}
function append(s) {
  const raw = S.obs.slice(); raw.push(s); const was = S.frames.length; const wasLast = S.playback ? S.playback.offset : 0; void wasLast;
  setObservations(raw); S.counts = countsOf(S.raw, S.obs, S.frames, S.invalid, S.pathPoints); if (terrainProvider) sampleTerrain(Math.max(0, was - 1)); refreshPanels(true);
}
if (host) host.addEventListener("message", (e) => { const m = e.data; if (!m) return; if (m.type === "init") init(m); else if (m.type === "append") append(m.sample); else if (m.type === "delay") setDelay(m.seconds); else if (m.type === "mode") setMode(m.mode); else if (m.type === "meteo") { weather.receive(m.results).then(() => { meteoUi = 0; }); } else if (m.type === "meteo-done") { meteoPending = false; } else if (m.type === "shown") { viewer.useDefaultRenderLoop = !!m.on; } else if (m.type === "tracks") { S.tracks = m.tracks || []; buildMenus(); } else if (m.type === "select") { const t = m.t; let i = -1, best = 60001; S.obs.forEach((o, k) => { const d = Math.abs(o.t - t); if (d < best) { best = d; i = k; } }); if (i >= 0) { selectObs(i); seekIdx(S.frames.findIndex((f) => f.idx.includes(i))); } else toast("Esa observación no está en este recorrido."); } });

// ------------------------------------------------------------------ interfaz de verificacion (la usan las autopruebas)
/** Distancia en pantalla entre el final de la trayectoria recorrida y el punto del movil (0 = coinciden). */
function headGap() { if (!S.head || !markerReady) return null; const a = Cesium.SceneTransforms.worldToWindowCoordinates(scene, S.head), b = Cesium.SceneTransforms.worldToWindowCoordinates(scene, markerPos); return a && b ? Math.hypot(a.x - b.x, a.y - b.y) : null; }
window.viewerApi = {
  setPathWidth,
  state() {
    const n = S.frameTimes.length; const i = subjectIndex();
    return JSON.parse(JSON.stringify({
      call: S.meta.call, title: S.meta.title, source: S.meta.source, samples: S.obs.length, counts: S.counts || countsOf(S.raw, S.obs, S.frames, S.invalid, S.pathPoints), mode: S.mode, delayS: S.delayS, kindPref: S.kindPref, resolvedKind: kindNow(), kindReason: S.kindInfo.reason, camMode: S.camMode, follow: following(), pathW: S.pathW, playing: !!(S.playback && S.playback.playing), atEnd: !!(S.playback && S.playback.offset >= S.playback.totalDuration), offsetFrac: S.playback && S.playback.totalDuration ? S.playback.offset / S.playback.totalDuration : null, segTotal: Math.max(0, S.frames.length - 1), segGaps: S.gapFrames ? S.gapFrames.size : 0, segDrawn: S.segDrawn ? S.segDrawn.size : 0, segDash: S.segDash || 0, camEl: S.camGeom ? S.camGeom.elDeg : null, camAz: S.camGeom ? S.camGeom.azFromNorthDeg : null,
      baseMode: S.baseMode, ionError: S.ionError || "", terrainSampled: S.terrainSampled, floorCorrected: S.floorCorrected, badge: $("badge").textContent, tDisp: S.tDisp, firstT: n ? S.frameTimes[0] : null, lastT: n ? S.frameTimes[n - 1] : null,
      cur: S.cur || null, interpolated: S.interpolated, inGap: S.inGap, selIdx: S.selIdx, subject: i, camera: S.camGeom, heading: S.heading, pointCount: points.length, discarded: S.discarded, markerShown: !!S.markerBody.show, followView: cam.view, stage: S.stage, balloon: S.bf, smooth: S.smooth, meteo: weather.info(), cameraInputsCesium: scene.screenSpaceCameraController.enableInputs, headGapPx: headGap(), labels: labels.shown(), bodyRect: S.bodyRect || null, trailLines: trail.count(), screen: (() => { const w = markerReady && Cesium.SceneTransforms.worldToWindowCoordinates(scene, markerPos); return w ? { x: w.x / viewer.canvas.clientWidth, y: w.y / viewer.canvas.clientHeight } : null; })(), model: S.model ? { type: S.model.type, key: S.model.key, scale: S.modelScale, px: S.modelPx, lod: S.lod, ready: !!S.model.ready, failed: !!S.model.failed, shown: !!S.model.prim.show, parts: S.model.info || null } : null, drop: { shown: !!S.dropShown, text: S.dropText },
      renderError: !!document.querySelector(".cesium-widget-errorPanel"), pathPoints: S.pathPoints, gaps: S.gaps.length, gapThresholdMs: S.gapThr, lastMergedWithLanding: !!S.lastMerged, events: S.events.map((e) => ({ id: e.id, t: e.t, level: e.level, label: e.label })),
      channels: S.channels.map((c) => ({ id: c.id, src: c.src, n: c.series.filter((v) => v != null).length })), playback: S.playback ? { offsetMs: S.playback.offset, totalMs: S.playback.totalDuration, playing: S.playback.playing, speed: S.playback.speed } : null,
      links: { active: currentReceivers().map((r) => ({ kind: r.kind, call: r.call, pos: r.lat != null })), shown: linkLines.filter((l) => l.show).length, receiversWithPos: S.rxMarkers.size, receiversTotal: S.rxTotal || 0 },
      ui: { infoVisible: !$("info").hidden, telCollapsed: $("telemetry").classList.contains("collapsed"), rxCollapsed: $("receptions").classList.contains("collapsed"), chartsVisible: !$("charts").hidden, chartActive: S.charts ? S.charts.st.active : [], legendVisible: !$("legend").hidden, emptyVisible: !$("empty").hidden, timeline: $("tNow").textContent, elapsed: $("tElapsed").textContent, total: $("tTotal").textContent, rxTitle: $("rxTitle").textContent, infoTitle: $("infoTitle").textContent, infoText: $("infoTable").innerText, tracksListed: S.tracks.length },
      igate: (() => { const o = S.cur ? S.obs[S.cur.obs] : null; const vis = !!o && !!o.ig && o.igLat != null && !S.inGap && !!S.layers.links; return { visible: vis, stationShown: vis, lineShown: vis, call: o ? o.ig || "" : "", lat: o && o.igLat != null ? o.igLat : null, lon: o && o.igLon != null ? o.igLon : null, distKm: vis ? Cesium.Cartesian3.distance(markerPos, cart(o.igLat, o.igLon, 5)) / 1000 : null }; })(),
      layers: S.layers, errors: pageErrors.slice(0, 5),
      area: (() => { const r = (id) => { const e = $(id); if (!e || e.hidden) return null; const b = e.getBoundingClientRect(); return [Math.round(b.left), Math.round(b.top), Math.round(b.right), Math.round(b.bottom)]; }; const R = { rail: r("rail"), info: r("info"), tel: r("telemetry"), rx: r("receptions"), timeline: r("timeline"), charts: r("charts"), legend: r("legend"), badge: r("badge") }; const W = innerWidth, H = innerHeight; const names = Object.keys(R).filter((k) => R[k]);
        const outside = names.filter((k) => R[k][0] < 0 || R[k][1] < 0 || R[k][2] > W + 1 || R[k][3] > H + 1); const hit = (a, b) => a[0] < b[2] && b[0] < a[2] && a[1] < b[3] && b[1] < a[3]; const overlaps = [];
        for (let i = 0; i < names.length; i++) for (let j = i + 1; j < names.length; j++) if (hit(R[names[i]], R[names[j]])) overlaps.push(names[i] + "×" + names[j]);
        return Object.assign({ win: [W, H], ok: outside.length === 0 && overlaps.length === 0, outside, overlaps }, R); })(),
    }));
  },
  setModel: setModelPref, setSmooth(v) { S.smooth = !!v; rebuildPath(); buildMenus(); }, setMeteo(v) { meteoSet("enabled", !!v); buildMenus(); }, setMeteoQuality(q) { meteoSet("quality", q); }, setMeteoAssist(v) { meteoSet("assist", !!v); }, meteoTestFrame(ms) { weather.state.testFrameMs = ms; }, meteoTestResume() { weather.state.resumeAt = 0; }, meteoFailure: () => meteoError, frames: () => scene.frameState.frameNumber, meteoData(results) { return weather.receive(results); }, orbit(dAzDeg, dElDeg) { rig.rotate(dAzDeg * DEG, dElDeg * DEG); }, zoomBy(f) { rig.zoom(f); }, panBy(dx, dy) { rig.pan(dx, dy); }, resetCamera() { rig.reset(); },
  eventTime(type) { const e = S.events.find((x) => x.type === type); return e ? e.t : null; }, setMode, setDelay, setCamera, init, append, selectObs, seekIdx, errors() { return pageErrors.slice(0, 5); }, setKind(k) { changeKind(k); },
  useSimClock(t) { clock.sim = true; clock.t = t; }, simAdvance(ms) { clock.t += ms; }, simSet(t) { clock.t = t; }, useRealClock() { clock.sim = false; },
  seekAbs, seekFraction(f) { if (S.playback) S.playback.seek(f * S.playback.totalDuration); }, play() { if (S.playback) S.playback.play(); }, pause() { if (S.playback) S.playback.pause(); }, setSpeed(v) { S.userSpeed = v; $("speed").value = String(v); if (S.playback) S.playback.setSpeed(v); },
  toggleCharts, openMenu, closeMenus() { for (const m of Object.values(menus)) m.hidden = true; setRailOn(); }, togglePanel, setLayer(k, v) { S.layers[k] = v; applyLayers(); buildMenus(); },
  tileLoaded() { return scene.globe.tilesLoaded; }, render() { try { scene.render(); } catch (e) { pageErrors.push("render: " + String(e && e.stack || e)); throw e; } },
  perf() { return { fps: S.fps, heapMB: performance.memory ? Math.round(performance.memory.usedJSHeapSize / 1e6) : null, entities: viewer.entities.values.length, primitives: scene.primitives.length, points: points.length, pathVertices: S.pathPoints, observations: S.obs.length }; },
  panels(open) { setPanelsHidden(!open); $("info").hidden = !open; for (const id of ["telemetry", "receptions"]) $(id).classList.toggle("collapsed", !open); if (!open) toggleCharts(false); for (const m of Object.values(menus)) m.hidden = true; setRailOn(); },
  panelText() { return { rx: $("rxBody").innerText, tel: $("telBody").innerText, info: $("infoTable").innerText, legend: $("legend").innerText }; },
};

activateBase(""); setMode("reproduccion"); setCamera("free", { instant: true }); buildMenus(); refreshPanels(true);
post({ type: "ready" });
