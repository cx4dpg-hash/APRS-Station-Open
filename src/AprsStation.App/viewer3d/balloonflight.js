// Analisis de un vuelo de globo estratosferico de latex a partir de la altitud recibida (puro, probado en Node). Separa lo OBSERVADO de lo ESTIMADO: el estallido, la apertura del paracaidas,
// el lanzamiento y el contacto con el suelo no llegan en ningun paquete; aqui solo se acotan con la evidencia disponible y se dice con que incertidumbre. Lo que no se puede determinar vale null.

import { detectFlight } from "./flightops.js";

const R = 287.05287, G0 = 9.80665;
/** Atmosfera estandar ISA (OACI) hasta 47 km: [base m, T base K, gradiente K/m, P base Pa]. */
const ISA = [[0, 288.15, -0.0065, 101325], [11000, 216.65, 0, 22632.06], [20000, 216.65, 0.001, 5474.889], [32000, 228.65, 0.0028, 868.0187], [47000, 270.65, 0, 110.9063]];

export function isa(h) {
  const z = Math.min(47000, Math.max(-500, h)); let k = 0; while (k < ISA.length - 1 && z >= ISA[k + 1][0]) k++;
  const [z0, t0, a, p0] = ISA[k], T = t0 + a * (z - z0), P = a === 0 ? p0 * Math.exp((-G0 * (z - z0)) / (R * t0)) : p0 * Math.pow(T / t0, -G0 / (a * R));
  return { T, P, rho: P / (R * T) };
}

/** Diametro REPRESENTATIVO al soltar (m). La masa del globo y el volumen de gas de un recorrido no se conocen: es un valor tipico, no una medicion. */
export const LAUNCH_DIAMETER_M = 1.7;
/** Diametro estimado de la envoltura: gas ideal a la temperatura ambiente y sin sobrepresion apreciable: V ∝ T/P, d ∝ (T/P)^(1/3). */
export function envelopeDiameter(h, h0 = 0, d0 = LAUNCH_DIAMETER_M) {
  const a = isa(h0), b = isa(Math.max(h, h0)); return d0 * Math.cbrt((a.P / b.P) * (b.T / a.T));
}

const median = (a) => { const v = a.slice().sort((x, y) => x - y); return v.length ? v[(v.length - 1) >> 1] : null; };

export const RULES = {
  liftGainM: 100, burstRate: -8, burstWindowMs: 120000, burstDropM: 150,
  chuteMaxEq: 12,          // m/s equivalentes al nivel del mar: regimen compatible con un paracaidas
  changeRatio: 0.65,       // caida sostenida de la velocidad equivalente que se toma como evidencia de despliegue
  openingFallbackMs: 20000,
};

/** Velocidad de descenso equivalente al nivel del mar (m/s): |vz|·√(ρ/ρ0). Con resistencia constante es la misma a cualquier altura, asi que un cambio sostenido delata un cambio de configuracion. */
export function equivalentSpeeds(times, alts, from, minDtMs = 12000) {
  const out = [];
  for (let i = from, j = from; i < times.length; i++) {
    while (j < i && times[i] - times[j + 1] >= minDtMs) j++;
    const dt = (times[i] - times[j]) / 1000; if (i === j || !(dt > 0) || dt > 60 || !Number.isFinite(alts[i]) || !Number.isFinite(alts[j])) continue;
    const v = (alts[j] - alts[i]) / dt, mid = (alts[i] + alts[j]) / 2;
    out.push({ i, t: (times[i] + times[j]) / 2, tEnd: times[i], v, eq: v * Math.sqrt(isa(mid).rho / 1.225) });
  }
  return out;
}

export function analyzeBalloon(times, alts) {
  const n = times.length; const f = detectFlight(times, alts);
  const out = { launch: null, apogee: null, burst: null, chute: null, landing: null, groundM: null, lastIndex: n - 1 };
  const valid = alts.map((a, i) => (Number.isFinite(a) ? i : -1)).filter((i) => i >= 0); if (valid.length < 4) return out;
  const ap = f.apogeeIndex; out.apogee = { i: ap, t: times[ap], altM: alts[ap] };
  // lanzamiento: ultima observacion en tierra y primera claramente en el aire; si entre ambas falta tiempo, se estima hacia atras con la velocidad de ascenso observada
  const ground = median(valid.slice(0, 12).map((i) => alts[i]));
  const up = valid.find((i) => alts[i] - ground >= RULES.liftGainM);
  if (up !== undefined && up > 0 && ap >= up) {
    const base = valid.filter((i) => i < up && alts[i] - ground < 40).pop();
    if (base !== undefined) {
      const k = Math.min(ap, up + 30), rate = k > up ? (alts[k] - alts[up]) / ((times[k] - times[up]) / 1000) : null;
      const back = rate > 0.5 ? times[up] - ((alts[up] - ground) / rate) * 1000 : times[base];
      const t = Math.min(times[up], Math.max(times[base], back));
      out.launch = { t, t0: times[base], t1: times[up], lastGround: base, firstAir: up, groundM: ground, rate };
      out.groundM = ground;
    }
  }
  // estallido: tras el maximo, caida brusca y sostenida
  if (ap < n - 1) {
    let hit = null;
    for (let i = ap + 1; i < n && times[i] - times[ap] <= RULES.burstWindowMs; i++) {
      const drop = alts[ap] - alts[i], rate = -drop / ((times[i] - times[ap]) / 1000);
      if (drop >= RULES.burstDropM && rate <= RULES.burstRate) { hit = { i, rate }; break; }
    }
    if (hit) {
      let first = ap + 1; while (first < hit.i && !(alts[first] < alts[ap])) first++;
      const climbed = ap >= 3 && alts[ap] - alts[Math.max(0, ap - 6)] > 0;
      if (climbed) out.burst = { t: (times[ap] + times[first]) / 2, t0: times[ap], t1: times[first], altM: alts[ap], iBefore: ap, iAfter: first, rate: hit.rate };
    }
  }
  const lands = f.landingIndex;
  if (out.burst) {
    const eq = equivalentSpeeds(times, alts, out.burst.iAfter).filter((s) => (lands == null || s.i < lands) && s.v > 0);
    if (eq.length >= 6) {
      // cambio sostenido: medianas de los 90 s anteriores y posteriores a cada punto
      let change = null;
      for (let k = 3; k < eq.length - 3; k++) {
        const before = eq.filter((s) => s.t < eq[k].t && eq[k].t - s.t <= 90000).map((s) => s.eq), after = eq.filter((s) => s.t >= eq[k].t && s.t - eq[k].t <= 90000).map((s) => s.eq);
        if (before.length < 3 || after.length < 3) continue; const b = median(before), a = median(after);
        if (b > RULES.chuteMaxEq && a <= RULES.chuteMaxEq && a / b <= RULES.changeRatio && (!change || a / b < change.ratio)) change = { k, ratio: a / b, before: b, after: a };
      }
      if (change) {
        const s = eq[change.k]; out.chute = { status: "cambio", t0: eq[change.k - 1].tEnd, t1: s.tEnd, openFrom: eq[change.k - 1].tEnd, openTo: s.tEnd + 4000, eq: change.after, eqBefore: change.before };
      } else {
        // sin cambio: ¿el regimen es compatible con paracaidas desde que la caida se estabiliza?
        const steady = median(eq.slice(Math.floor(eq.length * 0.2)).map((s) => s.eq));
        const k = eq.findIndex((s, j) => Math.abs(s.eq - steady) <= 0.25 * steady && eq.slice(j, j + 3).every((x) => Math.abs(x.eq - steady) <= 0.35 * steady));
        const stableT = k >= 0 ? eq[k].tEnd : out.burst.t1 + RULES.openingFallbackMs;
        if (steady <= RULES.chuteMaxEq) out.chute = { status: "regimen", t0: null, t1: null, openFrom: out.burst.t1, openTo: Math.min(Math.max(stableT, out.burst.t1 + 8000), out.burst.t1 + 60000), eq: steady, stableFrom: stableT };
        else out.chute = { status: "sin-evidencia", t0: null, t1: null, openFrom: null, openTo: null, eq: steady };
      }
    } else out.chute = { status: "sin-datos", t0: null, t1: null, openFrom: out.burst.t1, openTo: out.burst.t1 + RULES.openingFallbackMs, eq: null };
  }
  if (lands != null) {
    const g = median(alts.slice(lands).filter(Number.isFinite)); const prev = lands - 1; let touchdown = null;
    if (prev > ap) {
      let j = prev; while (j > ap + 1 && times[prev] - times[j] < 90000) j--;
      const rate = (alts[j] - alts[prev]) / ((times[prev] - times[j]) / 1000);
      if (rate > 1 && times[lands] - times[prev] > 60000) touchdown = Math.min(times[lands], times[prev] + (Math.max(0, alts[prev] - g) / rate) * 1000);
    }
    out.landing = { i: lands, t: times[lands], groundM: g, lastAirIndex: prev, lastAirT: times[prev], touchdownEst: touchdown };
  }
  return out;
}

export const BURST_SHOW_MS = 9000; // duracion (tiempo del vuelo) de la dispersion ilustrativa de los restos

const smooth = (u) => { const x = Math.min(1, Math.max(0, u)); return x * x * (3 - 2 * x); };

/**
 * Composicion que corresponde al instante t. stage: ground | ascent | burst | opening | descent | landed | unknown.
 * open: apertura del paracaidas (0 recogido, 1 desplegado). burst: avance de la rotura (0..1) o null. certainty: como se sabe.
 */
export function stageAt(a, t, altM) {
  const h0 = a.groundM ?? 0;
  const d = envelopeDiameter(Number.isFinite(altM) ? altM : h0, h0);
  if (!a.apogee) return { stage: "unknown", envelope: d, open: 0, burst: null, certainty: "sin altitudes suficientes: representación genérica" };
  if (a.landing && t >= a.landing.t) return { stage: "landed", envelope: 0, open: 0, burst: null, certainty: "aterrizaje inferido (posiciones sin variación)" };
  if (a.launch && t < a.launch.t) return { stage: "ground", envelope: envelopeDiameter(h0, h0), open: 0, burst: null, certainty: "antes del lanzamiento (estimado)" };
  const b = a.burst;
  if (b && t >= b.t) {
    const c = a.chute, p = (t - b.t) / BURST_SHOW_MS, burst = p < 1 ? p : null;
    let open = 0, stage = "descent", certainty = "";
    if (c && c.openFrom != null) {
      open = smooth((t - c.openFrom) / Math.max(1, c.openTo - c.openFrom));
      if (open < 1) stage = "opening";
      certainty = c.status === "cambio" ? "apertura acotada por un cambio de velocidad; la animación es ilustrativa" : "instante de apertura no identificable: animación ilustrativa";
    } else certainty = "sin evidencia de un paracaídas efectivo";
    if (burst != null) stage = "burst";
    return { stage, envelope: envelopeDiameter(b.altM, h0), open, burst, certainty };
  }
  if (!b && t > a.apogee.t && a.apogee.i < a.lastIndex) return { stage: "ascent", envelope: d, open: 0, burst: null, certainty: "descenso sin evidencia de estallido" };
  return { stage: "ascent", envelope: d, open: 0, burst: null, certainty: "tamaño estimado por presión y temperatura estándar" };
}

export const STAGE_TEXT = { ground: "En tierra", ascent: "Ascenso", burst: "Estallido (estimado)", opening: "Apertura del paracaídas (ilustrativa)", descent: "Descenso", landed: "En tierra (aterrizaje inferido)", unknown: "Fase no determinable" };

/** Viento estimado en el instante i: el globo deriva con el aire, asi que su desplazamiento horizontal en ±45 s lo aproxima. {kmh, fromDeg} o null. */
export function driftWind(obs, i, halfMs = 45000) {
  const t = obs[i] && obs[i].t; if (t === undefined) return null; let a = i, b = i;
  while (a > 0 && t - obs[a - 1].t <= halfMs) a--; while (b < obs.length - 1 && obs[b + 1].t - t <= halfMs) b++;
  const dt = (obs[b].t - obs[a].t) / 1000; if (dt < 20) return null; const D = Math.PI / 180;
  const e = (obs[b].lon - obs[a].lon) * 111320 * Math.cos(obs[a].lat * D), nn = (obs[b].lat - obs[a].lat) * 111320;
  const kmh = (Math.hypot(e, nn) / dt) * 3.6; return { kmh, fromDeg: kmh < 2 ? null : (Math.atan2(-e, -nn) / D + 360) % 360, spanS: dt };
}
