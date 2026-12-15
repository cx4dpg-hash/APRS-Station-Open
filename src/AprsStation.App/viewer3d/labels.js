// Rotulos del Visor 3D (mismo lenguaje que el mapa 2D: grafito discreto, texto blanco, color solo en un punto de estado). Son elementos HTML sobre la escena, unidos a su punto por una linea fina.
// La colocacion evita superposiciones: entre rotulos, con el modelo y con los paneles. Si un rotulo secundario no cabe, no se muestra (aparece al acercarse o al mover la camara).

const GAP = 6;
const hit = (a, b) => a.l < b.r && b.l < a.r && a.t < b.b && b.t < a.b;
const area = (a, b) => Math.max(0, Math.min(a.r, b.r) - Math.max(a.l, b.l)) * Math.max(0, Math.min(a.b, b.b) - Math.max(a.t, b.t));

export function createLabels(root) {
  const NS = "http://www.w3.org/2000/svg";
  const svg = document.createElementNS(NS, "svg"); svg.setAttribute("class", "leaders"); root.appendChild(svg);
  const nodes = new Map(); let shown = [];

  function make(id) {
    const box = document.createElement("div"); box.className = "tag3d"; const dot = document.createElement("i"), title = document.createElement("b"), sub = document.createElement("span"); box.append(dot, title, sub); root.appendChild(box);
    const line = document.createElementNS(NS, "line"), pin = document.createElementNS(NS, "circle"); pin.setAttribute("r", "2.2"); svg.append(line, pin);
    const n = { id, box, dot, title, sub, line, pin, sig: "", w: 0, h: 0, slot: -1 }; nodes.set(id, n); return n;
  }
  const hide = (n) => { n.box.style.visibility = "hidden"; n.line.style.display = "none"; n.pin.style.display = "none"; };
  const drop = (n) => { n.box.remove(); n.line.remove(); n.pin.remove(); nodes.delete(n.id); };

  /** Posiciones candidatas: alrededor del rectangulo del objeto (si lo tiene) o del punto. La primera libre gana; se conserva la anterior mientras siga libre (sin saltos). */
  function slots(it, w, h) {
    const x = it.x, y = it.y, r = it.rect;
    if (r) { const my = r.t + (r.b - r.t) * 0.12; return [[r.r + 22, my - h / 2], [r.l - w - 22, my - h / 2], [r.r + 22, r.b - h], [r.l - w - 22, r.b - h], [x - w / 2, r.t - h - 18], [x - w / 2, r.b + 18], [r.r + 90, my - h], [r.l - w - 90, my - h]]; }
    return [[x + 18, y - h - 12], [x - w - 18, y - h - 12], [x + 18, y + 12], [x - w - 18, y + 12], [x - w / 2, y - h - 28], [x - w / 2, y + 26], [x + 52, y - h - 40], [x - w - 52, y - h - 40]];
  }

  /** items: [{id, x, y, title, sub, tone, prio, rect?, must?}] en pixeles de la escena; obstacles: rectangulos {l,t,r,b} que no se deben tapar. */
  function frame(items, obstacles, W, H) {
    const seen = new Set(), placed = obstacles.slice(); shown = [];
    for (const it of items.slice().sort((a, b) => b.prio - a.prio)) {
      const n = nodes.get(it.id) || make(it.id); seen.add(it.id);
      const sig = it.title + "\u0001" + (it.sub || "") + "\u0001" + (it.tone || "");
      if (sig !== n.sig) { n.sig = sig; n.title.textContent = it.title; n.sub.textContent = it.sub || ""; n.sub.hidden = !it.sub; n.box.dataset.tone = it.tone || ""; n.box.classList.toggle("main", !!it.must); n.w = 0; }
      if (!n.w) { n.w = n.box.offsetWidth; n.h = n.box.offsetHeight; }
      const visible = Number.isFinite(it.x) && it.x > -40 && it.x < W + 40 && it.y > -40 && it.y < H + 40; if (!visible || !n.w) { hide(n); continue; }
      const cands = slots(it, n.w, n.h); const rectOf = (k) => { const [l, t] = cands[k]; return { l: l - GAP / 2, t: t - GAP / 2, r: l + n.w + GAP / 2, b: t + n.h + GAP / 2 }; };
      const inside = (r) => r.l >= 4 && r.t >= 4 && r.r <= W - 4 && r.b <= H - 4; const free = (r) => inside(r) && !placed.some((o) => hit(o, r));
      let slot = n.slot >= 0 && n.slot < cands.length && free(rectOf(n.slot)) ? n.slot : -1;
      for (let k = 0; slot < 0 && k < cands.length; k++) if (free(rectOf(k))) slot = k;
      if (slot < 0 && it.must) { let best = Infinity; cands.forEach((_, k) => { const r = rectOf(k); const cost = placed.reduce((s, o) => s + area(o, r), 0) + (inside(r) ? 0 : 1e6); if (cost < best) { best = cost; slot = k; } }); }
      if (slot < 0) { n.slot = -1; hide(n); continue; }
      n.slot = slot; const r = rectOf(slot), l = Math.round(r.l + GAP / 2), t = Math.round(r.t + GAP / 2); placed.push(r); shown.push({ id: it.id, l, t, r: l + n.w, b: t + n.h });
      n.box.style.visibility = "visible"; n.box.style.transform = "translate(" + l + "px," + t + "px)";
      const q = it.rect, px = it.x, py = it.y;
      const ex = Math.max(l, Math.min(l + n.w, px)), ey = Math.max(t, Math.min(t + n.h, py)); const far = !q && Math.hypot(ex - px, ey - py) > 7;                 // el rotulo del movil va pegado a su cuerpo: sin linea ni punto encima del modelo
      n.line.style.display = far ? "" : "none"; n.pin.style.display = far ? "" : "none";
      if (far) { n.line.setAttribute("x1", px); n.line.setAttribute("y1", py); n.line.setAttribute("x2", ex); n.line.setAttribute("y2", ey); n.pin.setAttribute("cx", px); n.pin.setAttribute("cy", py); }
    }
    for (const n of [...nodes.values()]) if (!seen.has(n.id)) drop(n);
  }
  return { frame, shown: () => shown.slice() };
}
