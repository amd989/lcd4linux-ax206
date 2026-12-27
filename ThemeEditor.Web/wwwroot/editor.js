"use strict";

// The browser editor for the live config. The server keeps no state: every
// change sends the current text plus the steps to apply, and the reply holds
// the new text, a rendered frame and the widgets. Undo and redo are a stack
// of texts kept here.

const $ = (id) => document.getElementById(id);

// The display being edited; empty for the first one.
const display = new URLSearchParams(location.search).get("display") || "";

const S = {
  password: sessionStorage.getItem("lcd4linux.password"),
  text: null,               // config being edited
  saved: null,              // text as last loaded or saved
  history: [],              // texts before each change, for undo
  future: [],               // texts undone, for redo
  data: null,               // last reply from /api/editor/edit
  selection: new Set(),     // placement indexes
  zoom: "fit",
  queue: Promise.resolve(), // one server call at a time, in order
  gesture: null,
  files: { fonts: [], images: [] },
};

// ---------------------------------------------------------------------------
// Server calls
// ---------------------------------------------------------------------------

function authHeaders() {
  return S.password ? { Authorization: "Basic " + btoa(unescape(encodeURIComponent(":" + S.password))) } : {};
}

async function api(path, { method = "GET", body, text = false } = {}) {
  const headers = authHeaders();
  if (body !== undefined) headers["Content-Type"] = "application/json";
  const response = await fetch("api" + path + (display ? "?display=" + encodeURIComponent(display) : ""), {
    method, headers, cache: "no-store",
    body: body === undefined ? undefined : JSON.stringify(body),
  });
  if (response.status === 401) throw new Error("Your sign-in has expired. Sign in again on the Themes page.");
  if (!response.ok) {
    let detail = response.status === 404 ? "Not found." : response.statusText;
    try {
      const problem = await response.json();
      detail = problem.detail || problem.title || detail;
    } catch { /* no JSON body */ }
    const error = new Error(detail);
    error.status = response.status;
    throw error;
  }
  if (response.status === 204) return null;
  return text ? response.text() : response.json();
}

/** Queues a change. Steps go to the server with the current text; an empty list just re-renders. */
function edit(ops, { record = true } = {}) {
  S.queue = S.queue
    .then(async () => {
      const before = S.text;
      const result = await api("/editor/edit", { method: "POST", body: { text: before, level: level(), ops } });
      if (record && result.text !== before) {
        S.history.push(before);
        S.future = [];
      }
      S.text = result.text;
      S.data = result;
      if (result.select) S.selection = new Set(result.select);
      S.selection = new Set([...S.selection].filter((i) => i < result.placements.length));
    })
    .catch((error) => say(error.message, true))
    .then(renderAll);
  return S.queue;
}

function undo() {
  S.queue = S.queue.then(() => {
    if (!S.history.length) return;
    S.future.push(S.text);
    S.text = S.history.pop();
  });
  edit([], { record: false });
}

function redo() {
  S.queue = S.queue.then(() => {
    if (!S.future.length) return;
    S.history.push(S.text);
    S.text = S.future.pop();
  });
  edit([], { record: false });
}

function save(restart) {
  S.queue = S.queue.then(async () => {
    try {
      const result = await api("/active/source", { method: "PUT", body: { text: S.text, restart } });
      S.saved = S.text;
      if (restart && result.restart) say(`Saved. ${result.restart.message}`, !result.restart.ok);
      else say("Saved.");
    } catch (error) {
      say(error.message, true);
    }
    updateState();
  });
}

// ---------------------------------------------------------------------------
// Helpers
// ---------------------------------------------------------------------------

let messageTimer;
function say(text, isError = false) {
  const el = $("message");
  el.textContent = text;
  el.classList.toggle("error", isError);
  el.hidden = false;
  clearTimeout(messageTimer);
  if (!isError) messageTimer = setTimeout(() => { el.hidden = true; }, 5000);
}

function el(tag, props = {}, ...children) {
  const node = document.createElement(tag);
  for (const [key, value] of Object.entries(props)) {
    if (key === "class") node.className = value;
    else if (key === "dataset") Object.assign(node.dataset, value);
    else if (key.startsWith("on")) node.addEventListener(key.slice(2), value);
    else if (value !== undefined && value !== null && value !== false) node[key] = value;
  }
  node.append(...children.filter((c) => c !== null && c !== undefined));
  return node;
}

const level = () => Number($("level").value);

const unquote = (v) => (v.length >= 2 && (v[0] === "'" || v[0] === '"') && v.at(-1) === v[0] ? v.slice(1, -1) : v);
const quote = (v) => `'${v}'`;

function zoom() {
  if (!S.data) return 1;
  if (S.zoom !== "fit") return Number(S.zoom);
  const wrap = $("stageWrap");
  const fit = Math.min((wrap.clientWidth - 48) / S.data.width, (wrap.clientHeight - 48) / S.data.height);
  return Math.max(0.5, Math.floor(fit * 4) / 4);
}

const placement = (i) => S.data?.placements[i];
const widgetNamed = (name) => {
  const matches = S.data.widgets.filter((w) => w.name.toLowerCase() === name.toLowerCase());
  return matches.at(-1); // lcd4linux uses the last definition
};

/** Selected placements that can move: everything but full screen backgrounds. */
function movable() {
  return [...S.selection].map(placement).filter((p) => p && !p.background);
}

const boxOf = (p) => ({ left: p.left, top: p.top, width: p.width, height: p.height });

function union(boxes) {
  const left = Math.min(...boxes.map((b) => b.left)), top = Math.min(...boxes.map((b) => b.top));
  const right = Math.max(...boxes.map((b) => b.left + b.width)), bottom = Math.max(...boxes.map((b) => b.top + b.height));
  return { left, top, width: right - left, height: bottom - top };
}

/** Boxes other widgets snap to. */
function snapTargets(exclude) {
  return S.data.placements
    .filter((p) => !exclude.has(p.index) && !p.background && p.width > 0 && p.height > 0)
    .map(boxOf);
}

// ---------------------------------------------------------------------------
// Rendering
// ---------------------------------------------------------------------------

function renderAll() {
  if (!S.data) return;
  renderStage();
  renderList();
  renderProps();
  updateState();
}

function updateState() {
  const dirty = S.text !== S.saved;
  $("docState").textContent = dirty ? "Unsaved changes" : "Saved";
  $("undo").disabled = !S.history.length;
  $("redo").disabled = !S.future.length;
  $("save").disabled = !dirty;
  const count = movable().length;
  for (const button of document.querySelectorAll("[data-needs]"))
    button.disabled = count < Number(button.dataset.needs);
}

function place(node, left, top, width, height, z) {
  node.style.left = left * z + "px";
  node.style.top = top * z + "px";
  node.style.width = Math.max(width, 0) * z + "px";
  node.style.height = Math.max(height, 0) * z + "px";
}

function renderStage() {
  const d = S.data, z = zoom();
  const stage = $("stage"), frame = $("frame");
  stage.style.width = d.width * z + "px";
  stage.style.height = d.height * z + "px";
  frame.style.width = d.width * z + "px";
  frame.style.height = d.height * z + "px";
  if (frame.src !== d.image) frame.src = d.image;

  const single = S.selection.size === 1;
  const boxes = d.placements.map((p) => {
    const selected = S.selection.has(p.index);
    const box = el("div", {
      class: "box" + (selected ? " selected" : "") + (p.background ? " locked" : "") + (p.warning ? " warning" : ""),
      dataset: { index: p.index },
      title: `${p.widget} (${p.className})` + (p.warning ? `\n${p.warning}` : ""),
    });
    place(box, p.left, p.top, p.width, p.height, z);
    // lcd4linux draws layer 0 on top; later entries win inside a layer.
    box.style.zIndex = String((d.layers - p.layer) * 1000 + p.index);
    if (single && selected && p.canResize && !p.background)
      box.append(el("div", { class: "handle e" }), el("div", { class: "handle s" }), el("div", { class: "handle se" }));
    return box;
  });
  $("overlay").replaceChildren(...boxes);
  drawGuides([]);
}

function drawGuides(guides) {
  const svg = $("guides"), z = zoom();
  svg.setAttribute("width", S.data.width * z);
  svg.setAttribute("height", S.data.height * z);
  svg.replaceChildren(...guides.map((g) => {
    const line = document.createElementNS("http://www.w3.org/2000/svg", "line");
    // Half a pixel in so a one pixel line sits on the pixel grid at any zoom.
    const at = Math.round(g.position * z) + 0.5;
    if (g.vertical) {
      line.setAttribute("x1", at); line.setAttribute("x2", at);
      line.setAttribute("y1", g.from * z); line.setAttribute("y2", g.to * z);
    } else {
      line.setAttribute("y1", at); line.setAttribute("y2", at);
      line.setAttribute("x1", g.from * z); line.setAttribute("x2", g.to * z);
    }
    return line;
  }));
}

function select(index, additive) {
  if (additive) {
    if (S.selection.has(index)) S.selection.delete(index);
    else S.selection.add(index);
  } else {
    S.selection = new Set([index]);
  }
  renderAll();
}

function renderList() {
  const d = S.data;
  const query = $("filter").value.trim().toLowerCase();
  const groups = [];
  for (let layer = 0; layer < d.layers; layer++) {
    const items = d.placements.filter((p) => p.layer === layer && (!query || p.widget.toLowerCase().includes(query)));
    if (!items.length) continue;
    groups.push(el("h3", { textContent: layer === 0 ? "Layer 0 (top)" : `Layer ${layer}` }));
    groups.push(el("ul", { class: "list" }, ...items.map((p) => el("li", {
      class: (S.selection.has(p.index) ? "selected" : "") + (p.warning ? " warn" : ""),
      title: p.warning ?? "",
      onclick: (e) => select(p.index, e.shiftKey || e.ctrlKey || e.metaKey),
    }, el("span", { class: "name", textContent: p.widget }),
       el("span", { class: "cls", textContent: p.background ? "background" : p.className })))));
  }
  $("layers").replaceChildren(...groups);

  const unplaced = d.widgets.filter((w) => !w.placed && (!query || w.name.toLowerCase().includes(query)));
  $("unplacedTitle").hidden = !unplaced.length;
  $("unplaced").replaceChildren(...unplaced.map((w) => el("li", { title: "Defined but not in the layout" },
    el("span", { class: "name", textContent: w.name }),
    el("span", { class: "cls", textContent: w.className }),
    el("button", {
      type: "button", textContent: "Place",
      onclick: () => edit([{ op: "place", widget: w.name, layer: defaultLayer(), row: Math.max(1, Math.round(d.height / 2) - 10), col: Math.max(1, Math.round(d.width / 2) - 50) }]),
    }),
    el("button", { type: "button", textContent: "Delete", onclick: () => edit([{ op: "deleteWidget", widget: w.name }]) }))));
}

/** The layer new widgets go on: the selected widget's, or the busiest one that isn't a background. */
function defaultLayer() {
  const selected = movable()[0];
  if (selected) return selected.layer;
  const counts = new Map();
  for (const p of S.data.placements) if (!p.background) counts.set(p.layer, (counts.get(p.layer) ?? 0) + 1);
  return [...counts.entries()].sort((a, b) => b[1] - a[1])[0]?.[0] ?? 1;
}

// ---------------------------------------------------------------------------
// Properties panel
// ---------------------------------------------------------------------------

function renderProps() {
  const panel = $("props");
  const focusKey = document.activeElement?.dataset?.focusKey;
  const d = S.data;

  if (S.selection.size !== 1) {
    const n = S.selection.size;
    panel.replaceChildren(
      el("h2", { textContent: n ? `${n} widgets selected` : `${d.width} x ${d.height} display` }),
      el("p", {
        class: "hint",
        textContent: n
          ? "Drag to move them together, or use the align and spacing tools."
          : `${d.placements.length} widgets placed. Click one to edit it, or drag across empty space to select several. Arrow keys nudge the selection (Shift for 10 pixels).`,
      }));
    return;
  }

  const p = placement([...S.selection][0]);
  const w = widgetNamed(p.widget);
  const commit = (ops) => edit(ops);
  const field = (label, input) => el("label", { class: "field" }, label, input);
  const number = (key, value, onCommit) => el("input", {
    type: "number", value, dataset: { focusKey: key },
    onchange: (e) => { const v = parseInt(e.target.value, 10); if (Number.isFinite(v)) onCommit(v); },
  });

  const layerSelect = el("select", {
    dataset: { focusKey: "@layer" },
    onchange: (e) => commit([{ op: "layer", index: p.index, layer: Number(e.target.value) }]),
  }, ...Array.from({ length: d.layers }, (_, i) => el("option", { value: i, textContent: String(i), selected: i === p.layer })));

  const children = [
    el("h2", { textContent: p.widget }),
    el("div", { class: "hint", textContent: p.background ? `${p.className}, full screen background (locked on the canvas)` : p.className }),
    p.warning ? el("p", { class: "warning", textContent: p.warning }) : null,
    el("div", { class: "grid2" },
      w ? field("Name", el("input", {
        type: "text", value: w.name, dataset: { focusKey: "@name" },
        onchange: (e) => commit([{ op: "rename", widget: w.name, name: e.target.value }]),
      })) : null,
      field("Layer", layerSelect),
      field("X (row)", number("@row", p.row, (v) => commit([{ op: "move", index: p.index, row: v, col: p.col }]))),
      field("Y (column)", number("@col", p.col, (v) => commit([{ op: "move", index: p.index, row: p.row, col: v }]))),
      p.canResize ? field("Width", number("@width", p.width, (v) => commit([{ op: "resize", index: p.index, width: v, height: p.height, changeWidth: true, changeHeight: false }]))) : null,
      p.canResize ? field("Height", number("@height", p.height, (v) => commit([{ op: "resize", index: p.index, width: p.width, height: v, changeWidth: false, changeHeight: true }]))) : null),
  ];

  if (!w) {
    children.push(el("p", { class: "warning", textContent: `There is no Widget ${p.widget} block. Delete the placement or add the widget.` }));
  } else {
    children.push(el("div", { class: "section" }, ...w.properties.map((prop) => propertyRow(w, prop))));
    const add = el("select", { ariaLabel: "Add a property" },
      el("option", { value: "", textContent: "Add property" }),
      ...w.missing.map((m) => el("option", { value: m.key, textContent: m.key, title: m.description })),
      el("option", { value: "*", textContent: "Other..." }));
    add.addEventListener("change", () => {
      let key = add.value;
      if (key === "*") key = prompt("Property name")?.trim() ?? "";
      if (key) commit([{ op: "addProperty", widget: w.name, key }]);
      add.value = "";
    });
    children.push(el("div", { class: "add" }, add));
  }

  panel.replaceChildren(...children.filter(Boolean));
  if (focusKey) panel.querySelector(`[data-focus-key="${CSS.escape(focusKey)}"]`)?.focus();
}

function propertyRow(widget, prop) {
  const set = (value) => {
    if (value !== prop.value) edit([{ op: "set", widget: widget.name, key: prop.key, value }]);
  };
  const focusKey = "prop:" + prop.key;
  let control;

  switch (prop.kind) {
    case "Class":
    case "Choice": {
      const current = unquote(prop.value).toLowerCase();
      control = el("select", { dataset: { focusKey }, onchange: (e) => set(quote(e.target.value)) },
        ...(prop.options ?? []).map((o) => el("option", { value: o.value, textContent: o.label, selected: o.value.toLowerCase() === current })));
      break;
    }
    case "Boolean":
      control = el("input", { type: "checkbox", checked: unquote(prop.value) === "1", dataset: { focusKey }, onchange: (e) => set(e.target.checked ? "1" : "0") });
      break;
    case "Color": {
      const hex = unquote(prop.value);
      const valid = /^[0-9a-f]{6}([0-9a-f]{2})?$/i.test(hex);
      const picker = el("input", {
        type: "color", value: valid ? "#" + hex.slice(0, 6) : "#ffffff", title: "Pick a color (keeps the alpha)",
        onchange: (e) => set(quote(e.target.value.slice(1) + (valid ? hex.slice(6) : ""))),
      });
      control = el("div", { class: "color" }, picker,
        el("input", { type: "text", value: prop.value, dataset: { focusKey }, onchange: (e) => set(e.target.value) }));
      break;
    }
    case "Font":
    case "ImageFile":
      control = el("input", {
        type: "text", value: unquote(prop.value), dataset: { focusKey },
        onchange: (e) => set(quote(e.target.value)),
      });
      control.setAttribute("list", prop.kind === "Font" ? "fontFiles" : "imageFiles");
      break;
    case "Expression":
      control = el("textarea", { value: prop.value, spellcheck: false, dataset: { focusKey }, onchange: (e) => set(e.target.value) });
      break;
    default:
      control = el("input", { type: "text", value: prop.value, spellcheck: false, dataset: { focusKey }, onchange: (e) => set(e.target.value) });
  }

  return el("div", { class: "prop" },
    el("span", { class: "key" + (prop.known ? "" : " unknown"), textContent: prop.key, title: prop.description }),
    control,
    prop.kind === "Class"
      ? el("span")
      : el("button", {
          type: "button", class: "remove", textContent: "Remove", title: `Remove ${prop.key}`,
          onclick: () => edit([{ op: "removeProperty", widget: widget.name, key: prop.key }]),
        }));
}

// ---------------------------------------------------------------------------
// Canvas gestures: drag, resize and box select
// ---------------------------------------------------------------------------

function displayPoint(e) {
  const r = $("frame").getBoundingClientRect(), z = zoom();
  return { x: (e.clientX - r.left) / z, y: (e.clientY - r.top) / z };
}

function boxElement(index) {
  return $("overlay").querySelector(`.box[data-index="${index}"]`);
}

function onPointerDown(e) {
  if (e.button !== 0 || !S.data) return;
  const wrap = $("stageWrap");
  // Leave the scroll bars alone.
  if (e.target === wrap && (e.offsetX >= wrap.clientWidth || e.offsetY >= wrap.clientHeight)) return;

  const point = displayPoint(e);
  const additive = e.shiftKey || e.ctrlKey || e.metaKey;
  const handle = e.target.closest(".handle");
  const boxNode = e.target.closest(".box");

  if (handle) {
    const p = placement(Number(handle.parentElement.dataset.index));
    S.gesture = {
      kind: "resize", start: point, placement: p, width: p.width, height: p.height,
      right: !handle.classList.contains("s"), bottom: !handle.classList.contains("e"),
    };
  } else if (boxNode) {
    const index = Number(boxNode.dataset.index);
    if (additive) {
      select(index, true);
      if (!S.selection.has(index)) return;
    } else if (!S.selection.has(index)) {
      select(index, false);
    }
    S.gesture = { kind: "drag", start: point, movers: movable(), clicked: index, additive, moved: false, dx: 0, dy: 0 };
  } else {
    S.gesture = { kind: "marquee", start: point, base: additive ? new Set(S.selection) : new Set() };
    if (!additive && S.selection.size) {
      S.selection.clear();
      renderAll();
    }
  }
  wrap.setPointerCapture(e.pointerId);
  e.preventDefault();
}

function onPointerMove(e) {
  const g = S.gesture;
  if (!g) return;
  const point = displayPoint(e), z = zoom(), d = S.data;
  let dx = Math.round(point.x - g.start.x), dy = Math.round(point.y - g.start.y);
  const snapping = $("snap").checked && !e.altKey;
  const threshold = 6 / z;

  if (g.kind === "drag") {
    if (!g.moved && dx === 0 && dy === 0) return;
    if (!g.movers.length) return;
    g.moved = true;
    let guides = [];
    if (snapping) {
      const moving = union(g.movers.map(boxOf));
      const r = Snap.move({ ...moving, left: moving.left + dx, top: moving.top + dy },
        snapTargets(new Set(g.movers.map((p) => p.index))), d.width, d.height, threshold);
      dx += r.dx; dy += r.dy; guides = r.guides;
    }
    g.dx = dx; g.dy = dy;
    for (const p of g.movers) {
      const node = boxElement(p.index);
      if (!node) continue;
      place(node, p.left + dx, p.top + dy, p.width, p.height, z);
      // Carry the widget's pixels along so you can see what you're placing.
      node.classList.add("dragging");
      node.style.backgroundImage = `url("${d.image}")`;
      node.style.backgroundSize = `${d.width * z}px ${d.height * z}px`;
      node.style.backgroundPosition = `${-p.left * z}px ${-p.top * z}px`;
    }
    drawGuides(guides);
  } else if (g.kind === "resize") {
    const p = g.placement;
    let box = { ...boxOf(p), width: Math.max(1, p.width + (g.right ? dx : 0)), height: Math.max(1, p.height + (g.bottom ? dy : 0)) };
    let guides = [];
    if (snapping) {
      const r = Snap.resize(box, g.right, g.bottom, snapTargets(new Set([p.index])), d.width, d.height, threshold);
      box = { ...box, width: r.width, height: r.height };
      guides = r.guides;
    }
    g.width = box.width; g.height = box.height;
    const node = boxElement(p.index);
    if (node) place(node, p.left, p.top, box.width, box.height, z);
    drawGuides(guides);
  } else {
    const left = Math.min(g.start.x, point.x), top = Math.min(g.start.y, point.y);
    const right = Math.max(g.start.x, point.x), bottom = Math.max(g.start.y, point.y);
    const marquee = $("marquee");
    marquee.hidden = false;
    place(marquee, left, top, right - left, bottom - top, z);
    g.selection = new Set(g.base);
    for (const p of d.placements)
      if (!p.background && p.left < right && p.left + p.width > left && p.top < bottom && p.top + p.height > top)
        g.selection.add(p.index);
    for (const node of $("overlay").children)
      node.classList.toggle("selected", g.selection.has(Number(node.dataset.index)));
  }
}

function onPointerUp() {
  const g = S.gesture;
  if (!g) return;
  S.gesture = null;
  $("marquee").hidden = true;
  drawGuides([]);

  if (g.kind === "drag") {
    if (g.moved && (g.dx || g.dy)) {
      edit(g.movers.map((p) => ({ op: "move", index: p.index, row: p.row + g.dy, col: p.col + g.dx })));
    } else if (!g.moved && !g.additive && S.selection.size > 1) {
      select(g.clicked, false);
    } else {
      renderAll();
    }
  } else if (g.kind === "resize") {
    const p = g.placement;
    if (g.width !== p.width || g.height !== p.height)
      edit([{ op: "resize", index: p.index, width: g.width, height: g.height, changeWidth: g.right, changeHeight: g.bottom }]);
    else renderAll();
  } else {
    if (g.selection) S.selection = g.selection;
    renderAll();
  }
}

// ---------------------------------------------------------------------------
// Toolbar and keyboard
// ---------------------------------------------------------------------------

function nudge(dx, dy) {
  const movers = movable();
  if (movers.length) edit(movers.map((p) => ({ op: "move", index: p.index, row: p.row + dy, col: p.col + dx })));
}

function onKey(e) {
  const mod = e.ctrlKey || e.metaKey;
  const key = e.key.toLowerCase();
  if (mod && key === "s") { e.preventDefault(); save(false); return; }
  if (e.target.closest("input, textarea, select")) return;
  if (!S.data) return;

  if (mod && key === "z" && !e.shiftKey) { e.preventDefault(); undo(); }
  else if (mod && (key === "y" || (key === "z" && e.shiftKey))) { e.preventDefault(); redo(); }
  else if (mod && key === "d") { e.preventDefault(); $("duplicate").click(); }
  else if (mod && key === "a") {
    e.preventDefault();
    S.selection = new Set(S.data.placements.filter((p) => !p.background).map((p) => p.index));
    renderAll();
  }
  else if (key === "delete" || key === "backspace") { e.preventDefault(); $("delete").click(); }
  else if (key === "escape") { S.selection.clear(); renderAll(); }
  else if (key.startsWith("arrow")) {
    e.preventDefault();
    const step = e.shiftKey ? 10 : 1;
    nudge(key === "arrowleft" ? -step : key === "arrowright" ? step : 0, key === "arrowup" ? -step : key === "arrowdown" ? step : 0);
  }
}

function wire() {
  const wrap = $("stageWrap");
  wrap.addEventListener("pointerdown", onPointerDown);
  wrap.addEventListener("pointermove", onPointerMove);
  wrap.addEventListener("pointerup", onPointerUp);
  wrap.addEventListener("pointercancel", onPointerUp);
  document.addEventListener("keydown", onKey);

  $("undo").addEventListener("click", undo);
  $("redo").addEventListener("click", redo);
  $("save").addEventListener("click", () => save(false));
  $("saveRestart").addEventListener("click", () => save(true));
  $("filter").addEventListener("input", renderList);
  $("duplicate").addEventListener("click", () => {
    const indexes = movable().map((p) => p.index);
    if (indexes.length) edit([{ op: "duplicate", indexes }]);
  });
  $("delete").addEventListener("click", () => {
    const indexes = movable().map((p) => p.index);
    if (indexes.length) edit([{ op: "delete", indexes }]);
  });
  for (const button of document.querySelectorAll("[data-align]"))
    button.addEventListener("click", () => edit([{ op: "align", indexes: movable().map((p) => p.index), mode: button.dataset.align }]));
  for (const button of document.querySelectorAll("[data-distribute]"))
    button.addEventListener("click", () => edit([{ op: "distribute", indexes: movable().map((p) => p.index), mode: button.dataset.distribute }]));

  $("addClass").addEventListener("change", (e) => {
    const className = e.target.value;
    e.target.value = "";
    if (!className || !S.data) return;
    edit([{
      op: "add", className, layer: defaultLayer(),
      row: Math.max(1, Math.round(S.data.height / 2) - 10), col: Math.max(1, Math.round(S.data.width / 2) - 50),
    }]);
  });

  $("zoom").addEventListener("change", (e) => { S.zoom = e.target.value; renderStage(); });
  window.addEventListener("resize", () => { if (S.data && S.zoom === "fit") renderStage(); });

  let levelTimer;
  $("level").addEventListener("input", () => {
    $("levelValue").textContent = level() + "%";
    clearTimeout(levelTimer);
    levelTimer = setTimeout(() => edit([], { record: false }), 200);
  });

  window.addEventListener("beforeunload", (e) => {
    if (S.text !== null && S.text !== S.saved) e.preventDefault();
  });
}

async function load() {
  if (!S.password) {
    say("Sign in on the Themes page first, then open the editor again.", true);
    return;
  }
  try {
    S.text = S.saved = await api("/active/source", { text: true });
  } catch (error) {
    say(error.status === 404 ? "There is no config yet. Apply a theme on the Themes page first." : error.message, true);
    return;
  }
  await edit([], { record: false });
  if (S.data) {
    $("addClass").append(...S.data.creatableClasses.map((c) => el("option", { value: c, textContent: c === "Truetype" ? "Text (Truetype)" : c })));
  }
  try {
    S.files = await api("/editor/files");
    $("fontFiles").replaceChildren(...S.files.fonts.map((f) => el("option", { value: f })));
    $("imageFiles").replaceChildren(...S.files.images.map((f) => el("option", { value: f })));
  } catch { /* suggestions are optional */ }
}

if (display) {
  $("back").href = "./?display=" + encodeURIComponent(display);
  $("displayName").textContent = display;
  $("displayName").hidden = false;
}
wire();
load();
