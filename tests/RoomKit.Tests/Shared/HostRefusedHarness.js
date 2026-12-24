"use strict";

// Runs the HostRefusedScriptTests checks: loads the real token.js into a node:vm context with a stub document, a stub
// localStorage and a scripted fetch, calls authFetch against a 421 bad_host answer (three times), another 421 body,
// a 200 and a 401, each on a fresh context, and prints what each left behind as one JSON line: the host-refused
// element's text, hidden state, class, role and place, how many there are, the token view state, the stored token
// and each call's answer status or rejection message.
// Usage: node HostRefusedHarness.js <scenario.json>, where the file holds { "wwwroot": "<folder>" }. No timer and no
// network: fetch answers from a script, and every wait is on the promise authFetch returned.

const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");

const scenario = JSON.parse(fs.readFileSync(process.argv[2], "utf8"));
const source = fs.readFileSync(path.join(scenario.wwwroot, "token.js"), "utf8");

function fakeElement(tag, id) {
  const item = {
    tag: tag,
    id: id || "",
    hidden: false,
    className: "",
    textContent: "",
    value: "",
    attributes: {},
    listeners: {},
    classList: { remove() {}, add() {} },
    setAttribute(name, value) {
      item.attributes[name] = String(value);
    },
    getAttribute(name) {
      return Object.prototype.hasOwnProperty.call(item.attributes, name) ? item.attributes[name] : null;
    },
    addEventListener(name, listener) {
      (item.listeners[name] = item.listeners[name] || []).push(listener);
    },
    focus() {},
  };
  return item;
}

// A fresh document: body holds the top bar, the data view, the token view and the tab bar, as a host's index.html.
function fakeDocument() {
  const top = fakeElement("header", "top");
  const data = fakeElement("main", "jobs");
  const token = fakeElement("main", "token");
  token.hidden = true;
  const refused = fakeElement("p", "token-refused");
  refused.hidden = true;
  const input = fakeElement("input", "token-input");
  const form = fakeElement("form", "token-form");
  const tabs = fakeElement("nav", "");
  tabs.className = "tab-bar";
  const body = fakeElement("body", "");
  body.children = [top, data, token, tabs];
  Object.defineProperty(body, "firstChild", { get: () => body.children[0] || null });
  body.insertBefore = (child, before) => {
    const at = before === null ? body.children.length : body.children.indexOf(before);
    body.children.splice(at < 0 ? body.children.length : at, 0, child);
    return child;
  };
  const extra = [refused, input, form];
  const all = () => [...body.children, ...extra];
  return {
    body: body,
    getElementById: (id) => all().find((item) => item.id === id) || null,
    querySelector: (selector) => (selector === ".tab-bar" ? tabs : null),
    querySelectorAll: (selector) => (selector === "main" ? [data, token] : []),
    createElement: (tag) => fakeElement(tag, ""),
  };
}

function fakeStorage(initial) {
  const values = { ...initial };
  return {
    values: values,
    getItem: (key) => (Object.prototype.hasOwnProperty.call(values, key) ? values[key] : null),
    setItem: (key, value) => {
      values[key] = String(value);
    },
    removeItem: (key) => {
      delete values[key];
    },
  };
}

// A fresh token.js with a stored token whose fetch answers every call with status and body.
function load(status, body) {
  const document = fakeDocument();
  const storage = fakeStorage({ "harness-token": "secret-token" });
  const requests = [];
  const sandbox = {
    console: console,
    Promise: Promise,
    Headers: Headers,
    Error: Error,
    TokenKey: "harness-token",
    document: document,
    localStorage: storage,
    fetch: async (url, options) => {
      requests.push({ url: url, authorization: options.headers.get("Authorization") });
      return new Response(body, { status: status, headers: { "Content-Type": "application/json; charset=utf-8" } });
    },
  };
  sandbox.window = sandbox;
  const context = vm.createContext(sandbox);
  vm.runInContext(source, context, { filename: "token.js" });
  return { sandbox: sandbox, context: context, document: document, storage: storage, requests: requests };
}

async function call(page) {
  try {
    const response = await page.sandbox.authFetch("/api/version");
    return { status: response.status, body: await response.text() };
  } catch (error) {
    return { rejected: error instanceof Error ? error.message : String(error) };
  }
}

function state(page) {
  const notes = page.document.body.children.filter((item) => item.id === "host-refused");
  const note = notes[0] || null;
  return {
    count: notes.length,
    first: page.document.body.firstChild === note && note !== null,
    tag: note ? note.tag : null,
    text: note ? note.textContent : null,
    hidden: note ? note.hidden : null,
    className: note ? note.className : null,
    role: note ? note.getAttribute("role") : null,
    tokenViewHidden: page.document.getElementById("token").hidden,
    tokenRefusedHidden: page.document.getElementById("token-refused").hidden,
    stored: page.storage.getItem("harness-token"),
    requests: page.requests.length,
  };
}

async function main() {
  const result = {};

  const refused = load(421, '{"error":"bad_host"}');
  const calls = [await call(refused)];
  // The owner closed the note: the next refusal shows it again, in the same element.
  refused.document.getElementById("host-refused").hidden = true;
  calls.push(await call(refused));
  calls.push(await call(refused));
  result.badHost = { calls: calls, ...state(refused), badHostText: vm.runInContext("TokenTexts.badHost", refused.context) };

  for (const [name, status, body] of [
    ["otherMisdirected", 421, '{"error":"other"}'],
    ["notJson", 421, "misdirected"],
    ["ok", 200, '{"version":"1.0.0"}'],
    ["unauthorized", 401, '{"error":"unauthorized"}'],
  ]) {
    const page = load(status, body);
    result[name] = { calls: [await call(page)], ...state(page) };
  }

  process.stdout.write(JSON.stringify(result) + "\n");
}

main().catch((error) => {
  process.stderr.write(String(error && error.stack ? error.stack : error) + "\n");
  process.exitCode = 1;
});
