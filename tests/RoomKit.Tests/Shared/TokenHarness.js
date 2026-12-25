"use strict";

// Runs the TokenScriptTests checks: loads the real token.js into a fresh node:vm context per scenario with stub
// globals (TokenKey, a document of fake elements, a localStorage stub, a faked fetch and recording stubs for every
// other place a token could go), stores, reads and forgets tokens, calls authFetch, and prints what each step saw as
// one JSON line.
// Usage: node TokenHarness.js <scenario.json>, where the file holds { "wwwroot": "<folder>" }. No timer and no
// network: fetch answers from a script, and every wait is on the promise authFetch returned.

const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");

const scenario = JSON.parse(fs.readFileSync(process.argv[2], "utf8"));
const source = fs.readFileSync(path.join(scenario.wwwroot, "token.js"), "utf8");
const tokenKey = "roomkit-test-token";
const tokens = ["t0", "t1", "t2", "t3", "first", "second"];

function fakeElement(id) {
  const item = {
    id: id,
    hidden: false,
    value: "",
    textContent: "",
    listeners: {},
    addEventListener(name, listener) {
      (item.listeners[name] = item.listeners[name] || []).push(listener);
    },
    focus() {},
  };
  item.classList = { remove() {}, add() {}, toggle() {}, contains() { return false; } };
  return item;
}

// A localStorage stub: mode "throwing" (every method throws), "setOnlyThrows" (setItem throws, getItem answers
// null), "firstSetThrows" (the first setItem throws, then it works) or "working" (an in-memory store).
function storage(mode, calls) {
  const items = new Map();
  let sets = 0;
  const fail = () => {
    throw new Error("SecurityError: storage is off");
  };
  return {
    items: items,
    getItem(key) {
      calls.push({ method: "getItem", key: key });
      if (mode === "throwing") {
        fail();
      }
      return items.has(key) ? items.get(key) : null;
    },
    setItem(key, value) {
      calls.push({ method: "setItem", key: key, value: String(value) });
      sets += 1;
      if (mode === "throwing" || mode === "setOnlyThrows" || (mode === "firstSetThrows" && sets === 1)) {
        fail();
      }
      items.set(key, String(value));
    },
    removeItem(key) {
      calls.push({ method: "removeItem", key: key });
      if (mode === "throwing") {
        fail();
      }
      items.delete(key);
    },
  };
}

// Records a write to any other store or global a token could reach.
function recorder(name, writes) {
  return new Proxy(
    {},
    {
      get(target, property) {
        if (typeof property === "symbol") {
          return undefined;
        }
        return (...args) => {
          writes.push({ to: name + "." + String(property), args: args.map(String) });
          return null;
        };
      },
      set(target, property, value) {
        writes.push({ to: name + "." + String(property), args: [String(value)] });
        return true;
      },
    },
  );
}

function load(mode) {
  const calls = [];
  const writes = [];
  const requests = [];
  const answers = [];
  const elements = {};
  for (const id of ["token", "token-refused", "token-form", "token-input", "top"]) {
    elements[id] = fakeElement(id);
  }
  elements.token.hidden = true;
  elements["token-refused"].hidden = true;
  const tabBar = fakeElement("tab-bar");
  const document = {
    getElementById(id) {
      return elements[id] || null;
    },
    querySelector(selector) {
      return selector === ".tab-bar" ? tabBar : null;
    },
    querySelectorAll(selector) {
      return selector === "main" ? [elements.token] : [];
    },
    body: fakeElement("body"),
  };
  Object.defineProperty(document, "cookie", {
    get() {
      return "";
    },
    set(value) {
      writes.push({ to: "document.cookie", args: [String(value)] });
    },
  });
  const localStorage = storage(mode, calls);
  const sandbox = {
    TokenKey: tokenKey,
    document: document,
    localStorage: localStorage,
    sessionStorage: recorder("sessionStorage", writes),
    indexedDB: recorder("indexedDB", writes),
    location: recorder("location", writes),
    history: recorder("history", writes),
    Headers: Headers,
    fetch(url, options) {
      requests.push({ url: String(url), authorization: options.headers.get("Authorization") });
      return Promise.resolve(answers.shift());
    },
  };
  const context = vm.createContext(sandbox);
  const before = new Set(Object.getOwnPropertyNames(context));
  vm.runInContext(source, context, { filename: "token.js" });
  const run = (code) => vm.runInContext(code, context);
  return { context, before, run, calls, writes, requests, answers, elements, localStorage };
}

// AC-8: every new global is a function token.js declares, no global holds a token, and nothing but localStorage's
// token key was written.
function leaks(page) {
  const found = [];
  const newGlobals = [];
  for (const name of Object.getOwnPropertyNames(page.context)) {
    if (page.before.has(name)) {
      continue;
    }
    const value = page.context[name];
    newGlobals.push({ name: name, type: typeof value });
    let text = "";
    if (typeof value === "string") {
      text = value;
    } else if (value !== null && typeof value === "object") {
      try {
        text = JSON.stringify(value) || "";
      } catch {
        text = "";
      }
    }
    if (tokens.some((token) => text.includes(token))) {
      found.push(name);
    }
  }
  const otherStorage = page.calls.filter((call) => call.key !== tokenKey);
  const urls = page.requests.filter((request) => tokens.some((token) => request.url.includes(token)));
  return { newGlobals: newGlobals, globalsWithToken: found, writes: page.writes, otherKeys: otherStorage, urls: urls };
}

(async () => {
  const result = {};

  const throwing = load("throwing");
  throwing.run('storeToken("t0")');
  const readStored = throwing.run("readToken()");
  const hasStored = throwing.run("hasToken()");
  throwing.run("forgetToken()");
  result.throwing = {
    read: readStored,
    has: hasStored,
    afterForget: throwing.run("readToken()"),
    checks: leaks(throwing),
  };

  const setOnly = load("setOnlyThrows");
  setOnly.run('storeToken("t1")');
  const setOnlyRead = setOnly.run("readToken()");
  const setOnlyHas = setOnly.run("hasToken()");
  setOnly.run("forgetToken()");
  result.setOnlyThrows = {
    read: setOnlyRead,
    has: setOnlyHas,
    afterForget: setOnly.run("readToken()"),
    checks: leaks(setOnly),
  };

  const working = load("working");
  working.run('storeToken("t2")');
  const stored = working.localStorage.items.has(tokenKey) ? working.localStorage.items.get(tokenKey) : null;
  const workingRead = working.run("readToken()");
  working.run("forgetToken()");
  result.working = {
    stored: stored,
    read: workingRead,
    keyAfterForget: working.localStorage.items.has(tokenKey),
    afterForget: working.run("readToken()"),
    checks: leaks(working),
  };

  const firstSet = load("firstSetThrows");
  firstSet.run('storeToken("first")');
  const firstRead = firstSet.run("readToken()");
  firstSet.run('storeToken("second")');
  const secondRead = firstSet.run("readToken()");
  firstSet.localStorage.items.delete(tokenKey);
  result.firstSetThrows = {
    firstRead: firstRead,
    secondRead: secondRead,
    afterStorageCleared: firstSet.run("readToken()"),
    checks: leaks(firstSet),
  };

  const page = load("throwing");
  page.run('storeToken("t3")');
  page.answers.push({ status: 200 });
  let okStatus = 0;
  let okError = "";
  try {
    okStatus = (await page.run('authFetch("/api/projects")')).status;
  } catch (error) {
    okError = error.message;
  }
  const shownAfterOk = !page.elements.token.hidden;
  page.answers.push({ status: 401 });
  let refusedError = "";
  try {
    await page.run('authFetch("/api/projects")');
  } catch (error) {
    refusedError = error.message;
  }
  result.authFetch = {
    status: okStatus,
    okError: okError,
    requests: page.requests,
    shownAfterOk: shownAfterOk,
    refusedError: refusedError,
    shownAfterRefused: !page.elements.token.hidden,
    readAfterRefused: page.run("readToken()"),
    checks: leaks(page),
  };

  process.stdout.write(JSON.stringify(result) + "\n");
})().catch((error) => {
  process.stderr.write(String(error && error.stack ? error.stack : error) + "\n");
  process.exit(1);
});
