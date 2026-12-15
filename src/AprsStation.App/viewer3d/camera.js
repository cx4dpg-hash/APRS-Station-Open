// UNA SOLA camara para todos los modos del Visor 3D. El modo solo decide QUE se mira y desde que perspectiva inicial; los controles son siempre los mismos:
//   arrastrar (boton izquierdo)            girar alrededor del punto mirado e inclinar (incluso desde abajo, mirando hacia arriba)
//   arrastrar (boton derecho o central, o Mayus + izquierdo)   desplazar el punto mirado
//   rueda / pellizco                       acercar y alejar
//   doble clic o tecla R                   volver a la perspectiva predeterminada del modo
// Geometria: la camara esta a distancia D del punto mirado, con acimut `az` (desde el Norte, horario, medido desde el punto hacia la camara) y elevacion `el` (positiva: por encima).
// Limites: la elevacion no pasa por la vertical y la camara no entra en el terreno (se la sube a la holgura minima sin dejar de mirar el objeto).

const DEG = Math.PI / 180;
export const LIMITS = { elMin: -86 * DEG, elMax: 89.7 * DEG, distMin: 6, distMax: 4e7, clearanceM: 2 };
const BLEND_MS = 800;
const wrap = (a) => ((((a + Math.PI) % (2 * Math.PI)) + 2 * Math.PI) % (2 * Math.PI)) - Math.PI;
const clamp = (v, lo, hi) => Math.min(hi, Math.max(lo, v));

export function createCameraRig(Cesium, viewer) {
  const scene = viewer.scene, camera = viewer.camera, canvas = viewer.canvas;
  scene.screenSpaceCameraController.enableInputs = false;          // los controles de CesiumJS cambian de significado segun la altura: se sustituyen por estos, iguales siempre
  if (viewer.screenSpaceEventHandler) viewer.screenSpaceEventHandler.removeInputAction(Cesium.ScreenSpaceEventType.LEFT_DOUBLE_CLICK);
  const user = { az: 0, el: 0, zoom: 1, e: 0, n: 0, u: 0 };
  let base = null, blend = null, listener = null, active = false;
  const resetUser = () => Object.assign(user, { az: 0, el: 0, zoom: 1, e: 0, n: 0, u: 0 });

  const enu = new Cesium.Matrix4(), tgt = new Cesium.Cartesian3(), eye = new Cesium.Cartesian3(), loc = new Cesium.Cartesian3(), carto = new Cesium.Cartographic(), dir = new Cesium.Cartesian3(), upV = new Cesium.Cartesian3(), right = new Cesium.Cartesian3();
  let last = null; // ultima geometria aplicada

  /** b = {target: Cartesian3, az, el, dist} (perspectiva base del modo en este cuadro). */
  function apply(b) {
    base = b; active = true;
    const az = b.az + user.az, el = clamp(b.el + user.el, LIMITS.elMin, LIMITS.elMax), D = clamp(b.dist * user.zoom, LIMITS.distMin, LIMITS.distMax);
    Cesium.Transforms.eastNorthUpToFixedFrame(b.target, undefined, enu);
    Cesium.Cartesian3.fromElements(user.e, user.n, user.u, loc); Cesium.Matrix4.multiplyByPoint(enu, loc, tgt);
    Cesium.Transforms.eastNorthUpToFixedFrame(tgt, undefined, enu);
    Cesium.Cartesian3.fromElements(D * Math.cos(el) * Math.sin(az), D * Math.cos(el) * Math.cos(az), D * Math.sin(el), loc); Cesium.Matrix4.multiplyByPoint(enu, loc, eye);
    // nunca bajo el terreno
    Cesium.Cartographic.fromCartesian(eye, undefined, carto); const flat = scene.globe.terrainProvider instanceof Cesium.EllipsoidTerrainProvider, g = flat ? 0 : scene.globe.getHeight(carto);       // sin relieve el suelo es el elipsoide (la malla lejana de CesiumJS queda cientos de metros por debajo)
    const floor = (Number.isFinite(g) ? Math.max(g, -450) : 0) + LIMITS.clearanceM; let clipped = false;
    if (carto.height < floor) { clipped = true; Cesium.Cartesian3.fromRadians(carto.longitude, carto.latitude, floor, undefined, eye); }
    // direccion al punto mirado, con la vertical local como referencia (al mirar casi en vertical, el «arriba» de pantalla sale del acimut)
    Cesium.Cartesian3.normalize(Cesium.Cartesian3.subtract(tgt, eye, dir), dir);
    Cesium.Matrix4.multiplyByPointAsVector(enu, Cesium.Cartesian3.fromElements(-Math.cos(az), Math.sin(az), 0, loc), right);
    Cesium.Cartesian3.cross(right, dir, upV); Cesium.Cartesian3.normalize(upV, upV);
    if (!Cesium.Matrix4.equals(camera.transform, Cesium.Matrix4.IDENTITY)) camera.lookAtTransform(Cesium.Matrix4.IDENTITY);
    camera.setView({ destination: eye, orientation: { direction: dir, up: upV } });
    if (blend) {   // entrada suave desde la camara anterior
      const u = Math.min(1, (performance.now() - blend.at) / BLEND_MS), s = u * u * (3 - 2 * u);
      if (u >= 1) blend = null; else {
        const L = (x, y) => Cesium.Cartesian3.lerp(x, y, s, new Cesium.Cartesian3()), N = (v) => Cesium.Cartesian3.normalize(v, v);
        camera.setView({ destination: L(blend.pos, camera.positionWC), orientation: { direction: N(L(blend.dir, camera.directionWC)), up: N(L(blend.up, camera.upWC)) } });
      }
    }
    last = { az, el, dist: D, terrain: clipped, eyeHeight: Math.max(carto.height, floor), target: Cesium.Cartesian3.clone(tgt) };
    return last;
  }
  /** Prepara un cambio de modo: perspectiva limpia y, salvo `instant`, transicion desde la vista actual. */
  function enter(instant) {
    resetUser(); blend = instant || !active ? null : { at: performance.now(), pos: Cesium.Cartesian3.clone(camera.positionWC), dir: Cesium.Cartesian3.clone(camera.directionWC), up: Cesium.Cartesian3.clone(camera.upWC) };
  }
  function reset() { enter(false); if (listener) listener("reset"); }
  function rotate(dAz, dEl) { user.az = wrap(user.az + dAz); if (base) user.el = clamp(base.el + user.el + dEl, LIMITS.elMin, LIMITS.elMax) - base.el; blend = null; }
  function zoom(f) { if (!base) return; user.zoom = clamp(base.dist * user.zoom * f, LIMITS.distMin, LIMITS.distMax) / base.dist; blend = null; }
  /** Desplazamiento en pixeles: el contenido sigue al puntero sobre el plano horizontal (con vista casi horizontal, el arrastre vertical sube y baja el punto mirado). */
  function pan(dx, dy) {
    if (!last) return; const k = (2 * last.dist * Math.tan((camera.frustum.fovy || 1) / 2)) / Math.max(200, canvas.clientHeight), s = Math.sin(last.el);
    const rE = -Math.cos(last.az), rN = Math.sin(last.az);                        // derecha de pantalla
    const fE = -Math.sin(last.az), fN = -Math.cos(last.az);                       // adelante, en el suelo
    const along = (dy * k) / Math.max(0.35, Math.abs(s)), flat = Math.abs(s) >= 0.35;
    user.e += -rE * dx * k + (flat ? fE * along * Math.sign(s) : 0); user.n += -rN * dx * k + (flat ? fN * along * Math.sign(s) : 0); if (!flat) user.u += dy * k; blend = null;
  }
  function northUp() { if (base) user.az = wrap(Math.PI - base.az); blend = null; }

  // ------------------------------------------------------------------ entrada
  const ptr = new Map(); let pinch = 0;
  const span = () => { const [a, b] = [...ptr.values()]; return Math.hypot(a.x - b.x, a.y - b.y); };
  const mid = () => { const [a, b] = [...ptr.values()]; return { x: (a.x + b.x) / 2, y: (a.y + b.y) / 2 }; };
  let pinchMid = null;
  canvas.addEventListener("contextmenu", (e) => e.preventDefault());
  canvas.addEventListener("wheel", (e) => { e.preventDefault(); const px = e.deltaMode === 1 ? e.deltaY * 16 : e.deltaMode === 2 ? e.deltaY * 400 : e.deltaY; zoom(Math.exp(clamp(px, -1000, 1000) * 0.0012)); }, { passive: false });
  canvas.addEventListener("pointerdown", (e) => {
    if (e.button > 2) return; if (e.button === 1) e.preventDefault();
    ptr.set(e.pointerId, { x: e.clientX, y: e.clientY, pan: e.button !== 0 || e.shiftKey }); try { canvas.setPointerCapture(e.pointerId); } catch { /* liberado */ } if (ptr.size === 2) { pinch = span(); pinchMid = mid(); }
  });
  canvas.addEventListener("pointermove", (e) => {
    const prev = ptr.get(e.pointerId); if (!prev) return; if (e.pointerType === "mouse" && e.buttons === 0) { ptr.delete(e.pointerId); return; }
    const dx = e.clientX - prev.x, dy = e.clientY - prev.y; ptr.set(e.pointerId, { x: e.clientX, y: e.clientY, pan: prev.pan });
    if (ptr.size >= 2) { const s = span(), m = mid(); if (pinch > 0 && s > 0) zoom(pinch / s); if (pinchMid) pan(m.x - pinchMid.x, m.y - pinchMid.y); pinch = s; pinchMid = m; }
    else if (prev.pan) pan(dx, dy); else rotate(dx * 0.005, dy * 0.005);
  });
  const release = (e) => { ptr.delete(e.pointerId); pinch = ptr.size === 2 ? span() : 0; pinchMid = ptr.size === 2 ? mid() : null; };
  canvas.addEventListener("pointerup", release); canvas.addEventListener("pointercancel", release);
  canvas.addEventListener("dblclick", (e) => { e.preventDefault(); reset(); });

  return { apply, enter, reset, rotate, zoom, pan, northUp, user, current: () => last, onUser(f) { listener = f; } };
}
