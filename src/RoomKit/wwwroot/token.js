"use strict";

// The access token: kept in localStorage on this device, or, when localStorage is not usable (private mode), in
// memoryToken for the open page only. It is sent only as an Authorization: Bearer header on API calls (never in a
// URL). Without a token, or when the server refuses it, the token view replaces the data views.


const TokenTexts = {
  refused: "The token was refused. Enter the current token.",
  badHost: "This server doesn't accept this address yet. Set its tailnet name on the server, restart it, then reload.",
};

let tokenSaved = null;

// The token of the open page when localStorage refused it; never written anywhere else.
let memoryToken = "";

// The stored token, else the one kept in memory (also when localStorage throws on read).
function readToken() {
  try {
    const stored = localStorage.getItem(TokenKey);
    if (stored) {
      return stored;
    }
  } catch {
    // Storage off (private mode): fall back to the token kept in memory.
  }
  return memoryToken;
}

// Stores the token in localStorage and drops any token kept in memory. When localStorage throws (private mode), the
// token is kept in memoryToken instead, so it works until the page is closed.
function storeToken(token) {
  try {
    localStorage.setItem(TokenKey, token);
    memoryToken = "";
  } catch {
    memoryToken = token;
  }
}

// Clears the token kept in memory, then removes the stored one; a localStorage that throws has nothing stored.
function forgetToken() {
  memoryToken = "";
  try {
    localStorage.removeItem(TokenKey);
  } catch {
    // Storage off: nothing was stored.
  }
}

function hasToken() {
  return readToken() !== "";
}

function tokenViewShown() {
  return !document.getElementById("token").hidden;
}

// Hides every other view, the header and the tab bar, and shows the token form; refused adds the fixed refusal text.
// A second call while the view is shown (several requests refused at once) keeps what the user is typing.
function showTokenView(refused) {
  const note = document.getElementById("token-refused");
  if (refused) {
    note.textContent = TokenTexts.refused;
    note.hidden = false;
  }
  if (tokenViewShown()) {
    return;
  }
  if (!refused) {
    note.textContent = "";
    note.hidden = true;
  }
  for (const main of document.querySelectorAll("main")) {
    main.hidden = main.id !== "token";
  }
  document.getElementById("top").hidden = true;
  document.querySelector(".tab-bar").hidden = true;
  document.body.classList.remove("view-board");
  const input = document.getElementById("token-input");
  input.value = "";
  input.focus({ preventScroll: true });
}

function hideTokenView() {
  document.getElementById("token").hidden = true;
  document.getElementById("token-refused").hidden = true;
}

// Called once by app.js with the function that reloads the current view after Save.
function onTokenSaved(reload) {
  tokenSaved = reload;
}

function saveToken(event) {
  event.preventDefault();
  const input = document.getElementById("token-input");
  const token = input.value.trim();
  if (token === "") {
    input.focus({ preventScroll: true });
    return;
  }
  storeToken(token);
  input.value = "";
  hideTokenView();
  if (tokenSaved) {
    tokenSaved();
  }
}

// Shows the fixed text for a request refused because of its address (421 bad_host) in one p#host-refused, created
// once as the first child of body. The token view and the stored token stay as they are.
function showHostRefused() {
  let note = document.getElementById("host-refused");
  if (!note) {
    note = document.createElement("p");
    note.id = "host-refused";
    note.className = "error";
    note.setAttribute("role", "alert");
    document.body.insertBefore(note, document.body.firstChild);
  }
  note.textContent = TokenTexts.badHost;
  note.hidden = false;
}

// True when a 421 answer's JSON body is {"error":"bad_host"}; reads a clone, so the answer itself stays unread.
async function isBadHost(response) {
  try {
    const body = await response.clone().json();
    return body !== null && typeof body === "object" && body.error === "bad_host";
  } catch {
    return false;
  }
}

// fetch for /api/ paths with the stored token as a Bearer header. With no token, or on 401, the stored token is
// removed, the token view is shown and the call fails, so callers keep their own fixed error handling. On a 421
// bad_host refusal the fixed address text is shown and the call fails; any other 421 is returned as it is.
async function authFetch(path, options) {
  const token = readToken();
  if (token === "") {
    showTokenView(false);
    throw new Error("token");
  }
  const headers = new Headers((options && options.headers) || {});
  headers.set("Authorization", "Bearer " + token);
  const response = await fetch(path, Object.assign({}, options, { headers: headers }));
  if (response.status === 401) {
    forgetToken();
    showTokenView(true);
    throw new Error("unauthorized");
  }
  if (response.status === 421 && await isBadHost(response)) {
    showHostRefused();
    throw new Error("bad_host");
  }
  return response;
}

document.getElementById("token-form").addEventListener("submit", saveToken);
