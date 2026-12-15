// Funciones puras de seguimiento de globos (sin Cesium, probables en Node). Criterios tomados de PICHON-IV-3D (phases.js, derived.js, physics.js) y adaptados a muestras de cadencia irregular.
// Nunca se inventan ni se interpolan datos: lo que no se puede determinar vale null.

export const ASCENT = { windowSamples: 4, minTotalGainM: 100 };       // como phases.js: ganancia sostenida, no ruido de GPS en tierra
export const DESCENT_CONFIRM_M = 500;                                  // el descenso se confirma cuando la altitud cae al menos esto desde el máximo
export const LANDING = { lastSamples: 6, maxSpreadM: 15 };            // aterrizaje probable: ultimas muestras sin variacion vertical apreciable

/** Velocidad vertical DERIVADA (m/s) entre muestras consecutivas: (alt[i] - alt[i-1]) / dt. null en la primera o si dt <= 0 (derived.js). */
export function verticalSpeeds(times, alts) {
  return times.map((t, i) => {
    if (i === 0) return null; const dt = (t - times[i - 1]) / 1000; if (!(dt > 0) || !Number.isFinite(alts[i]) || !Number.isFinite(alts[i - 1])) return null;
    return (alts[i] - alts[i - 1]) / dt;
  });
}

/**
 * Fases del vuelo a partir de la altitud recibida.
 * @returns {{liftoffIndex:number|null, apogeeIndex:number|null, apogeeAltM:number|null, descentConfirmed:boolean, landingIndex:number|null, phaseOf:(i:number)=>string}}
 *  phase: "ground" (antes de la liberacion), "ascent", "descent", "landed" (aterrizaje probable). Sin altitudes validas: todo null y phase "unknown".
 */
export function detectFlight(times, alts) {
  const n = times.length; const ok = alts.map((a) => Number.isFinite(a));
  const none = { liftoffIndex: null, apogeeIndex: null, apogeeAltM: null, descentConfirmed: false, landingIndex: null, phaseOf: () => "unknown" };
  if (n < 2 || ok.filter(Boolean).length < 2) return none;
  let apogee = -1; for (let i = 0; i < n; i++) if (ok[i] && (apogee < 0 || alts[i] > alts[apogee])) apogee = i;
  let liftoff = null;
  for (let i = 0; i + ASCENT.windowSamples < n; i++) {
    const j = i + ASCENT.windowSamples; if (!ok[i] || !ok[j]) continue;
    if (alts[j] - alts[i] >= ASCENT.minTotalGainM && alts[i + 1] > alts[i]) { liftoff = i; break; }
  }
  const last = alts.reduce((m, a, i) => (ok[i] ? i : m), -1);
  const descentConfirmed = apogee >= 0 && last > apogee && alts[apogee] - alts[last] >= DESCENT_CONFIRM_M;
  let landing = null;
  if (descentConfirmed && n >= LANDING.lastSamples) {
    const tail = alts.slice(n - LANDING.lastSamples).filter(Number.isFinite);
    if (tail.length === LANDING.lastSamples && Math.max(...tail) - Math.min(...tail) <= LANDING.maxSpreadM) {
      landing = n - LANDING.lastSamples; while (landing > apogee + 1 && Number.isFinite(alts[landing - 1]) && Math.abs(alts[landing - 1] - alts[n - 1]) <= LANDING.maxSpreadM) landing--;
    }
  }
  const phaseOf = (i) => {
    if (i < 0 || i >= n) return "unknown";
    if (liftoff != null && i < liftoff) return "ground";
    if (landing != null && i >= landing) return "landed";
    if (descentConfirmed && i > apogee) return "descent";
    return "ascent";
  };
  return { liftoffIndex: liftoff, apogeeIndex: apogee, apogeeAltM: alts[apogee], descentConfirmed, landingIndex: landing, phaseOf };
}

export const PHASE_TEXT = { ground: "En tierra (antes de la liberación)", ascent: "Ascenso", descent: "Descenso", landed: "Aterrizaje probable (sin variación vertical)", unknown: "Fase no determinable" };

/** Distancia horizontal en km (haversine). */
export function haversineKm(la1, lo1, la2, lo2) {
  const r = Math.PI / 180, dLa = (la2 - la1) * r, dLo = (lo2 - lo1) * r, a = Math.sin(dLa / 2) ** 2 + Math.cos(la1 * r) * Math.cos(la2 * r) * Math.sin(dLo / 2) ** 2;
  return 2 * 6371.0088 * Math.asin(Math.min(1, Math.sqrt(a)));
}
