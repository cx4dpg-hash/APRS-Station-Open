// UNICA FUENTE GEOMETRICA del movimiento dibujado: el movil y la trayectoria salen de aqui, asi que el movil siempre esta sobre la linea. Pura (sin Cesium), probada en Node.
//
// Suavizado (solo visual, reversible; no crea observaciones ni modifica ninguna):
//  * horizontal: Catmull-Rom CENTRIPETA entre observaciones (pasa exactamente por cada una; esa parametrizacion no forma bucles ni picos dentro de un tramo), con la desviacion respecto de la
//    cuerda ACOTADA (MAX_BULGE) y sin retrocesos;
//  * avance dentro del tramo: distancia acumulada interpolada en el tiempo con PCHIP (monotona), para que la velocidad no salte en cada observacion ni se retroceda;
//  * altitud: PCHIP (monotona): nunca sube por encima ni baja por debajo de las dos observaciones del tramo (el maximo registrado no se supera).
// NO se suaviza (recta) cuando no hay evidencia suficiente: intervalos sin datos, mas de MAX_SMOOTH_MS entre observaciones o desplazamientos menores que el ruido del GPS (MIN_SMOOTH_M).
// En un intervalo sin datos el movil no se mueve: se dibuja la union discontinua y nada mas. No se extrapola.

import { positionAtTime } from "./playback.js";

export const MAX_SMOOTH_MS = 90000;
export const MIN_SMOOTH_M = 12;
export const MAX_BULGE = 0.18; // desviacion maxima de los puntos de control respecto de la cuerda, como fraccion de la cuerda

const M_LAT = 111320, DEG = Math.PI / 180;

/** Metros (este, norte) de b respecto de a. */
const enu = (a, b) => [(b.lon - a.lon) * M_LAT * Math.cos(a.lat * DEG), (b.lat - a.lat) * M_LAT];
const len = (v) => Math.hypot(v[0], v[1]);

/** Puntos de control Bezier (metros respecto de p1) de la Catmull-Rom centripeta p0-p1-p2-p3, acotados. p0/p3 null: extremo de tramo continuo. */
export function controls(p0, p1, p2, p3) {
  const c = enu(p1, p2), L = len(c); if (!(L > 0)) return null;
  const a = p0 ? enu(p1, p0) : [-c[0], -c[1]], d = p3 ? enu(p1, p3) : [2 * c[0], 2 * c[1]];
  const t01 = Math.sqrt(len(a)), t12 = Math.sqrt(L), t23 = Math.sqrt(len([d[0] - c[0], d[1] - c[1]]));
  const tangent = (k) => {
    if (k === 1) return t01 < 1e-3 ? c : [0, 1].map((j) => c[j] + t12 * ((0 - a[j]) / t01 - (c[j] - a[j]) / (t01 + t12)));
    return t23 < 1e-3 ? c : [0, 1].map((j) => c[j] + t12 * ((d[j] - c[j]) / t23 - (d[j] - 0) / (t12 + t23)));
  };
  const m1 = tangent(1), m2 = tangent(2);
  const clamp = (b, lo, hi) => {
    const u = [c[0] / L, c[1] / L]; let along = b[0] * u[0] + b[1] * u[1], side = -b[0] * u[1] + b[1] * u[0];
    along = Math.min(hi * L, Math.max(lo * L, along)); side = Math.min(MAX_BULGE * L, Math.max(-MAX_BULGE * L, side));
    return [along * u[0] - side * u[1], along * u[1] + side * u[0]];
  };
  return { b1: clamp([m1[0] / 3, m1[1] / 3], 0, 0.5), b2: clamp([c[0] - m2[0] / 3, c[1] - m2[1] / 3], 0.5, 1), c };
}

function bezier(k, u) {
  const v = 1 - u, w1 = 3 * v * v * u, w2 = 3 * v * u * u, w3 = u * u * u;
  return [w1 * k.b1[0] + w2 * k.b2[0] + w3 * k.c[0], w1 * k.b1[1] + w2 * k.b2[1] + w3 * k.c[1]];
}

/**
 * @param {{lat:number,lon:number}[]} pts posiciones (una por instante)  @param {number[]} times  @param {number[]} alts altitudes de dibujo
 * @param {Set<number>} gaps indices i tales que entre i e i+1 no hay datos  @param {boolean} smooth
 */
export function createPath(pts, times, alts, gaps, smooth) {
  const n = pts.length, dist = [0];
  for (let i = 1; i < n; i++) dist.push(dist[i - 1] + (gaps.has(i - 1) ? 0 : len(enu(pts[i - 1], pts[i]))));
  const flight = pts.map((p) => ({ position: { lat: p.lat, lon: p.lon }, altitudeGpsM: 0 }));
  const usable = (i) => i >= 0 && i < n - 1 && !gaps.has(i) && times[i + 1] - times[i] <= MAX_SMOOTH_MS && dist[i + 1] - dist[i] >= MIN_SMOOTH_M;
  const cache = new Map();
  function curve(i) {
    if (!smooth || !usable(i)) return null; let k = cache.get(i);
    if (k === undefined) { k = controls(usable(i - 1) ? pts[i - 1] : null, pts[i], pts[i + 1], usable(i + 1) ? pts[i + 2] : null); cache.set(i, k); }
    return k;
  }
  const idx = (t) => { let lo = 0, hi = n - 1; while (lo < hi) { const m = (lo + hi + 1) >> 1; if (times[m] <= t) lo = m; else hi = m - 1; } return lo; };
  function at(t) {
    if (!n) return null; if (t <= times[0]) return { lat: pts[0].lat, lon: pts[0].lon, altM: alts[0] }; if (t >= times[n - 1]) return { lat: pts[n - 1].lat, lon: pts[n - 1].lon, altM: alts[n - 1] };
    const i = idx(t), a = pts[i], b = pts[i + 1];
    if (t === times[i] || gaps.has(i)) return { lat: a.lat, lon: a.lon, altM: alts[i] };
    let f = (t - times[i]) / (times[i + 1] - times[i]);
    const altM = smooth ? positionAtTime(flight, times, t, alts).altM : alts[i] + (alts[i + 1] - alts[i]) * f;
    if (smooth && times[i + 1] - times[i] <= MAX_SMOOTH_MS && dist[i + 1] - dist[i] > 0.5) f = Math.min(1, Math.max(0, (positionAtTime(flight, times, t, dist).altM - dist[i]) / (dist[i + 1] - dist[i])));
    const k = curve(i);
    if (!k) return { lat: a.lat + (b.lat - a.lat) * f, lon: a.lon + (b.lon - a.lon) * f, altM };
    const [e, nn] = bezier(k, f);
    return { lat: a.lat + nn / M_LAT, lon: a.lon + e / (M_LAT * Math.cos(a.lat * DEG)), altM };
  }
  /** Puntos de dibujo del tramo i→i+1 desde el instante i hasta `until` (por defecto, el i+1): el primero y el ultimo caen exactamente en las posiciones pedidas. */
  function segment(i, until) {
    const t0 = times[i], t1 = until === undefined ? times[i + 1] : until;
    if (gaps.has(i)) return [at(t0), { lat: pts[i + 1].lat, lon: pts[i + 1].lon, altM: alts[i + 1] }];
    const m = !smooth ? 1 : Math.max(1, Math.min(8, Math.ceil((dist[i + 1] - dist[i]) / 20))), out = [];
    for (let k = 0; k <= m; k++) out.push(at(t0 + ((t1 - t0) * k) / m));
    return out;
  }
  return { at, segment, smoothed: (i) => !!curve(i), smooth: !!smooth };
}
