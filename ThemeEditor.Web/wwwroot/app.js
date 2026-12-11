"use strict";

const $ = (id) => document.getElementById(id);

const state = {
  editing: false,           // the server has a password set
  password: sessionStorage.getItem("lcd4linux.password"),
  activeTheme: null,
  themes: [],
};

// ---------------------------------------------------------------------------
// Server calls
// ---------------------------------------------------------------------------

function authHeaders() {
  return state.password ? { Authorization: "Basic " + btoa(unescape(encodeURIComponent(":" + state.password))) } : {};
}

async function api(path, { method = "GET", body, text = false } = {}) {
  const headers = authHeaders();
  if (body !== undefined) headers["Content-Type"] = "application/json";
  const response = await fetch("api" + path, {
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
    throw new Error(detail);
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
  const status = await api("/status");
  state.editing = status.editing;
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

  updateEditControls();
  markActiveTheme();
}

function refreshActivePreview() {
  $("activePreview").src = `api/active/preview.png?level=${level()}&t=${Date.now()}`;
}

function updateEditControls() {
  const signedIn = state.editing && !!state.password;
  for (const el of document.querySelectorAll("[data-edit]")) el.disabled = !signedIn;
  $("signIn").hidden = !state.editing;
  $("signIn").textContent = state.password ? "Sign out" : "Sign in";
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
  if (!confirm(`Apply ${name}? The current config is backed up first if it differs.`)) return;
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
  const text = await api("/active/source", { text: true });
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
  const lines = await api("/daemon/log");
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

function wire() {
  $("signIn").addEventListener("click", openSignIn);
  $("signInForm").addEventListener("submit", signIn);
  $("cancelSignIn").addEventListener("click", () => $("signInDialog").close());
  $("openEditor").addEventListener("click", () => { location.href = "editor.html"; });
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
