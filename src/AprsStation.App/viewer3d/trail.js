// Trayecto y observaciones del Visor 3D. Un solo camino de dibujo: lineas finas sin contorno (recorrido hecho pleno, el resto atenuado), interpolado en ambar discontinuo, intervalos sin datos en gris
// discontinuo. Ninguna linea ni punto atraviesa el cuerpo del movil: se recortan contra su rectangulo en pantalla. La densidad de puntos depende de la distancia (al acercarse reaparecen);
// la simplificacion es solo de dibujo: las observaciones originales no se modifican y siguen en la linea de tiempo.

/** Intervalo [u0,u1] del segmento a→b (pantalla) que cae dentro del rectangulo, o null (Liang-Barsky). */
export function insideSpan(a, b, r) {
  let u0 = 0, u1 = 1; const dx = b.x - a.x, dy = b.y - a.y;
  for (const [p, q] of [[-dx, a.x - r.l], [dx, r.r - a.x], [-dy, a.y - r.t], [dy, r.b - a.y]]) {
    if (p === 0) { if (q < 0) return null; continue; }
    const u = q / p; if (p < 0) { if (u > u1) return null; if (u > u0) u0 = u; } else { if (u < u0) return null; if (u < u1) u1 = u; }
  }
  return u1 > u0 ? [u0, u1] : null;
}

export function createTrail(Cesium, scene) {
  const lines = scene.primitives.add(new Cesium.PolylineCollection());
  const pool = []; let used = 0;
  const materials = new Map();
  // Con nubes: el mismo recorrido y los enlaces se repasan sobre la imagen, tenues, para que se lean tambien bajo la capa
  const sheet = document.createElement("canvas"); sheet.style.cssText = "position:absolute;left:0;top:0;width:100%;height:100%;pointer-events:none;display:none"; scene.canvas.parentNode.insertBefore(sheet, scene.canvas.nextSibling);
  let drawn = [], rect = null;
  function material(kind, rgb, alpha) {
    const key = kind + "|" + rgb.join(",") + "|" + alpha; let m = materials.get(key); if (m) return m;
    const color = new Cesium.Color(rgb[0] / 255, rgb[1] / 255, rgb[2] / 255, alpha);
    m = () => (kind === "dash" ? Cesium.Material.fromType("PolylineDash", { color, dashLength: 11 }) : Cesium.Material.fromType("Color", { color }));       // linea limpia, sin contorno oscuro
    materials.set(key, m); return m;
  }
  function emit(positions, kind, rgb, alpha, width) {
    if (positions.length < 2) return;
    let p = pool[used]; if (!p) { p = { line: lines.add({ show: false }), key: "" }; pool.push(p); } used++;
    const key = kind + "|" + rgb.join(",") + "|" + alpha; if (p.key !== key) { p.key = key; p.line.material = material(kind, rgb, alpha)(); }
    p.line.positions = positions; p.line.width = width; p.line.show = true;
  }

  const win = (p) => Cesium.SceneTransforms.worldToWindowCoordinates(scene, p);
  /**
   * runs: [{kind: "past"|"future"|"dash", rgb, alpha, width, pts: [Cartesian3]}]; clip: rectangulo del movil en pantalla o null.
   */
  const HALO = [6, 10, 18];
  function draw(runs, clip, visible, halo = true) {
    used = 0; drawn = visible ? runs : []; rect = clip;
    // Contraste: una pasada previa con un contorno oscuro, algo mas ancho, bajo cada tramo continuo (no bajo los discontinuos); las lineas de color por altitud quedan encima, sin cambiar su color.
    for (let pass = halo ? 0 : 1; pass < 2; pass++) if (visible) for (const run of runs) {
      if (pass === 0 && run.kind === "dash") continue;
      let cur = []; const flush = () => { if (pass === 0) emit(cur, "halo", HALO, Math.min(0.6, 0.62 * run.alpha), run.width + 2.4); else emit(cur, run.kind, run.rgb, run.alpha, run.width); cur = []; };
      let prevW = null;
      for (let i = 0; i < run.pts.length; i++) {
        const P = run.pts[i]; const w = clip ? win(P) : null;
        if (i === 0) { if (!(clip && w && w.x >= clip.l && w.x <= clip.r && w.y >= clip.t && w.y <= clip.b)) cur.push(P); prevW = w; continue; }
        const A = run.pts[i - 1]; const span = clip && w && prevW ? insideSpan(prevW, w, clip) : null; prevW = w;
        if (!span) { if (!cur.length) cur.push(A); cur.push(P); continue; }
        if (span[0] > 0) { if (!cur.length) cur.push(A); cur.push(Cesium.Cartesian3.lerp(A, P, span[0], new Cesium.Cartesian3())); }
        flush();
        if (span[1] < 1) { cur.push(Cesium.Cartesian3.lerp(A, P, span[1], new Cesium.Cartesian3()), P); }
      }
      flush();
    }
    for (let i = used; i < pool.length; i++) pool[i].line.show = false;
  }
  /** Repasa sobre la imagen los tramos dibujados y los enlaces [{a, b, color: [r, g, b], alpha, width}] mientras haya nubes. */
  function over(on, links = []) {
    sheet.style.display = on ? "block" : "none"; if (!on) return;
    const c = scene.canvas; if (sheet.width !== c.width || sheet.height !== c.height) { sheet.width = c.width; sheet.height = c.height; }
    const g = sheet.getContext("2d"), k = c.width / Math.max(1, c.clientWidth); g.setTransform(1, 0, 0, 1, 0, 0); g.clearRect(0, 0, sheet.width, sheet.height); g.setTransform(k, 0, 0, k, 0, 0); g.lineJoin = "round"; g.lineCap = "round";
    const globe = new Cesium.EllipsoidalOccluder(Cesium.Ellipsoid.WGS84, scene.camera.positionWC);
    const line = (pts, rgb, alpha, width, dash, clip) => {
      g.beginPath(); let pen = false;
      for (const P of pts) { const w = globe.isPointVisible(P) ? win(P) : null; if (!w || (clip && w.x >= clip.l && w.x <= clip.r && w.y >= clip.t && w.y <= clip.b)) { pen = false; continue; } if (pen) g.lineTo(w.x, w.y); else g.moveTo(w.x, w.y); pen = true; }
      g.setLineDash(dash ? [6, 5] : []); g.strokeStyle = "rgba(10,16,24," + 0.35 * alpha + ")"; g.lineWidth = width + 1.6; g.stroke(); g.strokeStyle = "rgba(" + rgb[0] + "," + rgb[1] + "," + rgb[2] + "," + alpha + ")"; g.lineWidth = width; g.stroke();
    };
    for (const r of drawn) if (r.pts.length > 1) line(r.pts, r.rgb, 0.72 * Math.max(0.55, r.alpha), r.width, r.kind === "dash", rect);
    for (const l of links) line([l.a, l.b], l.rgb, 0.6 * Math.max(0.5, l.alpha), l.width, false, null);
  }
  return { draw, over, count: () => used };
}
