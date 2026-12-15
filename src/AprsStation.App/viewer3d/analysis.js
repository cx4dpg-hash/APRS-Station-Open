// Analisis puro del recorrido (sin Cesium, probable en Node). Nada se inventa: lo que no se puede determinar vale null.
// Separa SIEMPRE lo recibido (observaciones originales) de lo calculado (derivados, interpolacion, eventos inferidos).

import { detectFlight, verticalSpeeds, haversineKm } from "./flightops.js";

const KN_TO_KMH = 1.852;
const med = (a) => { const v = a.filter(Number.isFinite).sort((x, y) => x - y); return v.length ? v[(v.length - 1) >> 1] : null; };
const pct = (a, p) => { const v = a.filter(Number.isFinite).sort((x, y) => x - y); return v.length ? v[Math.min(v.length - 1, Math.floor(p * v.length))] : null; };

/** Observaciones validas para dibujar: instante y coordenadas finitas dentro de rango. Las demas se CUENTAN, no se inventan ni se completan. */
export const drawable = (s) => !!s && Number.isFinite(s.t) && typeof s.lat === "number" && typeof s.lon === "number" && Number.isFinite(s.lat) && Number.isFinite(s.lon) && Math.abs(s.lat) <= 90 && Math.abs(s.lon) <= 180;

/** Ordena cronologicamente SIN descartar ninguna observacion (el orden es estable: mismas horas conservan el orden de llegada). Devuelve {obs, invalid}. */
export function prepareObservations(list) {
  const obs = []; let invalid = 0; (list || []).forEach((s, k) => { if (drawable(s)) obs.push({ s, k }); else invalid++; });
  obs.sort((a, b) => a.s.t - b.s.t || a.k - b.k);
  return { obs: obs.map((o) => o.s), invalid };
}

/** Instantes distintos (el motor de reproduccion exige tiempos estrictamente crecientes). Cada cuadro agrupa TODAS las observaciones con ese instante; la posicion de reproduccion es la de la ultima. Ninguna se pierde. */
export function buildFrames(obs) {
  const frames = []; obs.forEach((s, i) => { const f = frames[frames.length - 1]; if (f && f.t === s.t) { f.idx.push(i); f.rep = i; } else frames.push({ t: s.t, idx: [i], rep: i }); });
  return frames;
}

/** Cantidades que NO deben confundirse (una por entidad): observaciones originales, instantes distintos, posiciones representables, puntos de dibujo/interpolacion. */
export function counts(rawLen, obs, frames, invalid, pathPoints) {
  return { original: rawLen, representable: obs.length, invalid, instants: frames.length, sharedInstant: obs.length - frames.length, renderPoints: pathPoints || 0 };
}

/** Velocidad horizontal (km/h) y rumbo, DECLARADOS por la estacion (nudos de APRS) o, si faltan, DERIVADOS de dos posiciones consecutivas (marcados como calculados). */
export function motionSeries(obs) {
  return obs.map((s, i) => {
    if (Number.isFinite(s.spd)) return { v: s.spd * KN_TO_KMH, derived: false };
    if (i === 0) return { v: null, derived: true }; const p = obs[i - 1]; const dt = (s.t - p.t) / 1000; if (!(dt > 0)) return { v: null, derived: true };
    return { v: (haversineKm(p.lat, p.lon, s.lat, s.lon) * 1000 / dt) * 3.6, derived: true };
  });
}

/** Intervalos sin datos: pares consecutivos separados por mas de max(5 min, 8 veces la mediana). Devuelve [{a,b,t0,t1}] con indices de observacion. */
export function findGaps(obs, minMs = 300000) {
  const d = []; for (let i = 1; i < obs.length; i++) d.push(obs[i].t - obs[i - 1].t);
  const m = med(d.filter((x) => x > 0)) || 0; const thr = Math.max(minMs, 8 * m); const gaps = [];
  for (let i = 1; i < obs.length; i++) if (obs[i].t - obs[i - 1].t > thr) gaps.push({ a: i - 1, b: i, t0: obs[i - 1].t, t1: obs[i].t });
  return { gaps, thresholdMs: thr };
}

/** Clasificacion automatica del recorrido. NO depende solo de la diferencia de altitud: combina rango de altitud, tasa vertical sostenida, altitud maxima y velocidad horizontal. Devuelve {kind, reason}. */
export function classify(obs, alts, motion) {
  const a = alts.filter(Number.isFinite); const spd = (motion || []).map((m) => m.v).filter(Number.isFinite);
  const range = a.length ? Math.max(...a) - Math.min(...a) : 0, maxAlt = a.length ? Math.max(...a) : null, p90Spd = pct(spd, 0.9);
  const vs = verticalSpeeds(obs.map((s) => s.t), alts).filter(Number.isFinite).map(Math.abs), p75vs = pct(vs, 0.75);
  if (a.length >= 5 && range >= 1500 && p75vs != null && p75vs >= 1.5) return { kind: "air", reason: "ascenso/descenso sostenido: rango de altitud " + Math.round(range) + " m y velocidad vertical típica " + p75vs.toFixed(1).replace(".", ",") + " m/s" };
  if (maxAlt != null && maxAlt >= 6000) return { kind: "air", reason: "altitud máxima reportada de " + Math.round(maxAlt) + " m" };
  if (p90Spd != null && p90Spd > 160) return { kind: "air", reason: "velocidad horizontal sostenida superior a 160 km/h" };
  if (a.length >= 5 && range >= 1500) return { kind: "ground", reason: "rango de altitud de " + Math.round(range) + " m con velocidad vertical baja (compatible con relieve): se trata como terrestre" };
  return { kind: "ground", reason: a.length ? "altitud y velocidades compatibles con un móvil terrestre" : "sin altitud reportada: se trata como terrestre" };
}

/** Eventos del recorrido con su NIVEL DE CERTEZA: «observado» (esta en una observacion), «calculado» (se obtiene de varias observaciones) o «declarado» (la estacion lo dice). El ultimo punto recibido NUNCA se presenta como aterrizaje ni final del desplazamiento. */
export function findEvents(obs, kind, alts, motion, gapInfo) {
  const ev = []; const n = obs.length; if (!n) return ev; const T = (i) => obs[i].t;
  ev.push({ id: "first", type: "first", idx: 0, t: T(0), level: "observado", label: "Primera posición recibida", detail: "" });
  if (kind === "air") {
    const f = detectFlight(obs.map((s) => s.t), alts);
    if (f.liftoffIndex != null) ev.push({ id: "ascent", type: "ascent", idx: f.liftoffIndex, t: T(f.liftoffIndex), level: "calculado", label: "Inicio del ascenso", detail: "Ganancia sostenida de al menos 100 m en 4 observaciones (calculado)." });
    if (f.apogeeIndex != null) ev.push({ id: "apogee", type: "apogee", idx: f.apogeeIndex, t: T(f.apogeeIndex), level: "observado", label: "Altitud máxima registrada", detail: Math.round(f.apogeeAltM).toLocaleString("es-UY") + " m (la más alta de las observaciones; el máximo real puede ser mayor)." });
    if (f.descentConfirmed && f.apogeeIndex != null) { let d = f.apogeeIndex; ev.push({ id: "descent", type: "descent", idx: Math.min(n - 1, d + 1), t: T(Math.min(n - 1, d + 1)), level: "calculado", label: "Inicio del descenso", detail: "La altitud cae al menos 500 m desde el máximo (calculado)." }); }
    if (f.landingIndex != null) ev.push({ id: "landing", type: "landing", idx: f.landingIndex, t: T(f.landingIndex), level: "calculado", label: "Posible aterrizaje (estimado)", detail: "Evidencia: tras un descenso de al menos 500 m desde el máximo, las últimas " + (n - f.landingIndex) + " observaciones (desde las " + new Date(T(f.landingIndex)).toISOString().slice(11, 19) + " UTC) no muestran variación vertical apreciable (≤ " + (alts.slice(f.landingIndex).filter(Number.isFinite).length ? Math.round(Math.max(...alts.slice(f.landingIndex).filter(Number.isFinite)) - Math.min(...alts.slice(f.landingIndex).filter(Number.isFinite))) : 0) + " m). Es una inferencia: no se recibió el suceso, y la última posición recibida no es por sí sola un aterrizaje." });
  } else {
    let k = 0; const stopped = (i) => motion[i] && Number.isFinite(motion[i].v) && motion[i].v < 2;
    while (k < n) {
      if (!stopped(k)) { k++; continue; } let j = k; while (j + 1 < n && stopped(j + 1)) j++;
      if (T(j) - T(k) >= 300000) ev.push({ id: "stop" + k, type: "stop", idx: k, t: T(k), level: "calculado", label: "Detención", detail: "Velocidad inferior a 2 km/h durante " + Math.round((T(j) - T(k)) / 60000) + " min (calculado)." });
      k = j + 1;
    }
  }
  for (const g of gapInfo.gaps) ev.push({ id: "gap" + g.a, type: "gap", idx: g.a, t: g.t0, level: "observado", label: "Intervalo sin datos", detail: Math.round((g.t1 - g.t0) / 60000) + " min sin observaciones: no se conoce la posición en ese lapso." });
  const tem = obs.map((s) => (Number.isFinite(s.ti) ? s.ti : NaN)); const tv = tem.filter(Number.isFinite);
  if (tv.length >= 5) { const m = Math.min(...tv); const i = tem.indexOf(m); ev.push({ id: "tmin", type: "tel", idx: i, t: T(i), level: "observado", label: "Temperatura mínima registrada", detail: m.toFixed(0) + " °C (campo «Ti» del comentario)." }); }
  const bat = obs.map((s) => (Number.isFinite(s.bat) ? s.bat : NaN)); const bv = bat.filter(Number.isFinite);
  if (bv.length >= 5) { const m = Math.min(...bv); const i = bat.indexOf(m); ev.push({ id: "bmin", type: "tel", idx: i, t: T(i), level: "observado", label: "Tensión mínima registrada", detail: (m / 1000).toFixed(3).replace(".", ",") + " V (campo «Bat»)." }); }
  ev.push({ id: "last", type: "last", idx: n - 1, t: T(n - 1), level: "observado", label: "Última posición recibida", detail: "No implica que sea el final real del desplazamiento." });
  return ev.sort((a, b) => a.t - b.t);
}

/** Canales de telemetria REALMENTE disponibles, con unidad y procedencia. Un campo ausente es null (nunca 0). Los derivados se marcan «calculado». Los tokens sin definicion publica se muestran como texto bruto. */
export function buildChannels(obs, alts, motion) {
  const t = obs.map((s) => s.t); const vsd = verticalSpeeds(t, alts);
  const have = (f) => obs.some((s, i) => Number.isFinite(f(s, i)));
  const defs = [
    { id: "alt", name: "Altitud", unit: "m", src: "recibido", color: "#ffb454", get: (s, i) => alts[i], note: "Altitud reportada por la estación (campo A= o «Alt»); la referencia vertical no está identificada." },
    { id: "spd", name: "Velocidad", unit: "km/h", src: "recibido", color: "#5ec8ff", get: (s, i) => (motion[i] && !motion[i].derived ? motion[i].v : NaN), note: "Velocidad declarada en el paquete." },
    { id: "spdc", name: "Velocidad (calculada)", unit: "km/h", src: "calculado", color: "#8ab4c8", get: (s, i) => (motion[i] && motion[i].derived ? motion[i].v : NaN), note: "Calculada con dos posiciones consecutivas; el paquete no la declara." },
    { id: "crs", name: "Rumbo", unit: "°", src: "recibido", color: "#c9a0ff", get: (s) => (Number.isFinite(s.crs) ? s.crs : NaN), note: "Rumbo declarado." },
    { id: "vs", name: "Vel. vertical", unit: "m/s", src: "recibido", color: "#63e6be", get: (s) => (Number.isFinite(s.vs) ? s.vs : NaN), note: "Campo «Vs» del comentario de la estación." },
    { id: "vsc", name: "Vel. vertical (calculada)", unit: "m/s", src: "calculado", color: "#8fd9c0", get: (s, i) => (Number.isFinite(s.vs) ? NaN : vsd[i] == null ? NaN : vsd[i]), note: "Calculada con las altitudes de dos observaciones consecutivas." },
    { id: "ti", name: "Temperatura", unit: "°C", src: "recibido", color: "#ff7b72", get: (s) => (Number.isFinite(s.ti) ? s.ti : NaN), note: "Campo «Ti» del comentario." },
    { id: "bat", name: "Tensión", unit: "V", src: "recibido", color: "#7ee787", get: (s) => (Number.isFinite(s.bat) ? s.bat / 1000 : NaN), note: "Campo «Bat» (mV) del comentario, mostrado en voltios." },
  ];
  return defs.filter((d) => have(d.get)).map((d) => ({ ...d, series: obs.map((s, i) => { const v = d.get(s, i); return Number.isFinite(v) ? v : null; }) }));
}

/** Paleta continua por altitud (azul → cian → verde → amarillo → naranja), como la referencia aprobada. f en [0,1]. */
export function rampColor(f) {
  const st = [[0, [64, 120, 255]], [0.25, [40, 205, 235]], [0.5, [110, 225, 90]], [0.75, [255, 225, 60]], [1, [255, 130, 40]]]; f = Math.min(1, Math.max(0, f));
  for (let k = 1; k < st.length; k++) if (f <= st[k][0]) { const [a, ca] = st[k - 1], [b, cb] = st[k], u = (f - a) / (b - a); return ca.map((c, j) => Math.round(c + (cb[j] - c) * u)); }
  return st[st.length - 1][1];
}

/** Calidad de la posicion de un receptor: «acreditada» (historica comprobada: paquete de posicion cercano en el tiempo o posicion propia del perfil), «aproximada» (estacion fija, posiciones de OTRO momento o texto sin clasificar de un guardado anterior),
 *  «actual» (unica posicion conocida, de otro momento) o «desconocida». Solo «acreditada» se presenta como historica. */
export function posClass(ps, hasPos) {
  if (!hasPos) return "desconocida"; const t = ps || ""; if (/^acreditada|propia del perfil|perfil activo/.test(t)) return "acreditada"; if (/^posterior/.test(t)) return "posterior"; if (/^anterior/.test(t)) return "anterior"; if (/^actual/.test(t)) return "actual"; return "aproximada";
}
export const POS_TEXT = { acreditada: "posición histórica acreditada", aproximada: "posición aproximada (no contemporánea)", actual: "posición actual conocida (no contemporánea)", posterior: "referencia posterior: posición registrada después de la observación (no contemporánea)", anterior: "referencia anterior: posición registrada antes de la observación (no contemporánea)", desconocida: "posición desconocida" };

/** Receptores de una observacion para la lista y los enlaces: la recepcion RF propia (si la procedencia incluye RF), mas los documentados en sus rutas. «rf» solo si ESTA estacion la decodifico; los iGates (qAR/qAO) son reenvio a APRS-IS y no prueban una recepcion RF por si solos.
 *  Si el iGate documentado ES esta estacion, es el MISMO enlace fisico: se muestra una sola vez (RF) y el reenvio queda como evidencia adicional. */
export function receiversOf(s, own) {
  const r = [];
  if ((s.med || "").includes("RF")) r.push({ kind: "rf", call: own && own.call ? own.call : "esta estación", lat: own ? own.lat : null, lon: own ? own.lon : null, evidence: "Recepción RF decodificada por esta estación", ps: own && own.lat != null ? "acreditada: posición del perfil activo" : "" });
  for (const l of s.links || []) r.push({ kind: l.kind, call: l.call, lat: l.lat == null ? null : l.lat, lon: l.lon == null ? null : l.lon, evidence: l.evidence, ps: l.posSource || "" });
  const mine = own && own.call ? own.call.toUpperCase() : null; const rf = r.find((x) => x.kind === "rf");
  const out = []; const seen = new Set();
  for (const x of r) {
    if (rf && x.kind === "igate" && mine && x.call.toUpperCase() === mine) { rf.evidence += "\n+ " + x.evidence + " (mismo enlace físico: un solo trazo)"; rf.also = true; continue; }
    const k = x.kind + "|" + x.call; if (seen.has(k)) continue; seen.add(k); out.push(x);
  }
  for (const x of out) x.cls = posClass(x.ps, x.lat != null);
  return out;
}

export const KIND_TEXT = { rf: "Recepción RF acreditada", digi: "Salto por digipeater (ruta declarada)", igate: "Reenvío a APRS-IS (iGate documentado)", inet: "Observación recibida desde Internet", inferred: "Recepción inferida" };
