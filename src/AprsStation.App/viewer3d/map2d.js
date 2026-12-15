// Mapa principal de APRS Station 2.0 con CesiumJS en modo SCENE2D. Es el MISMO motor cartografico del Visor 3D (mismo Cesium, mismo token y mismas capas), con iconos circulares de pictograma blanco por categoria,
// animaciones RF propias, recorrido, guardados y herramientas. El estado (estaciones, flujos, recorridos, capas) lo envia la aplicacion; la pagina dibuja y devuelve los eventos. No decide nada de la estacion.

import { kindOf, known, categoryOf, colorOf, overlayOf, drawPictogram } from "./pictograms.js";

const Cesium = window.Cesium;
const $ = (id) => document.getElementById(id);
const host = window.chrome && window.chrome.webview;
const post = (m) => { try { if (host) host.postMessage(m); } catch { /* sin anfitrion */ } };
const DEG = Math.PI / 180, MPP0 = 156543.03392;          // metros Web Mercator por pixel a zoom 0 (teselas de 256 px)
const MIN_Z = 3, MAX_Z = 17, LABEL_Z = 9, HOME_Z = 9;
const COL = { rx: "#2ec4b6", tx: "#f08a24", prior: "#344e6b", repeat: "#e84ca6", track: "#c084fc", saved: "#f2c94c", sel: "#e5a13a", own: "#58d68d" };          // los colores de enlaces aprobados (MapView.RxColor, TxColor, PriorColor, TrackColor)
const errors = []; window.addEventListener("error", (e) => errors.push(String(e.message))); window.addEventListener("unhandledrejection", (e) => errors.push("promesa: " + String(e.reason && e.reason.message || e.reason)));

const S = { pts: [], sel: "", note: "", flows: [], halos: [], track: [], period: [], trackLabel: "", segFrom: -1, segTo: -1, saved: [], savedSel: -1, layers: { rx: true, prior: false, tx: true, saved: true }, legend: false, hideButtons: false, home: null, homeLabel: "", dark: false,
  base: "sat", token: "", terrain: false, measure: false, meas: [], fan: "", userMoved: false, fitted: false, imagery: "", baseMode: "basic", tilesError: "" };

// ------------------------------------------------------------------ escena 2D
const viewer = new Cesium.Viewer("map", { baseLayer: false, baseLayerPicker: false, geocoder: false, homeButton: false, sceneModePicker: false, navigationHelpButton: false, animation: false, timeline: false, fullscreenButton: false, infoBox: false, selectionIndicator: false,
  sceneMode: Cesium.SceneMode.SCENE2D, mapProjection: new Cesium.WebMercatorProjection(), requestRenderMode: true, maximumRenderTimeChange: Infinity, targetFrameRate: 60, useBrowserRecommendedResolution: false, msaaSamples: 4 });
const scene = viewer.scene, camera = viewer.camera, canvas = scene.canvas;
// nitidez: se dibuja a la resolucion real de la pantalla (limitada a 2x) y se piden teselas con algo mas de detalle que el valor por defecto
viewer.resolutionScale = Math.min(1, 2 / (window.devicePixelRatio || 1)); scene.globe.maximumScreenSpaceError = 1.5;
scene.screenSpaceCameraController.enableRotate = false; scene.screenSpaceCameraController.enableTilt = false; scene.screenSpaceCameraController.enableLook = false;
scene.backgroundColor = Cesium.Color.fromCssColorString("#161a1f"); scene.globe.baseColor = Cesium.Color.fromCssColorString("#26303a");
const billboards = scene.primitives.add(new Cesium.BillboardCollection({ scene }));          // iconos y pines
const labels = scene.primitives.add(new Cesium.BillboardCollection({ scene }));              // etiquetas (pastillas dibujadas), siempre sobre los iconos
const cart = (lat, lon) => Cesium.Cartesian3.fromDegrees(lon, lat);
let baseLayer = null;
const render = () => { try { scene.requestRender(); } catch { /* sin escena */ } };

// ------------------------------------------------------------------ vista en terminos de Web Mercator de 256 px (la misma que usa la aplicacion: centro, zoom, tamano)
const merc = (lat, lon) => { const p = scene.mapProjection.project(Cesium.Cartographic.fromDegrees(lon, lat)); return p; };
function setView(lat, lon, z) {
  z = Math.max(MIN_Z, Math.min(MAX_Z, z)); const W = canvas.clientWidth, H = canvas.clientHeight; if (W < 10 || H < 10) { S.pending = { lat, lon, z }; return; } S.pending = null; const mpp = MPP0 / Math.pow(2, z); const c = merc(lat, lon);
  camera.frustum.right = (W / 2) * mpp; camera.frustum.left = -camera.frustum.right; camera.frustum.top = (H / 2) * mpp; camera.frustum.bottom = -camera.frustum.top; camera.position = new Cesium.Cartesian3(c.x, c.y, camera.position.z); render();
}
function view() {
  const W = canvas.clientWidth, H = canvas.clientHeight, w = camera.frustum.right - camera.frustum.left; const z = Math.log2(MPP0 * W / Math.max(1e-6, w)); const c = scene.mapProjection.unproject(new Cesium.Cartesian3(camera.position.x, camera.position.y, 0));
  return { lat: c.latitude / DEG, lon: c.longitude / DEG, z, W, H };
}
const toPx = (lat, lon) => { const v = view(), a = merc(lat, lon), c = merc(v.lat, v.lon), mpp = MPP0 / Math.pow(2, v.z); return { x: v.W / 2 + (a.x - c.x) / mpp, y: v.H / 2 - (a.y - c.y) / mpp }; };
const fromPx = (x, y) => { const v = view(), c = merc(v.lat, v.lon), mpp = MPP0 / Math.pow(2, v.z); const g = scene.mapProjection.unproject(new Cesium.Cartesian3(c.x + (x - v.W / 2) * mpp, c.y - (y - v.H / 2) * mpp, 0)); return { lat: g.latitude / DEG, lon: g.longitude / DEG }; };
function reportView() { const v = view(); const tl = fromPx(0, 0), br = fromPx(v.W, v.H); post({ type: "view", lat: v.lat, lon: v.lon, z: v.z, w: v.W, h: v.H, north: tl.lat, west: tl.lon, south: br.lat, east: br.lon }); }
let reportTimer = 0; const reportSoon = () => { clearTimeout(reportTimer); reportTimer = setTimeout(reportView, 120); };
function fitPoints(list) {
  if (!list.length) return false; const v = view(); if (v.W < 10 || v.H < 10) { S.pendingFit = list; return true; } let a = 90, b = -90, c = 180, d = -180; for (const p of list) { a = Math.min(a, p.lat); b = Math.max(b, p.lat); c = Math.min(c, p.lon); d = Math.max(d, p.lon); }
  const m1 = merc(a, c), m2 = merc(b, d), cx = (m1.x + m2.x) / 2, cy = (m1.y + m2.y) / 2, g = scene.mapProjection.unproject(new Cesium.Cartesian3(cx, cy, 0)); let z = MAX_Z - 1;
  for (; z > MIN_Z; z--) { const mpp = MPP0 / Math.pow(2, z); if ((m2.x - m1.x) / mpp <= v.W * 0.8 && (m2.y - m1.y) / mpp <= v.H * 0.8) break; } setView(g.latitude / DEG, g.longitude / DEG, z); return true;
}

// ------------------------------------------------------------------ cartografia (la misma configuracion del Visor 3D): satelite, con referencias, OpenStreetMap y oscuro
const BASE_TEXT = { sat: "Satélite", satlabels: "Satélite con referencias", osm: "OpenStreetMap", dark: "Mapa oscuro" };
/** Atribucion de OpenStreetMap con enlace a la informacion de licencia. La visible es el elemento #attr (sin interaccion); la de Cesium queda en su lista de creditos con el mismo texto. */
const OSM_URL = "https://www.openstreetmap.org/copyright";
function osmCredit() { return new Cesium.Credit('<a href="' + OSM_URL + '" target="_blank" rel="noopener">© OpenStreetMap contributors</a>', false); }
function setOsm(dark) {
  if (baseLayer) viewer.imageryLayers.remove(baseLayer, true);
  baseLayer = viewer.imageryLayers.addImageryProvider(S.imagery ? new Cesium.UrlTemplateImageryProvider({ url: S.imagery, maximumLevel: 17, credit: osmCredit() }) : new Cesium.OpenStreetMapImageryProvider({ url: "https://tile.openstreetmap.org/", credit: osmCredit() }), 0);
  if (dark || S.dark) { baseLayer.brightness = 0.55; baseLayer.contrast = 1.15; baseLayer.saturation = 0.25; baseLayer.gamma = 1.1; }
}
async function activateBase() {
  const sel = S.base || "sat"; S.baseApplied = sel + "|" + S.token + "|" + S.dark; const useIon = !!S.token && (sel === "sat" || sel === "satlabels");
  if (!useIon) { S.baseMode = "osm"; setOsm(sel === "dark"); render(); status(); return; }
  try {
    Cesium.Ion.defaultAccessToken = S.token; const imagery = await Cesium.createWorldImageryAsync({ style: sel === "satlabels" ? Cesium.IonWorldImageryStyle.AERIAL_WITH_LABELS : Cesium.IonWorldImageryStyle.AERIAL });
    viewer.imageryLayers.addImageryProvider(imagery, 0); if (baseLayer) viewer.imageryLayers.remove(baseLayer, true); baseLayer = viewer.imageryLayers.get(0); S.styleApplied = sel; S.baseMode = "ion"; S.tilesError = "";
  } catch (e) { S.ionError = String((e && e.message) || e).split(S.token).join("***").slice(0, 160); S.baseMode = "osm"; S.tilesError = "Cesium Ion no disponible: se usa OpenStreetMap"; setOsm(false); }
  render(); status();
}

// ------------------------------------------------------------------ iconos circulares: circulo de color por categoria + pictograma blanco, con un filete claro fino; etiquetas en pastilla
const sheets = [0, 1, 2].map((i) => { const im = new Image(); im.onload = () => { iconCache.clear(); if (S.pts.length) redraw(); }; im.src = "symbols/aprs-symbols-64-" + i + ".png"; return im; });      // dibujos APRS originales
const iconCache = new Map();
const DPR = Math.min(2, window.devicePixelRatio || 1), ICON_BOX = 34;          // 1 pixel del lienzo = 1 pixel de pantalla: el suavizado lo hace el lienzo, sin reescalados de la GPU
const hiCanvas = (w, h) => { const cv = document.createElement("canvas"); cv.width = Math.round(w * DPR); cv.height = Math.round(h * DPR); const g = cv.getContext("2d"); g.scale(cv.width / w, cv.height / h); g.imageSmoothingQuality = "high"; return { cv, g }; };
const circle = (g, x, y, r) => { g.beginPath(); g.arc(x, y, r, 0, 2 * Math.PI); };
function iconImage(sym, o) {        // o: {sel, emph, own, count} -> {key, canvas, w, h, r}
  const original = !o.own && sym && sym.length >= 2 && !known(sym) && !!cell(sym[1]);
  const kind = original ? "aprs:" + sym : o.own && kindOf(sym) === "radio" ? "house" : kindOf(sym), over = original ? "" : overlayOf(sym);
  const key = ["i", kind, over, o.sel ? 1 : 0, o.emph ? 1 : 0, o.own ? 1 : 0, o.count > 1 ? Math.min(o.count, 100) : 0, DPR].join("|"); let c = iconCache.get(key); if (c) return c;
  const D = ICON_BOX, m = D / 2, r = o.sel ? 12.5 : o.own ? 11.5 : 10.5, color = original ? "#eef0f3" : o.own ? colorOf("house") : colorOf(kind), { cv, g } = hiCanvas(D, D);
  g.save(); g.shadowColor = "rgba(0,0,0,.38)"; g.shadowBlur = 3 * DPR; g.shadowOffsetY = 1 * DPR; g.fillStyle = color; circle(g, m, m, r); g.fill(); g.restore();
  g.lineWidth = 1.1; g.strokeStyle = original ? "rgba(70,78,90,.75)" : "rgba(255,255,255,.92)"; circle(g, m, m, r - 0.55); g.stroke();
  const ring = o.sel ? "#ffffff" : o.emph ? COL.tx : o.own ? COL.own : "";
  if (ring) { g.save(); g.shadowColor = "rgba(0,0,0,.4)"; g.shadowBlur = 2 * DPR; g.lineWidth = 1.5; g.strokeStyle = ring; circle(g, m, m, r + 2.6); g.stroke(); g.restore(); }
  if (original) drawOriginal(g, sym, m - r * 0.76, m - r * 0.76, r * 1.52);
  else { const side = r * 1.42; drawPictogram(g, kind, m - side / 2, m - side / 2, side, color); }
  const badge = (text, cx, cy) => { g.font = "700 8.5px 'Segoe UI', system-ui, sans-serif"; const w = Math.max(11, Math.ceil(g.measureText(text).width) + 6); g.fillStyle = "rgba(19,22,27,.94)"; g.beginPath(); g.roundRect(cx - w / 2, cy - 5.5, w, 11, 5.5); g.fill(); g.fillStyle = "#fff"; g.textAlign = "center"; g.textBaseline = "middle"; g.fillText(text, cx, cy + 0.5); };
  if (over) badge(over, m + r * 0.8, m + r * 0.72);
  if (o.count > 1) badge(o.count > 99 ? "99+" : String(o.count), m + r * 0.86, m - r * 0.82);
  c = { key, canvas: cv, w: D, h: D, r: ring ? r + 3.4 : r }; if (!original || sheets.every((x) => x.complete)) iconCache.set(key, c); return c;
}
function labelImage(text, strong, own) {
  const key = ["l", strong ? 1 : 0, own ? 1 : 0, text, DPR].join("|"); let c = iconCache.get(key); if (c) return c;
  const font = (strong ? "700 " : "600 ") + "10.5px 'Segoe UI', system-ui, sans-serif", probe = document.createElement("canvas").getContext("2d"); probe.font = font; const w = Math.ceil(probe.measureText(text).width) + 12, h = 16, { cv, g } = hiCanvas(w, h);
  g.fillStyle = "rgba(18,21,26,.82)"; g.beginPath(); g.roundRect(0, 0, w, h, 4); g.fill();
  if (own || strong) { g.lineWidth = 1; g.strokeStyle = own ? "rgba(88,214,141,.75)" : "rgba(255,255,255,.55)"; g.beginPath(); g.roundRect(0.5, 0.5, w - 1, h - 1, 3.5); g.stroke(); }
  g.font = font; g.fillStyle = own ? "#c9f5da" : "#f4f6f8"; g.textBaseline = "middle"; g.fillText(text, 6, h / 2 + 0.5);
  c = { key, canvas: cv, w, h }; iconCache.set(key, c); return c;
}
const cell = (c) => { const i = c.charCodeAt(0) - 33; return i < 0 || i > 93 ? null : { x: (i % 16) * 64, y: Math.floor(i / 16) * 64 }; };
function drawOriginal(g, sym, x, y, side) {
  const sh = sym && sym.length >= 2 ? sheets[sym[0] === "/" ? 0 : 1] : null, ce = sym && sym.length >= 2 ? cell(sym[1]) : null;
  if (sh && sh.complete && ce) { g.drawImage(sh, ce.x, ce.y, 64, 64, x, y, side, side); if (sym[0] !== "/" && /[0-9A-Z]/.test(sym[0]) && sheets[2].complete) { const oc = cell(sym[0]); if (oc) g.drawImage(sheets[2], oc.x, oc.y, 64, 64, x, y, side, side); } }
}
function originalSymbolCanvas(sym) { const cv = document.createElement("canvas"); cv.width = cv.height = 28; drawOriginal(cv.getContext("2d"), sym, 0, 0, 28); return cv; }       // el simbolo APRS original (a color) para la consulta
function pinImage(sel) { const k = "pin|" + (sel ? 1 : 0) + "|" + DPR; let c = iconCache.get(k); if (c) return c; const { cv, g } = hiCanvas(20, 28); g.fillStyle = sel ? COL.sel : COL.saved; g.strokeStyle = "#1c1c1e"; g.lineWidth = 1.3; g.beginPath(); g.moveTo(10, 27); g.bezierCurveTo(2, 18, 1.4, 12.6, 1.4, 9.6); g.arc(10, 9.6, 8.6, Math.PI, 0); g.bezierCurveTo(18.6, 12.6, 18, 18, 10, 27); g.closePath(); g.fill(); g.stroke(); g.fillStyle = "#1c1c1e"; g.beginPath(); g.arc(10, 9.6, 3, 0, 7); g.fill(); c = { key: k, canvas: cv, w: 20, h: 28 }; iconCache.set(k, c); return c; }

// ------------------------------------------------------------------ marcadores PERSISTENTES: cada estacion (o pila) conserva sus primitivas; una actualizacion solo cambia lo que cambio. La coleccion nunca se vacia.
const marks = new Map();                    // clave estable -> { icon, label }
const stats = { created: 0, removed: 0, swaps: 0, redraws: 0 };
const pending = [];                         // imagenes que Cesium todavia esta cargando; la anterior sigue visible hasta que la nueva esta lista
let pumping = false;
function pump() { if (pumping) return; pumping = true; const step = () => { render(); if (pending.length) setTimeout(step, 40); else pumping = false; }; setTimeout(step, 0); }
function newBill(coll, s) { const b = coll.add({ position: cart(s.lat, s.lon), width: s.img.w, height: s.img.h, horizontalOrigin: s.h, verticalOrigin: s.v, pixelOffset: new Cesium.Cartesian2(s.dx, s.dy), disableDepthTestDistance: Number.POSITIVE_INFINITY, id: s.id }); b.setImage(s.img.key, s.img.canvas); return b; }
const rec = (b, s) => ({ b, imgKey: s.img.key, lat: s.lat, lon: s.lon, dx: s.dx, dy: s.dy, w: s.img.w, h: s.img.h, r: s.img.r || 0, left: s.h === Cesium.HorizontalOrigin.LEFT, bottom: s.v === Cesium.VerticalOrigin.BOTTOM });
function upsert(coll, cur, s) {
  if (!cur) { const b = newBill(coll, s); stats.created++; pending.push({ b, old: null, coll }); pump(); return rec(b, s); }
  if (cur.imgKey !== s.img.key) { const b = newBill(coll, s); stats.swaps++; pending.push({ b, old: cur.b, coll }); pump(); return rec(b, s); }
  if (cur.lat !== s.lat || cur.lon !== s.lon) { cur.b.position = cart(s.lat, s.lon); cur.lat = s.lat; cur.lon = s.lon; }
  if (cur.dx !== s.dx || cur.dy !== s.dy) { cur.b.pixelOffset = new Cesium.Cartesian2(s.dx, s.dy); cur.dx = s.dx; cur.dy = s.dy; }
  cur.b.id = s.id; return cur;
}
function dropBill(coll, cur) { if (!cur) return; for (let i = pending.length - 1; i >= 0; i--) if (pending[i].b === cur.b) { if (pending[i].old) coll.remove(pending[i].old); pending.splice(i, 1); } coll.remove(cur.b); }
scene.postRender.addEventListener(() => {
  for (let i = pending.length - 1; i >= 0; i--) { const p = pending[i]; if (p.b.ready === false) continue; pending.splice(i, 1); if (p.old) setTimeout(() => { p.coll.remove(p.old); render(); }, 0); }
});
function sync(want) {
  for (const [k, m] of marks) if (!want.has(k)) { dropBill(billboards, m.icon); dropBill(labels, m.label); marks.delete(k); stats.removed++; }
  for (const [k, w] of want) { let m = marks.get(k); if (!m) { m = { icon: null, label: null }; marks.set(k, m); } m.icon = upsert(billboards, m.icon, w.icon); if (w.label) m.label = upsert(labels, m.label, w.label); else if (m.label) { dropBill(labels, m.label); m.label = null; } }
}

// ------------------------------------------------------------------ agrupacion por escala (pilas de estaciones que se pisan) y dibujo de marcadores
let groups = [];
const byCall = (a, b) => (a.call < b.call ? -1 : a.call > b.call ? 1 : 0);
function group() {
  const v = view(), d = 22, cells = new Map(), res = [];        // d px: dos iconos a menos de esta distancia se apilan
  for (const p of [...S.pts].sort(byCall)) {       // orden estable: el resultado no depende del orden de llegada de los paquetes
    if (p.own) continue; const q = toPx(p.lat, p.lon); if (q.x < -60 || q.y < -60 || q.x > v.W + 60 || q.y > v.H + 60) continue;
    const cx = Math.floor(q.x / d), cy = Math.floor(q.y / d); let hit = null;
    for (let a = cx - 1; a <= cx + 1 && !hit; a++) for (let b = cy - 1; b <= cy + 1 && !hit; b++) { const l = cells.get(a + "," + b); if (l) for (const g of l) if ((g.x - q.x) ** 2 + (g.y - q.y) ** 2 <= d * d) { hit = g; break; } }
    if (!hit) { hit = { x: q.x, y: q.y, m: [] }; res.push(hit); const k = cx + "," + cy; if (!cells.has(k)) cells.set(k, []); cells.get(k).push(hit); }
    hit.m.push(p);
  }
  return res;
}
const fanKey = (g) => g.m[0].call + "|" + g.m.length;
const CENTER = Cesium.HorizontalOrigin.CENTER, MIDDLE = Cesium.VerticalOrigin.CENTER, LEFT = Cesium.HorizontalOrigin.LEFT, BOTTOM = Cesium.VerticalOrigin.BOTTOM;
const placedAt = new Map();                // indicativo -> lado en que quedo su etiqueta (se conserva mientras no estorbe: las etiquetas no saltan)
function placeLabel(call, img, q, r, boxes, must) {
  const gap = r + 4, sides = { right: [gap, 0], left: [-gap - img.w, 0], below: [-img.w / 2, r + 10], above: [-img.w / 2, -r - 10] };
  const order = ["right", "left", "below", "above"], prev = placedAt.get(call); if (prev) { order.splice(order.indexOf(prev), 1); order.unshift(prev); }
  const hits = (bx) => boxes.some((o) => o.call !== call && bx.x < o.x + o.w && bx.x + bx.w > o.x && bx.y < o.y + o.h && bx.y + bx.h > o.y);
  for (const side of order) { const [dx, dy] = sides[side], bx = { x: q.x + dx, y: q.y + dy - img.h / 2, w: img.w, h: img.h, call: "" }; if (!hits(bx)) { boxes.push(bx); placedAt.set(call, side); return { dx: Math.round(dx), dy: Math.round(dy) }; } }
  if (!must) return null; placedAt.set(call, "right"); boxes.push({ x: q.x + gap, y: q.y - img.h / 2, w: img.w, h: img.h, call: "" }); return { dx: Math.round(gap), dy: 0 };
}
function redraw() {
  stats.redraws++; const v = view(), want = new Map(), boxes = [], labelQueue = []; groups = group();
  const iconSpec = (p, img, id) => ({ img, lat: p.lat, lon: p.lon, h: CENTER, v: MIDDLE, dx: 0, dy: 0, id });
  const claim = (q, r, call) => boxes.push({ x: q.x - r, y: q.y - r, w: 2 * r, h: 2 * r, call });
  if (S.layers.saved) for (const pn of S.saved) want.set("s:" + pn.id, { icon: { img: pinImage(pn.id === S.savedSel), lat: pn.lat, lon: pn.lon, h: CENTER, v: BOTTOM, dx: 0, dy: 0, id: { kind: "saved", id: pn.id } } });
  for (const p of S.pts) if (p.own) { const img = iconImage(p.symbol, { own: true, sel: p.call === S.sel }), id = { kind: "grp", key: "own", calls: [p.call] }, q = toPx(p.lat, p.lon); claim(q, img.r, ""); const e = { icon: iconSpec(p, img, id), label: null }; want.set("own:" + p.call, e); labelQueue.push({ rank: 0, p, q, r: img.r, e, id, text: "Mi estación · " + p.call, strong: true, own: true }); }
  for (const g of groups) {
    if (g.m.length > 1 && fanKey(g) === S.fan) continue;
    const top = g.m.find((m) => m.call === S.sel) || g.m[0], isSel = g.m.some((m) => m.call === S.sel), img = iconImage(top.symbol, { sel: isSel, emph: g.m.length === 1 && top.emph, count: g.m.length }), id = { kind: "grp", key: fanKey(g), calls: g.m.map((m) => m.call) };
    const q = { x: g.x, y: g.y }; claim(toPx(top.lat, top.lon), img.r, "");
    const e = { icon: iconSpec(top, img, id), label: null }; want.set("g:" + g.m[0].call, e);
    if (g.m.length === 1 && (v.z >= LABEL_Z || top.emph || isSel)) labelQueue.push({ rank: isSel ? 1 : top.emph ? 2 : 3, p: top, q: toPx(top.lat, top.lon), r: img.r, e, id, text: top.call, strong: isSel, own: false });
  }
  labelQueue.sort((a, b) => a.rank - b.rank || byCall(a.p, b.p));
  for (const l of labelQueue) { const img = labelImage(l.text, l.strong, l.own), at = placeLabel(l.p.call, img, l.q, l.r, boxes, l.rank <= 2); if (at) l.e.label = { img, lat: l.p.lat, lon: l.p.lon, h: LEFT, v: MIDDLE, dx: at.dx, dy: at.dy, id: l.id }; }
  sync(want); drawFan(); render(); drawFx();
}
let fanSig = "";
function drawFan() {
  const f = $("fan"); const g = groups.find((x) => x.m.length > 1 && fanKey(x) === S.fan); if (!g) { f.hidden = true; fanSig = ""; return; }
  const v = view(), sig = S.fan + "|" + S.sel + "|" + g.m.map((m) => m.call + m.symbol).join(",");
  if (sig !== fanSig) { fanSig = sig; f.textContent = ""; for (const m of g.m) { const r = document.createElement("div"); r.className = "frow" + (m.call === S.sel ? " sel" : ""); const i = document.createElement("canvas"); i.width = i.height = 48; i.getContext("2d").drawImage(iconImage(m.symbol, {}).canvas, 0, 0, 48, 48); r.append(i, document.createTextNode(m.call)); r.addEventListener("click", () => post({ type: "point", call: m.call })); f.appendChild(r); } }
  f.hidden = false; f.style.left = Math.min(v.W - 170, g.x + 20) + "px"; f.style.top = Math.max(8, Math.min(v.H - 40 - 28 * g.m.length, g.y - 12)) + "px";
}

// ------------------------------------------------------------------ recorrido, enlaces RF y halos. Es el dibujo APROBADO del mapa anterior (MapView.DrawTrack/DrawFlow/DrawHalos) sobre una capa 2D propia:
// curva suave hacia un lado, avance animado una sola vez con cabeza luminosa, despues linea fina con punta que marca el sentido; saltos previos discontinuos; TX = tres anillos de unos 3 s.
// La capa va bajo los marcadores (se recortan sus siluetas) y se redibuja con cada cuadro del mapa, asi los extremos quedan anclados al mover o hacer zoom. La curva es una representacion, no una trayectoria medida.
const fx = $("fx"), fg = fx.getContext("2d");
const RX_S = 1.6, TX_S = 2.2, HALO_S = 3.0, HALO_R = 110;
const rgba = (hex, a) => "rgba(" + parseInt(hex.slice(1, 3), 16) + "," + parseInt(hex.slice(3, 5), 16) + "," + parseInt(hex.slice(5, 7), 16) + "," + a + ")";
const anims = new Map();                    // enlace -> instante local en que empezo su animacion (una sola vez por paquete recibido)
const flowKey = (f) => [f.call, f.repeat ? 2 : f.tx ? 1 : 0, f.prior ? 1 : 0, f.cover ? (f.digi ? 2 : 1) : 0, f.later ? (f.igate ? 2 : 1) : 0, JSON.stringify(f.legs)].join("|");
let drawn = [], haloDrawn = 0, trackDrawn = 0, periodDrawn = [];
const flowShown = (f) => f.cover || !(((f.tx || f.repeat) && !S.layers.tx) || (!f.tx && !f.repeat && !f.prior && !S.layers.rx) || (f.prior && !(S.layers.rx && S.layers.prior)));
function setFlows(list) {
  const now = Date.now(), keep = new Set(); S.flows = list;
  for (const f of list) { const k = flowKey(f); keep.add(k); const cur = anims.get(k); if (f.animate && (!cur || cur.start !== f.start) && now - f.start < 6000) anims.set(k, { start: f.start, at: now }); }
  for (const k of anims.keys()) if (!keep.has(k)) anims.delete(k);
}
const bez = (c, t) => { const u = 1 - t; return { x: u * u * c.a.x + 2 * u * t * c.c.x + t * t * c.b.x, y: u * u * c.a.y + 2 * u * t * c.c.y + t * t * c.b.y }; };
const stroke = (pts, color, width, dash, cap) => { fg.strokeStyle = color; fg.lineWidth = width; fg.lineCap = cap || "round"; fg.lineJoin = "round"; fg.setLineDash(dash || []); fg.beginPath(); pts.forEach((q, i) => (i ? fg.lineTo(q.x, q.y) : fg.moveTo(q.x, q.y))); fg.stroke(); fg.setLineDash([]); };
const disc = (q, r, color) => { fg.fillStyle = color; circle(fg, q.x, q.y, r); fg.fill(); };
function paintFlow(f, P, now) {
  const col = f.repeat ? COL.repeat : f.tx ? COL.tx : f.prior ? COL.prior : COL.rx, an = anims.get(flowKey(f)), dur = f.tx || f.repeat ? TX_S : RX_S, age = an ? (now - an.at) / 1000 : Infinity, anim = age >= 0 && age < dur;
  const curves = [];
  for (const leg of f.legs) for (let i = 0; i + 1 < leg.length; i++) {
    const a = P(leg[i][0], leg[i][1]), b = P(leg[i + 1][0], leg[i + 1][1]), dx = b.x - a.x, dy = b.y - a.y, len = Math.hypot(dx, dy); if (len < 6) continue; const k = (f.repeat ? 0.4 : 0.2) * len;
    curves.push({ a, b, c: { x: (a.x + b.x) / 2 - (dy / len) * k, y: (a.y + b.y) / 2 + (dx / len) * k }, len });
  }
  if (!curves.length) return false;
  const total = curves.reduce((t, c) => t + c.len, 0), shown = anim ? total * (1 - Math.pow(1 - age / dur, 2)) : total; let done = 0, head = curves[0].a;
  for (const c of curves) {
    if (done >= shown) break; const frac = Math.min(1, (shown - done) / c.len); done += c.len; const n = Math.max(16, Math.min(96, Math.round(c.len / 6))), pts = [];
    for (let i = 0; i <= n; i++) pts.push(bez(c, (frac * i) / n)); head = pts[pts.length - 1];
    const w = anim ? 2.6 : f.prior ? 1.8 : 1.9, alpha = anim ? 0.92 : f.prior ? 0.9 : f.tx || f.repeat ? 0.9 : 0.82, dash = f.later && f.igate ? [12, 5, 2.5, 5] : f.prior || f.later || (f.cover && f.digi) ? [12, 7] : null;
    if (anim) stroke(pts, rgba(col, 0.28), 7);
    else stroke(pts, f.prior ? "rgba(225,236,250,.55)" : "rgba(0,0,0,.30)", f.prior ? w + 1.8 : w + 1.6, dash, dash ? "butt" : "round");      // filete de contraste: legible sobre satelite, ciudad y mar
    stroke(pts, rgba(col, alpha), w, dash, dash ? "butt" : "round");
    if (frac >= 1 && !anim) {          // punta discreta en cada tramo: sentido del recorrido
      const q = bez(c, 0.62), q2 = bez(c, 0.66), ang = Math.atan2(q2.y - q.y, q2.x - q.x), s = 5.5;
      fg.fillStyle = rgba(col, 0.95); fg.strokeStyle = f.prior ? "rgba(225,236,250,.6)" : "rgba(0,0,0,.35)"; fg.lineWidth = 0.8; fg.beginPath(); [0, 2.5, -2.5].forEach((o, i) => { const x = q.x + Math.cos(ang + o) * s, y = q.y + Math.sin(ang + o) * s; if (i) fg.lineTo(x, y); else fg.moveTo(x, y); }); fg.closePath(); fg.fill(); fg.stroke();
    }
  }
  if (anim) disc(head, 4, "#fff");
  const first = curves[0], mid = bez(first, 0.5), sag = Math.hypot(mid.x - (first.a.x + first.b.x) / 2, mid.y - (first.a.y + first.b.y) / 2);
  drawn.push({ call: f.call, style: f.later && f.igate ? "rayapunto" : f.prior || f.later || (f.cover && f.digi) ? "discontinuo" : "continuo", segs: curves.map((c) => [c.a.x, c.a.y, c.b.x, c.b.y]), later: !!f.later, igate: !!f.igate, tx: !!f.tx, repeat: !!f.repeat, color: col, prior: !!f.prior, partial: !!f.partial, anim, progress: anim ? shown / total : 1, sag, len: first.len, from: [first.a.x, first.a.y], to: [curves[curves.length - 1].b.x, curves[curves.length - 1].b.y], head: [head.x, head.y] });
  return anim;
}
function paintHalos(P, now) {
  haloDrawn = 0; let any = false; if (!S.layers.tx) return false;
  for (const h of S.halos) {
    const age = (now - (h.at || h.t)) / 1000; if (age < 0 || age >= HALO_S) continue; any = true; const q = P(h.lat, h.lon);
    for (let k = 0; k < 3; k++) { const ph = (age - k * 0.55) / (HALO_S - 1.1); if (ph <= 0 || ph >= 1) continue; const r = ph * HALO_R + 10; haloDrawn++; const hc = h.repeat ? COL.repeat : COL.tx; disc(q, r, rgba(hc, (34 / 255) * (1 - ph))); fg.strokeStyle = rgba(hc, (210 / 255) * (1 - ph)); fg.lineWidth = 2.6; circle(fg, q.x, q.y, r); fg.stroke(); }
  }
  return any;
}
function addHalos(list) { const now = Date.now(); for (const h of list) { if (!S.halos.some((x) => x.t === h.t && x.lat === h.lat && x.lon === h.lon)) S.halos.push({ lat: h.lat, lon: h.lon, t: h.t, repeat: !!h.repeat, at: now - h.t < 1500 && now >= h.t ? now : h.t }); } S.halos = S.halos.filter((h) => now - h.at < 10000); }
// recorrido de la estacion seleccionada: trazo violeta con un punto por posicion; el tramo elegido se destaca sobre el resto atenuado
function paintTrack(P, W, H) {
  trackDrawn = 0; if (!S.track.length) return; const pts = S.track.map((t) => P(t[0], t[1])), partial = S.segFrom >= 0, a = partial ? S.segFrom : 0, b = partial ? S.segTo : pts.length - 1;
  if (partial && pts.length > 1) stroke(pts, rgba(COL.track, 0.55), 1.4, [2, 3]);
  const seg = pts.slice(a, b + 1); if (!seg.length) return; if (seg.length > 1) { stroke(seg, "rgba(0,0,0,.28)", 4); stroke(seg, rgba(COL.track, 0.92), 2.4); }
  let last = null; for (const q of seg) { if (q.x < -20 || q.y < -20 || q.x > W + 20 || q.y > H + 20) continue; if (last && Math.hypot(q.x - last.x, q.y - last.y) < 9) continue; last = q; trackDrawn++; disc(q, 2.8, COL.track); fg.strokeStyle = "#202020"; fg.lineWidth = 1; fg.stroke(); }
  const ring = (q, r, w) => { disc(q, r, partial && q === seg[0] ? "#58d68d" : COL.track); fg.strokeStyle = "#fff"; fg.lineWidth = w; fg.stroke(); };
  if (partial) ring(seg[0], 5, 1.5); ring(seg[seg.length - 1], 6, 1.8);
}
// recorridos del periodo (todas las estaciones que se desplazaron): rectas entre posiciones RECIBIDAS, con un punto por posicion. No son enlaces RF (curvos y con punta) y un hueco del historial queda sin linea.
function paintPeriod(P, W, H) {
  periodDrawn = []; const own = S.track.length > 1 ? S.sel : null;
  for (const l of S.period) {
    if (own && l.call === own) continue;          // la seleccionada ya muestra su recorrido completo, destacado
    let dots = 0; const segs = l.segs.map((s) => s.map((t) => P(t[0], t[1])));
    for (const s of segs) {
      stroke(s, "rgba(0,0,0,.35)", 3.6); stroke(s, rgba(COL.track, 0.9), 2);
      let last = null; s.forEach((q, i) => { if (q.x < -20 || q.y < -20 || q.x > W + 20 || q.y > H + 20) return; const end = i === 0 || i === s.length - 1; if (!end && last && Math.hypot(q.x - last.x, q.y - last.y) < 9) return; last = q; dots++; disc(q, end ? 2.9 : 2.2, COL.track); fg.strokeStyle = "#202020"; fg.lineWidth = 0.9; fg.stroke(); });
    }
    periodDrawn.push({ call: l.call, segs: segs.map((s) => s.length), dots });
  }
}
// las siluetas de iconos, pines y etiquetas se recortan de la capa: los enlaces pasan por debajo de los marcadores
function punch(P, W, H) {
  const near = (q) => q.x > -140 && q.y > -40 && q.x < W + 140 && q.y < H + 40; fg.save(); fg.globalCompositeOperation = "destination-out"; fg.fillStyle = "#000";
  for (const m of marks.values()) {
    if (m.icon) { const q = P(m.icon.lat, m.icon.lon); if (!near(q)) continue; if (m.icon.bottom) { circle(fg, q.x, q.y - m.icon.h * 0.65, 8.5); fg.fill(); } else { circle(fg, q.x, q.y, m.icon.r); fg.fill(); } }
    if (m.label) { const q = P(m.label.lat, m.label.lon); fg.beginPath(); fg.roundRect(q.x + m.label.dx, q.y + m.label.dy - m.label.h / 2, m.label.w, m.label.h, 4); fg.fill(); }
  }
  fg.restore();
}
function drawFx() {
  const W = canvas.clientWidth, H = canvas.clientHeight; if (W < 10 || H < 10) return false; const d = window.devicePixelRatio || 1, pw = Math.round(W * d), ph = Math.round(H * d);
  if (fx.width !== pw || fx.height !== ph) { fx.width = pw; fx.height = ph; } fg.setTransform(1, 0, 0, 1, 0, 0); fg.clearRect(0, 0, pw, ph); fg.setTransform(d, 0, 0, d, 0, 0);
  const v = view(), c = merc(v.lat, v.lon), mpp = MPP0 / Math.pow(2, v.z), P = (lat, lon) => { const a = merc(lat, lon); return { x: v.W / 2 + (a.x - c.x) / mpp, y: v.H / 2 - (a.y - c.y) / mpp }; };
  const now = Date.now(); drawn = []; let animating = false; paintPeriod(P, W, H); paintTrack(P, W, H);
  for (const f of S.flows) if (flowShown(f)) animating = paintFlow(f, P, now) || animating;
  animating = paintHalos(P, now) || animating; if (drawn.length || periodDrawn.length || trackDrawn || haloDrawn) punch(P, W, H);          // sin nada debajo no hay nada que recortar
  const open = groups.find((g) => g.m.length > 1 && fanKey(g) === S.fan); if (open) { const q = P(open.m[0].lat, open.m[0].lon); fg.strokeStyle = "rgba(0,0,0,.45)"; fg.lineWidth = 3.4; circle(fg, q.x, q.y, 5); fg.stroke(); fg.strokeStyle = "#fff"; fg.lineWidth = 1.5; circle(fg, q.x, q.y, 5); fg.stroke(); }          // pila desplegada: el punto real sigue marcado
  for (const f of drawn) if (f.partial && !f.anim && !f.prior) {          // «Ruta parcial»: solo se dibujan los tramos comprobables
    const m = { x: (f.from[0] + f.to[0]) / 2, y: (f.from[1] + f.to[1]) / 2 }; fg.font = "600 10px 'Segoe UI', system-ui, sans-serif"; const tw = fg.measureText("Ruta parcial").width + 10; fg.fillStyle = "rgba(18,21,26,.82)"; fg.beginPath(); fg.roundRect(m.x - tw / 2, m.y - 8, tw, 15, 4); fg.fill(); fg.fillStyle = f.tx ? COL.tx : COL.rx; fg.textAlign = "center"; fg.textBaseline = "middle"; fg.fillText("Ruta parcial", m.x, m.y); fg.textAlign = "left";
  }
  return animating;
}
scene.postRender.addEventListener(() => { drawFx(); });
let animOn = false;
function tick() { if (drawFx()) requestAnimationFrame(tick); else animOn = false; }
function animate() { if (!animOn) { animOn = true; requestAnimationFrame(tick); } }
function drawTrack() { const c = $("chip"); c.hidden = !(S.track.length > 1 && S.trackLabel); c.textContent = S.trackLabel; drawFx(); }

// ------------------------------------------------------------------ interfaz: botones, leyenda, estado, tooltips, medicion
const ICON = { in: "M12 5v14M5 12h14", out: "M5 12h14", fit: "M4 9V4h5M20 9V4h-5M4 15v5h5M20 15v5h-5", center: "M12 3v4M12 17v4M3 12h4M17 12h4M12 9a3 3 0 100 6 3 3 0 000-6z", home: "M4 11l8-7 8 7v9h-5v-6H9v6H4z", hist: "M12 7v5l3 2M4 12a8 8 0 108-8 8 8 0 00-6 3M4 4v4h4", measure: "M3 17L17 3l4 4L7 21zM8 12l2 2M11 9l2 2M14 6l2 2" };
const BTNS = [["in", "Acercar (también: rueda del ratón o doble clic)"], ["out", "Alejar"], ["fit", "Ajustar la vista para ver todas las estaciones"], ["center", "Centrar en la estación seleccionada"], ["home", "Volver a mi estación"], ["hist", "Historial de la estación seleccionada"], ["measure", "Medir distancias (clic para añadir puntos)"]];
function buildRail() {
  const r = $("rail"); r.textContent = ""; r.classList.toggle("hidden", S.hideButtons); if (S.hideButtons) return;
  for (const [id, tip] of BTNS) { const b = document.createElement("button"); b.className = "mb"; b.id = "mb-" + id; b.innerHTML = '<svg viewBox="0 0 24 24"><path d="' + ICON[id] + '"/></svg>'; b.setAttribute("aria-label", tip); b.addEventListener("click", () => press(id)); b.addEventListener("pointerenter", () => { const t = $("btnTip"); t.textContent = tipOf(id); const bb = b.getBoundingClientRect(); t.hidden = false; t.style.top = bb.top + 4 + "px"; t.style.right = innerWidth - bb.left + 6 + "px"; }); b.addEventListener("pointerleave", () => { $("btnTip").hidden = true; }); r.appendChild(b); }
  updateButtons();
}
const hasSel = () => S.pts.some((p) => p.call === S.sel);
const tipOf = (id) => (id === "home" ? (S.home ? "Volver a la vista de mi estación" + (S.homeLabel ? " (" + S.homeLabel + ")" : "") : "Volver a mi estación (sin posición propia válida)") : (BTNS.find((b) => b[0] === id) || [0, ""])[1]);
function updateButtons() { const v = view(); const set = (id, on) => { const b = $("mb-" + id); if (b) b.disabled = !on; }; set("in", v.z < MAX_Z); set("out", v.z > MIN_Z); set("fit", S.pts.length > 0); set("center", hasSel()); set("home", !!S.home); set("hist", !!S.sel); const m = $("mb-measure"); if (m) m.classList.toggle("on", S.measure); }
function press(id) {
  const v = view();
  if (id === "in") zoomTo(Math.min(MAX_Z, Math.round(v.z) + 1)); else if (id === "out") zoomTo(Math.max(MIN_Z, Math.round(v.z) - 1));
  else if (id === "fit") { S.userMoved = false; fitPoints(S.pts.length ? S.pts : []); S.fan = ""; }
  else if (id === "center") { const p = S.pts.find((x) => x.call === S.sel); if (p) { setView(p.lat, p.lon, Math.max(v.z, 12)); S.userMoved = true; } }
  else if (id === "home") { if (S.home) { setView(S.home.lat, S.home.lon, HOME_Z); S.userMoved = false; } }
  else if (id === "hist") { if (S.sel) post({ type: "history", call: S.sel }); }
  else if (id === "measure") { S.measure = !S.measure; if (!S.measure) S.meas = []; drawMeasure(); }
  S.fan = id === "measure" ? S.fan : ""; afterView();
}
function zoomTo(z) { const v = view(); setView(v.lat, v.lon, z); }
function afterView() { S.userMoved = true; redraw(); updateButtons(); reportSoon(); scaleBar(); }
function scaleBar() { const v = view(), mpp = MPP0 * Math.cos(v.lat * DEG) / Math.pow(2, v.z); const nice = [1, 2, 5, 10, 20, 50, 100, 200, 500, 1000, 2000, 5000, 10000, 20000, 50000, 100000, 200000, 500000, 1000000]; let m = nice[0]; for (const n of nice) if (n / mpp < 110) m = n; const s = $("scale"); s.hidden = !S.hideButtons; $("scaleText").textContent = m >= 1000 ? m / 1000 + " km" : m + " m"; $("scaleBar").style.width = Math.round(m / mpp) + "px"; }
function status() {
  const st = []; if (S.note) st.push(S.note); if (!S.pts.length) st.push("Sin posición propia ni estaciones con posición válida: vista general del mapa"); if (S.sel && !hasSel()) st.push(S.sel + ": sin posición conocida (no aparece en el mapa)");
  if (S.tilesError) st.push(S.tilesError); else if (S.baseMode === "osm" && !S.token) st.push("OpenStreetMap · sin credenciales");
  // atribuciones: con Cesium ion las muestra el propio Cesium (logotipo y «Data attribution», obligatorios); solo con el mapa basico se agrega la de OpenStreetMap, sin repetir logotipos
  const ion = S.baseMode === "ion"; $("attr").hidden = ion; const at = $("attrText"); at.textContent = ""; if (!ion) { const a = document.createElement("a"); a.href = OSM_URL; a.target = "_blank"; a.rel = "noopener"; a.textContent = "© OpenStreetMap contributors"; at.appendChild(a); }
  const e = $("status"); e.textContent = st.join(" · "); e.hidden = !st.length; S.statusText = e.textContent;
}
let legendSig = "";
function legend() {
  const l = $("legend"); l.hidden = !S.legend; if (!S.legend) return; const rep = (S.flows || []).some((f) => f.repeat), ld = (S.flows || []).some((f) => f.later && !f.igate && !f.repeat), li = (S.flows || []).some((f) => f.later && f.igate && !f.repeat), sig = JSON.stringify(S.layers) + rep + ld + li + (S.period.length > 0); if (sig === legendSig) return; legendSig = sig; l.textContent = ""; const add = (c, t, dash, halo) => { const d = document.createElement("div"); d.className = "lg"; d.innerHTML = '<i class="' + (dash === "dot" ? "dot" : dash ? "dash" : halo ? "halo" : "") + '" style="border-color:' + c + '"></i>'; d.append(document.createTextNode(t)); l.appendChild(d); };
  if (S.layers.rx) add(COL.rx, "RX por RF (tramo final)"); if (S.layers.rx && S.layers.prior) add(COL.prior, "Saltos previos por digi", true); if (S.layers.tx) { add(COL.tx, "Emisión TX", false, true); add(COL.tx, "TX recibida"); if (ld) add(COL.tx, "Posterior: digi", true); if (li) add(COL.tx, "Posterior: iGate", "dot"); if (rep) add(COL.repeat, "Retransmisión recibida"); }
  if (S.period.length) add(COL.track, "Recorrido (posiciones recibidas)");
}
function drawMeasure() {
  for (const e of measEnt) viewer.entities.remove(e); measEnt = []; if (S.meas.length) { measEnt.push(viewer.entities.add({ polyline: { positions: Cesium.Cartesian3.fromDegreesArray(S.meas.flatMap((p) => [p.lon, p.lat])), width: 3, material: Cesium.Color.WHITE } })); let d = 0; for (let i = 1; i < S.meas.length; i++) d += hav(S.meas[i - 1], S.meas[i]); const c = $("chip"); c.hidden = false; c.textContent = "Distancia: " + (d < 1000 ? Math.round(d) + " m" : (d / 1000).toFixed(d < 10000 ? 2 : 1) + " km") + " · " + S.meas.length + " puntos"; } else $("chip").hidden = !S.trackLabel; render();
}
let measEnt = [];
function hav(a, b) { const R = 6371008.8, la1 = a.lat * DEG, la2 = b.lat * DEG, dl = (b.lon - a.lon) * DEG, dp = la2 - la1, h = Math.sin(dp / 2) ** 2 + Math.cos(la1) * Math.cos(la2) * Math.sin(dl / 2) ** 2; return 2 * R * Math.asin(Math.min(1, Math.sqrt(h))); }
function tipHtml(call) {
  const p = S.pts.find((x) => x.call === call); if (!p) return null; const t = $("tip"); t.textContent = ""; const b = document.createElement("div"); b.append(originalSymbolCanvas(p.symbol)); const n = document.createElement("b"); n.textContent = p.call; b.appendChild(n); t.appendChild(b);
  for (const line of (p.info || "").split("\n").filter(Boolean)) { const d = document.createElement("div"); d.className = "sub"; d.textContent = line; t.appendChild(d); } const s = document.createElement("div"); s.className = "sub"; s.textContent = "Símbolo APRS: " + (p.symbol ? "«" + p.symbol + "»" : "no informado"); t.appendChild(s); return t;
}

// ------------------------------------------------------------------ eventos del usuario
const handler = new Cesium.ScreenSpaceEventHandler(canvas);
handler.setInputAction((m) => {
  if (S.measure) { const g = fromPx(m.position.x, m.position.y); S.meas.push(g); drawMeasure(); return; }
  const pk = scene.pick(m.position); const id = pk && pk.id && pk.id.kind ? pk.id : null;
  if (id && id.kind === "saved") { post({ type: "saved", id: id.id }); return; }
  if (id && id.kind === "grp") { if (id.calls.length === 1) { post({ type: "point", call: id.calls[0] }); S.fan = ""; } else { S.fan = S.fan === id.key ? "" : id.key; redraw(); } return; }
  S.fan = ""; redraw(); post({ type: "background" });
}, Cesium.ScreenSpaceEventType.LEFT_CLICK);
handler.setInputAction((m) => { const pk = scene.pick(m.endPosition); const id = pk && pk.id && pk.id.kind === "grp" && pk.id.calls.length === 1 ? pk.id.calls[0] : null; const t = $("tip"); if (!id) { t.hidden = true; return; } if (tipHtml(id)) { t.hidden = false; t.style.left = Math.min(m.endPosition.x + 14, innerWidth - 330) + "px"; t.style.top = Math.max(4, m.endPosition.y - 70) + "px"; } }, Cesium.ScreenSpaceEventType.MOUSE_MOVE);
let lastInput = 0; for (const ev of ["pointerdown", "wheel"]) canvas.addEventListener(ev, () => { lastInput = Date.now(); }, { passive: true });
camera.moveEnd.addEventListener(() => { if (Date.now() - lastInput < 2500) S.userMoved = true; redraw(); updateButtons(); reportSoon(); scaleBar(); });
camera.changed.addEventListener(() => { $("tip").hidden = true; });
let wheelSnap = 0; canvas.addEventListener("wheel", () => { clearTimeout(wheelSnap); wheelSnap = setTimeout(() => { const v = view(); const z = Math.max(MIN_Z, Math.min(MAX_Z, Math.round(v.z * 2) / 2)); setView(v.lat, v.lon, z); afterView(); }, 220); }, { passive: true });
function onSize() {
  if (canvas.clientWidth < 10 || canvas.clientHeight < 10) return;
  if (S.pendingFit) { const l = S.pendingFit; S.pendingFit = null; fitPoints(l); } else if (S.pending) { const p = S.pending; setView(p.lat, p.lon, p.z); } else { const v = view(); setView(v.lat, v.lon, v.z); }
  redraw(); updateButtons(); reportSoon(); scaleBar();
}
window.addEventListener("resize", onSize); try { new ResizeObserver(onSize).observe($("map")); } catch { /* sin ResizeObserver */ }

// ------------------------------------------------------------------ mensajes de la aplicacion
function apply(m) {
  if (m.type === "state") {
    if (m.pts) S.pts = m.pts; if (m.sel !== undefined) { if (m.sel !== S.sel) { S.sel = m.sel; S.fan = ""; } } if (m.note !== undefined) S.note = m.note;
    if (m.layers) S.layers = Object.assign(S.layers, m.layers); if (m.legend !== undefined) S.legend = m.legend; if (m.hideButtons !== undefined && m.hideButtons !== S.hideButtons) { S.hideButtons = m.hideButtons; document.body.classList.toggle("nobuttons", !!S.hideButtons); buildRail(); }
    if (m.home !== undefined) { S.home = m.home; S.homeLabel = m.homeLabel || ""; } if (m.dark !== undefined && m.dark !== S.dark) { S.dark = m.dark; activateBase(); }
    if (m.imagery) S.imagery = m.imagery; const nb = m.base || S.base, nt = m.token !== undefined ? m.token : S.token; if (nb !== S.base || nt !== S.token || !S.baseApplied) { S.base = nb; S.token = nt; activateBase(); }
    if (!S.userMoved) {   // vista automatica: solo se vuelve a aplicar si cambia su motivo (no en cada paquete)
      const why = S.home ? "h" + S.home.lat + "," + S.home.lon : S.pts.length ? "p" + S.pts.length : "-"; if (why !== S.autoWhy) { S.autoWhy = why; if (S.home) { setView(S.home.lat, S.home.lon, HOME_Z); S.fitted = true; } else if (S.pts.length) fitPoints(S.pts); else setView(-33, -56, 6); } }
    if (m.fit) { S.userMoved = false; fitPoints(S.pts); }
    redraw(); status(); legend(); updateButtons(); scaleBar(); reportSoon();
  } else if (m.type === "flows") { setFlows(m.flows || []); addHalos(m.halos || []); legend(); drawFx(); animate(); }
  else if (m.type === "halo") { addHalos([{ lat: m.lat, lon: m.lon, t: m.t || Date.now() }]); animate(); }
  else if (m.type === "track") { S.track = m.pts || []; S.trackLabel = m.label || ""; S.segFrom = m.segFrom === undefined ? -1 : m.segFrom; S.segTo = m.segTo === undefined ? -1 : m.segTo; drawTrack(); if (m.fit) fitPoints(S.track.map((p) => ({ lat: p[0], lon: p[1] }))); }
  else if (m.type === "period") { S.period = m.lines || []; legend(); drawFx(); }
  else if (m.type === "saved") { S.saved = m.pins || []; if (m.sel !== undefined) S.savedSel = m.sel; if (m.layer !== undefined) S.layers.saved = m.layer; redraw(); }
  else if (m.type === "view") { if (m.cmd === "set") { setView(m.lat, m.lon, m.z); S.userMoved = true; afterView(); } else if (m.cmd === "press") press(m.id); else if (m.cmd === "fit") press("fit"); else if (m.cmd === "measureClear") { S.meas = []; drawMeasure(); } else if (m.cmd === "refresh") { redraw(); reportView(); } }
}
if (host) host.addEventListener("message", (e) => { if (e.data) { try { apply(e.data); } catch (x) { errors.push("apply: " + (x && x.message)); } } });
buildRail(); setView(-33, -56, 6); activateBase(); post({ type: "ready" });

// interfaz de verificacion (autopruebas): estado visible y proyeccion
window.map2dApi = {
  state() { const v = view(); return JSON.parse(JSON.stringify({ view: v, pts: S.pts.length, groups: groups.map((g) => ({ n: g.m.length, x: g.x, y: g.y, key: fanKey(g) })), billboards: [...marks.values()].filter((m) => m.icon).length, labels: [...marks.values()].filter((m) => m.label).length, primitives: billboards.length + labels.length, stats: Object.assign({}, stats, { pending: pending.length }), flows: S.flows.length, flowLines: drawn.length, flowCurves: drawn, halos: haloDrawn, trackDots: trackDrawn, period: periodDrawn, labelsAt: [...marks.values()].filter((m) => m.label).map((m) => { const q = toPx(m.label.lat, m.label.lon); return { x: q.x + m.label.dx, y: q.y + m.label.dy - m.label.h / 2, w: m.label.w, h: m.label.h }; }), resolution: [canvas.width, canvas.clientWidth], track: S.track.length, segFrom: S.segFrom, segTo: S.segTo, saved: S.saved.length, sel: S.sel, fan: S.fan, baseMode: S.baseMode, base: S.base, status: S.statusText || "", measure: S.measure, measPoints: S.meas.length, errors: errors.slice(0, 5), buttons: [...document.querySelectorAll(".mb")].map((b) => ({ id: b.id.slice(3), disabled: b.disabled })), legend: !$("legend").hidden, credits: (document.querySelector(".cesium-widget-credits") || {}).innerText || "", ionLogo: !!document.querySelector(".cesium-widget-credits img"), ionLogos: [...document.querySelectorAll("img")].filter((i) => /ion-credit|cesium/i.test(i.src) && i.offsetParent !== null).length, attr: $("attrText").textContent, imageryLayers: viewer.imageryLayers.length, tilesLoaded: scene.globe.tilesLoaded, styleApplied: S.styleApplied || "", ionError: S.ionError || "" })); },
  clickCall(call) { const g = groups.find((x) => x.m.some((m) => m.call === call)); if (!g) return false; if (g.m.length === 1) { post({ type: "point", call }); S.fan = ""; } else { S.fan = fanKey(g); redraw(); } return true; }, clickBackground() { S.fan = ""; redraw(); post({ type: "background" }); }, clickSaved(id) { post({ type: "saved", id }); },
  lockInput(on) { scene.screenSpaceCameraController.enableInputs = !on; canvas.style.pointerEvents = on ? "none" : ""; if (on) $("tip").hidden = true; },      // autopruebas: el raton real no altera la vista medida
  toPx, fromPx, setView, apply, press, categoryOf, kindOf, iconImage, errors() { return errors.slice(0, 5); }, render() { scene.render(); },
};
