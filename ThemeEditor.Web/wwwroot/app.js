"use strict";

const $ = (id) => document.getElementById(id);

const state = {
  editing: false,           // the server has a password set
  mcp: false,               // the server lets MCP clients make themes
  password: sessionStorage.getItem("lcd4linux.password"),
  display: new URLSearchParams(location.search).get("display") || "main",
  displays: [],            // name and USB port of each display
  connected: [],           // USB ports with a display on them
  activeTheme: null,
  themes: [],
};

// ---------------------------------------------------------------------------
// Server calls
// ---------------------------------------------------------------------------

function authHeaders() {
  return state.password ? { Authorization: "Basic " + btoa(unescape(encodeURIComponent(":" + state.password))) } : {};
}

/** The address of a server call about the chosen display. */
function apiUrl(path) {
  if (state.display === "main") return "api" + path;
  return "api" + path + (path.includes("?") ? "&" : "?") + "display=" + encodeURIComponent(state.display);
}

async function api(path, { method = "GET", body, text = false } = {}) {
  const headers = authHeaders();
  if (body !== undefined) headers["Content-Type"] = "application/json";
  const response = await fetch(apiUrl(path), {
    method,
    headers,
    body: body === undefined ? undefined : JSON.stringify(body),
    cache: "no-store",
  });

  if (response.status === 401) {
    forgetPassword();
    throw new Error("Sign in to do that.");
  }
  if (!response.ok) {
    let detail = response.statusText;
    try {
      const problem = await response.json();
      detail = problem.detail || problem.title || detail;
    } catch { /* not JSON */ }
    const error = new Error(detail);
    error.status = response.status;
    throw error;
  }
  if (response.status === 204) return null;
  return text ? response.text() : response.json();
}

// ---------------------------------------------------------------------------
// Messages
// ---------------------------------------------------------------------------

let messageTimer;
function say(text, isError = false) {
  const el = $("message");
  el.textContent = text;
  el.classList.toggle("error", isError);
  el.hidden = false;
  clearTimeout(messageTimer);
  if (!isError) messageTimer = setTimeout(() => { el.hidden = true; }, 6000);
}

async function attempt(action) {
  try {
    await action();
  } catch (error) {
    say(error.message, true);
  }
}

// ---------------------------------------------------------------------------
// Status and the live config
// ---------------------------------------------------------------------------

function level() {
  return $("level").value;
}

async function refreshStatus() {
  const asked = state.display;
  let status;
  try {
    status = await api("/status");
  } catch (error) {
    // The chosen display was removed somewhere else.
    if (error.status !== 404 || asked === "main" || asked !== state.display) throw error;
    return selectDisplay("main");
  }
  if (asked !== state.display) return; // another display was chosen meanwhile
  showDisplays(status);
  state.editing = status.editing;
  state.mcp = status.mcp;
  state.activeTheme = status.active.theme;

  $("version").textContent = status.version ? "v" + status.version.split("+")[0] : "";
  $("readOnly").hidden = status.editing;

  const daemon = $("daemon");
  daemon.textContent = status.daemon.message || (status.daemon.running ? "Running" : "lcd4linux");
  daemon.classList.toggle("ok", status.daemon.running === true);
  daemon.classList.toggle("bad", status.daemon.running === false);

  const active = status.active;
  if (!active.exists) {
    $("activeName").textContent = "";
  } else if (active.theme) {
    $("activeName").textContent = active.theme + (active.modified ? " (edited)" : "");
  } else {
    $("activeName").textContent = "Custom config";
  }
  $("noConfig").hidden = active.exists;
  $("activePreview").hidden = !active.exists;
  if (active.exists) refreshActivePreview();
  showOrientation(status.orientation);
  $("backlightRow").hidden = status.backlight === null;
  if (status.backlight !== null) $("backlight").value = status.backlight;

  updateEditControls();
  markActiveTheme();
}

function refreshActivePreview() {
  $("activePreview").src = apiUrl(`/active/preview.png?level=${level()}&t=${Date.now()}`);
}

const ORIENTATIONS = ["Landscape", "Portrait", "Landscape, upside down", "Portrait, upside down"];

/** Offers the two ways up that fit the theme; it is drawn for one shape. */
function showOrientation(orientation) {
  $("orientationRow").hidden = orientation === null;
  if (orientation === null) return;
  const picker = $("orientation");
  const fitting = [orientation % 2, orientation % 2 + 2];
  if (fitting.join() !== [...picker.options].map((o) => o.value).join())
    picker.replaceChildren(...fitting.map((value) => new Option(ORIENTATIONS[value], value)));
  picker.value = orientation;
}

/** Changes one setting of the display, named like its picker, and restarts it. */
async function setSetting(name, label) {
  try {
    // Saving the open text afterwards would undo this.
    if (!$("editor").hidden) throw new Error("Save or cancel your changes to the text first.");
    const result = await api("/active/" + name, { method: "PUT", body: { [name]: Number($(name).value) } });
    say(`${label} changed. ${result.restart.message}` + (result.backup ? ` Previous config saved as ${result.backup}.` : ""),
        !result.restart.ok);
  } finally {
    await refreshStatus(); // shows what the config has, also when it wasn't changed
  }
}

function updateEditControls() {
  const signedIn = state.editing && !!state.password;
  for (const el of document.querySelectorAll("[data-edit]")) el.disabled = !signedIn;
  $("signIn").hidden = !state.editing;
  $("signIn").textContent = state.password ? "Sign out" : "Sign in";
}

// ---------------------------------------------------------------------------
// Displays
// ---------------------------------------------------------------------------

function showDisplays(status) {
  state.displays = status.displays;
  state.connected = status.connected;
  const picker = $("display");
  const names = status.displays.map((d) => d.name);
  if (names.join() !== [...picker.options].map((o) => o.value).join())
    picker.replaceChildren(...names.map((name) => new Option(name, name)));
  picker.value = state.display;
  $("displayPicker").hidden = names.length < 2;
  $("addDisplay").hidden = !status.canAdd || !status.active.exists;
  $("removeDisplay").hidden = !status.canAdd || state.display === "main";
}

async function selectDisplay(name) {
  // An open config or log belongs to the display it was opened for.
  $("editor").hidden = true;
  $("logPanel").hidden = true;
  state.display = name;
  history.replaceState(null, "", name === "main" ? "./" : "?display=" + encodeURIComponent(name));
  await refreshStatus();
}

function isPhysicalPort(port) {
  return !!port && port.startsWith("usb:");
}

async function openAddDisplay() {
  await refreshStatus(); // which ports are connected right now
  const main = state.displays.find((d) => d.name === "main");
  const used = state.displays.map((d) => d.port);
  const free = state.connected.filter((port) => !used.includes(port));
  $("addError").hidden = true;
  $("newName").value = "";
  $("mainPort").value = "";
  $("mainPortRow").hidden = isPhysicalPort(main.port);
  $("newPort").value = isPhysicalPort(main.port) && free.length === 1 ? free[0] : "";
  $("usbPorts").replaceChildren(...free.map((port) => new Option(port, port)));
  $("connectedPorts").textContent = state.connected.length
    ? `Displays are connected to ${state.connected.join(", ")}. To find out which is which, unplug one and open this again.`
    : "No connected display was found.";
  $("newTheme").replaceChildren(...state.themes.map((t) => new Option(t.name, t.name)));
  $("newTheme").value = state.activeTheme || "SimpleBlue";
  $("addDialog").showModal();
}

async function addDisplay(event) {
  event.preventDefault();
  const name = $("newName").value;
  try {
    const result = await api("/displays", {
      method: "POST",
      body: { name, port: $("newPort").value.trim(), theme: $("newTheme").value, mainPort: $("mainPort").value.trim() || null },
    });
    $("addDialog").close();
    say(`Added ${name}. ${result.message}`, !result.ok);
    await selectDisplay(name);
  } catch (error) {
    $("addError").textContent = error.message;
    $("addError").hidden = false;
  }
}

async function removeDisplay() {
  const name = state.display;
  if (!confirm(`Remove the ${name} display? Its config is kept as a backup.`)) return;
  const result = await api("/displays/" + encodeURIComponent(name), { method: "DELETE" });
  say(`Removed ${name}. Its config is saved as ${result.backup}.`);
  await selectDisplay("main");
}

// ---------------------------------------------------------------------------
// Themes
// ---------------------------------------------------------------------------

async function loadThemes() {
  state.themes = await api("/themes");
  const list = $("themes");
  list.replaceChildren();
  const template = $("themeCard");
  for (const theme of state.themes) {
    const card = template.content.firstElementChild.cloneNode(true);
    card.dataset.name = theme.name;
    const img = card.querySelector("img");
    img.src = themePreviewUrl(theme.name);
    img.alt = "Preview of " + theme.name;
    card.querySelector(".name").textContent = theme.name;
    card.querySelector(".name").title = theme.file;
    card.querySelector(".apply").addEventListener("click", () => attempt(() => applyTheme(theme.name)));
    list.append(card);
  }
  markActiveTheme();
  filterThemes();
  updateEditControls();
}

function themePreviewUrl(name) {
  return `api/themes/${encodeURIComponent(name)}/preview.png?level=${level()}`;
}

function markActiveTheme() {
  for (const card of $("themes").children) {
    const active = card.dataset.name === state.activeTheme;
    card.classList.toggle("active", active);
    card.querySelector(".badge").hidden = !active;
  }
}

function filterThemes() {
  const query = $("filter").value.trim().toLowerCase();
  for (const card of $("themes").children)
    card.hidden = query !== "" && !card.dataset.name.toLowerCase().includes(query);
}

async function applyTheme(name) {
  const where = state.displays.length > 1 ? ` to the ${state.display} display` : "";
  if (!confirm(`Apply ${name}${where}? The current config is backed up first if it differs.`)) return;
  const result = await api("/active/apply", { method: "POST", body: { theme: name } });
  say(`Applied ${result.theme}. ${result.restart.message}` + (result.backup ? ` Previous config saved as ${result.backup}.` : ""),
      !result.restart.ok);
  $("editor").hidden = true;
  await refreshStatus();
}

// ---------------------------------------------------------------------------
// Editing the live config, restart and log
// ---------------------------------------------------------------------------

async function openEditor() {
  const asked = state.display;
  const text = await api("/active/source", { text: true });
  if (asked !== state.display) return;
  $("source").value = text;
  $("logPanel").hidden = true;
  $("editor").hidden = false;
  $("source").focus();
}

async function saveSource(restart) {
  const result = await api("/active/source", { method: "PUT", body: { text: $("source").value, restart } });
  say(restart && result.restart ? `Saved. ${result.restart.message}` : "Saved.", restart && result.restart && !result.restart.ok);
  if (restart) $("editor").hidden = true;
  await refreshStatus();
}

async function restartDaemon() {
  const result = await api("/daemon/restart", { method: "POST" });
  say(result.message, !result.ok);
  setTimeout(() => attempt(refreshStatus), 1500);
}

async function showLog() {
  const asked = state.display;
  const lines = await api("/daemon/log");
  if (asked !== state.display) return;
  $("log").textContent = lines.length ? lines.join("\n") : "Nothing yet.";
  $("editor").hidden = true;
  $("logPanel").hidden = false;
  $("log").scrollTop = $("log").scrollHeight;
}

// ---------------------------------------------------------------------------
// Signing in
// ---------------------------------------------------------------------------

function forgetPassword() {
  state.password = null;
  sessionStorage.removeItem("lcd4linux.password");
  updateEditControls();
}

function openSignIn() {
  if (state.password) {
    forgetPassword();
    $("editor").hidden = true;
    $("logPanel").hidden = true;
    return;
  }
  $("signInError").hidden = true;
  $("password").value = "";
  $("signInDialog").showModal();
}

async function signIn(event) {
  event.preventDefault();
  state.password = $("password").value;
  try {
    await api("/auth", { method: "POST" });
    sessionStorage.setItem("lcd4linux.password", state.password);
    $("signInDialog").close();
    updateEditControls();
  } catch (error) {
    state.password = null;
    $("signInError").textContent = error.message === "Sign in to do that." ? "Wrong password." : error.message;
    $("signInError").hidden = false;
  }
}

// ---------------------------------------------------------------------------
// Making themes with AI agents
// ---------------------------------------------------------------------------

function openAgents() {
  const address = new URL("mcp", location.href).href;
  $("agentsAddress").textContent = address;
  $("agentsCommand").textContent =
    `claude mcp add --scope user --transport http lcd4linux-themes ${address} --header "Authorization: Bearer <password>"`;
  $("agentsOn").hidden = !(state.mcp && state.editing);
  $("agentsOff").hidden = state.mcp;
  $("agentsPassword").hidden = state.editing;
  $("agentsDialog").showModal();
}

// ---------------------------------------------------------------------------

function wire() {
  $("openAgents").addEventListener("click", openAgents);
  $("closeAgents").addEventListener("click", () => $("agentsDialog").close());
  $("signIn").addEventListener("click", openSignIn);
  $("signInForm").addEventListener("submit", signIn);
  $("cancelSignIn").addEventListener("click", () => $("signInDialog").close());
  $("openEditor").addEventListener("click", () => {
    location.href = "editor.html" + (state.display === "main" ? "" : "?display=" + encodeURIComponent(state.display));
  });
  $("display").addEventListener("change", () => attempt(() => selectDisplay($("display").value)));
  $("addDisplay").addEventListener("click", () => attempt(openAddDisplay));
  $("addForm").addEventListener("submit", addDisplay);
  $("cancelAdd").addEventListener("click", () => $("addDialog").close());
  $("removeDisplay").addEventListener("click", () => attempt(removeDisplay));
  $("orientation").addEventListener("change", () => attempt(() => setSetting("orientation", "Orientation")));
  $("backlight").addEventListener("change", () => attempt(() => setSetting("backlight", "Backlight")));
  $("restart").addEventListener("click", () => attempt(restartDaemon));
  $("editConfig").addEventListener("click", () => attempt(openEditor));
  $("save").addEventListener("click", () => attempt(() => saveSource(true)));
  $("saveOnly").addEventListener("click", () => attempt(() => saveSource(false)));
  $("cancelEdit").addEventListener("click", () => { $("editor").hidden = true; });
  $("showLog").addEventListener("click", () => attempt(showLog));
  $("refreshLog").addEventListener("click", () => attempt(showLog));
  $("closeLog").addEventListener("click", () => { $("logPanel").hidden = true; });
  $("filter").addEventListener("input", filterThemes);
  $("activePreview").addEventListener("error", () => { $("activePreview").hidden = true; });

  let levelTimer;
  $("level").addEventListener("input", () => {
    $("levelValue").textContent = level() + "%";
    clearTimeout(levelTimer);
    levelTimer = setTimeout(() => {
      if (!$("activePreview").hidden) refreshActivePreview();
      for (const card of $("themes").children)
        card.querySelector("img").src = themePreviewUrl(card.dataset.name);
    }, 250);
  });

  // Tab inserts a tab in the config editor instead of leaving it.
  $("source").addEventListener("keydown", (event) => {
    if (event.key !== "Tab" || event.shiftKey) return;
    event.preventDefault();
    const box = event.target;
    box.setRangeText("\t", box.selectionStart, box.selectionEnd, "end");
  });
}

wire();
attempt(async () => {
  await refreshStatus();
  await loadThemes();
});
setInterval(() => attempt(refreshStatus), 15000);
