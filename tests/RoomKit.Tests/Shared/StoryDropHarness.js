"use strict";

// Runs the StoryDropScriptTests checks: loads the real edit.js into a node:vm context with a stub story view (a small
// element tree with class selectors), a scripted confirm and a faked authFetch, shows the story bar of a [h], [?], [ ]
// and [x] item, clicks Approve, Done and Drop, refreshes the bar after a mark change and with a form open, and prints
// the buttons, confirm texts, requests, notices and view calls as one JSON line.
// Usage: node StoryDropHarness.js <scenario.json>, where the file holds { "wwwroot": "<folder>" }. No timer and no
// network: every wait is on the promise showStoryDecision or a click's own function returned.

const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");

const scenario = JSON.parse(fs.readFileSync(process.argv[2], "utf8"));

class FakeElement {
  constructor(tag, className, text) {
    this.tag = tag;
    this.className = className || "";
    this.textContent = text || "";
    this.hidden = false;
    this.parent = null;
    this.children = [];
    this.attributes = {};
    this.listeners = {};
  }

  get classList() {
    const names = () => this.className.split(" ").filter((name) => name !== "");
    const toggle = (name, on) => {
      this.className = names().filter((part) => part !== name).concat(on === false ? [] : [name]).join(" ");
    };
    return {
      toggle: toggle,
      add: (name) => toggle(name, true),
      remove: (name) => toggle(name, false),
      contains: (name) => names().includes(name),
    };
  }

  append(...items) {
    for (const item of items) {
      this.insertBefore(item, null);
    }
  }

  appendChild(item) {
    return this.insertBefore(item, null);
  }

  insertBefore(item, next) {
    item.remove();
    const at = next === null ? this.children.length : this.children.indexOf(next);
    if (at < 0) {
      throw new Error("insertBefore: not a child");
    }
    this.children.splice(at, 0, item);
    item.parent = this;
    return item;
  }

  remove() {
    if (this.parent !== null) {
      this.parent.children.splice(this.parent.children.indexOf(this), 1);
      this.parent = null;
    }
  }

  replaceWith(item) {
    this.parent.insertBefore(item, this);
    this.remove();
  }

  contains(item) {
    return item === this || this.children.some((child) => child.contains(item));
  }

  setAttribute(name, value) {
    this.attributes[name] = String(value);
  }

  addEventListener(name, listener) {
    (this.listeners[name] = this.listeners[name] || []).push(listener);
  }

  click() {
    for (const listener of this.listeners.click || []) {
      listener({ stopPropagation() {} });
    }
  }

  focus() {
    document.activeElement = this;
  }

  all() {
    return this.children.flatMap((child) => [child, ...child.all()]);
  }

  // Comma lists of ".class" or a tag name, each optionally after "#story "; any other selector fails the run.
  querySelectorAll(selector) {
    const parts = selector.split(",").map((part) => part.trim().replace(/^#story /, ""));
    if (!parts.every((part) => /^(\.[a-z-]+|[a-z]+)$/.test(part))) {
      throw new Error("unknown selector " + selector);
    }
    return this.all().filter((item) => parts.some((part) => part.startsWith(".")
      ? item.classList.contains(part.slice(1))
      : item.tag === part));
  }

  querySelector(selector) {
    return this.querySelectorAll(selector)[0] || null;
  }
}

const elements = new Map();
const storyView = new FakeElement("div");
const document = {
  body: new FakeElement("body"),
  activeElement: null,
  getElementById(id) {
    if (!elements.has(id)) {
      elements.set(id, new FakeElement("div"));
    }
    return elements.get(id);
  },
  querySelector: (selector) => storyView.querySelector(selector),
  querySelectorAll: (selector) => storyView.querySelectorAll(selector),
};

// The item as the server has it now, what was asked and sent, and which view functions ran.
const server = { mark: "h", version: "v1", line: 4, answer: null };
let confirmAnswer = false;
let confirms = [];
let changes = [];
let calls = [];

function backlogs() {
  const project = { name: "Alpha", version: server.version, open: [], approval: [], user: [], done: [] };
  const group = { " ": "open", "?": "approval", h: "user", x: "done" }[server.mark];
  project[group].push({ mark: server.mark, line: server.line, number: 7, title: "Seven" });
  return { projects: [project] };
}

const reply = (status, body) => Promise.resolve({ ok: status === 200, status: status, json: () => Promise.resolve(body) });

const sandbox = {
  console: console,
  document: document,
  element: (tag, className, text) => new FakeElement(tag, className, text),
  Categories: ["feature", "bug"],
  asText: (value) => (typeof value === "string" ? value : ""),
  asNumber: (value) => (typeof value === "number" && Number.isInteger(value) ? value : null),
  asList: (value) => (Array.isArray(value) ? value : []),
  confirm: (text) => {
    confirms.push(text);
    return confirmAnswer;
  },
  authFetch: (url, options) => {
    if (url === "/api/backlogs") {
      return reply(200, backlogs());
    }
    if (url !== "/api/backlog/change" || options.method !== "POST" || server.answer === null) {
      throw new Error("unexpected request " + url);
    }
    changes.push(JSON.parse(options.body));
    return reply(server.answer.status, server.answer.body);
  },
  tokenViewShown: () => false,
  loadBacklogCounts: () => {},
  showStoryStatus: () => {},
  showStoryPosition: () => {},
  loadStory: (target) => calls.push("loadStory " + target.project),
  route: () => calls.push("route"),
  history: {
    back: () => calls.push("back"),
    replaceState: (state, title, url) => calls.push("replaceState " + url),
  },
  BacklogsRoute: "#backlogs",
  storyRequest: 1,
  currentView: "story",
  openedFromList: true,
};

const context = vm.createContext(sandbox);
vm.runInContext(fs.readFileSync(path.join(scenario.wwwroot, "edit.js"), "utf8"), context, { filename: "edit.js" });

// The buttons call these by their global names, so the wrappers record the promise each click starts.
let pending = [];
for (const name of ["decideStory", "doneStory", "findStoryLine"]) {
  const original = context[name];
  context[name] = (...args) => {
    const promise = original(...args);
    pending.push(promise);
    return promise;
  };
}

const target = { project: "Alpha" };
const data = { number: 7, storyVersion: "s1", markdown: "# Seven\n", category: "bug" };
const decisionButtons = () => storyView.querySelector(".story-bar").children.filter((item) => item.tag === "button"
  && !item.classList.contains("edit-story-button") && !item.classList.contains("add-note-button"));
const button = (text) => decisionButtons().find((item) => item.textContent === text);
const describe = () => decisionButtons().map((item) => ({
  text: item.textContent,
  label: item.attributes["aria-label"] || "",
  className: item.className,
  hidden: item.hidden,
}));

async function refresh(mark) {
  server.mark = mark;
  await context.showStoryDecision(target, data);
}

// A freshly opened story of an item with this mark.
async function open(mark) {
  Object.assign(server, { version: "v1", line: 4, answer: null });
  for (const child of [...storyView.children]) {
    child.remove();
  }
  const bar = new FakeElement("div", "story-bar");
  bar.append(context.storyEditButton(target, data, () => {}), context.storyNoteButton(target, data, () => {}));
  storyView.append(bar, new FakeElement("article", "story"));
  await refresh(mark);
}

// Clicks a button of the bar and waits for what it started; the item moved to another line and version (and perhaps
// mark) since the bar was shown.
async function click(text, answer, options) {
  const { mark = server.mark, status = 200, body = { committed: true, pushed: false, version: "v3" } } = options || {};
  Object.assign(server, { mark: mark, version: "v2", line: 9, answer: { status: status, body: body } });
  confirmAnswer = answer;
  confirms = [];
  changes = [];
  calls = [];
  pending = [];
  document.getElementById("edit-notice-text").textContent = "";
  button(text).click();
  await Promise.all(pending);
  return {
    confirms: confirms,
    changes: changes,
    calls: calls,
    notice: document.getElementById("edit-notice-text").textContent,
  };
}

async function openAndClick(mark, text, answer, options) {
  await open(mark);
  return click(text, answer, options);
}

// Opens a form of the story view with its own button, then shows the bar while it is open and after Cancel.
async function withForm(className) {
  await open("h");
  pending = [];
  storyView.querySelector(className).click();
  await Promise.all(pending);
  const formOpen = context.storyFormOpen();
  const kept = describe();
  await refresh("?");
  await refresh("h");
  const rebuilt = describe();
  storyView.querySelector("form").all().find((item) => item.textContent === "Cancel").click();
  return { formOpen: formOpen, kept: kept, rebuilt: rebuilt, closed: describe() };
}

(async () => {
  const result = { bars: {} };
  for (const [name, mark] of [["user", "h"], ["proposed", "?"], ["approved", " "], ["done", "x"]]) {
    await open(mark);
    result.bars[name] = describe();
  }

  result.userNo = await openAndClick("h", "Drop", false);
  result.userYes = await openAndClick("h", "Drop", true);
  sandbox.openedFromList = false;
  result.userYesDirect = await openAndClick("h", "Drop", true);
  sandbox.openedFromList = true;
  result.userWaited = await openAndClick("h", "Drop", true,
    { status: 409, body: { error: "waited_on", waiting: [5] } });
  result.userDone = await openAndClick("h", "Done", false);
  result.proposedNo = await openAndClick("?", "Drop", false);
  result.proposedYes = await openAndClick("?", "Drop", true);
  result.proposedApprove = await openAndClick("?", "Approve", false);
  result.changedToProposed = await openAndClick("h", "Drop", true, { mark: "?" });
  result.changedToApproved = await openAndClick("h", "Drop", true, { mark: " " });
  result.changedToDone = await openAndClick("h", "Drop", true, { mark: "x" });
  result.proposedChangedToUser = await openAndClick("?", "Drop", true, { mark: "h" });

  await open("h");
  const before = decisionButtons();
  button("Drop").focus();
  await refresh("h");
  const after = decisionButtons();
  result.sameButtons = before.length === 2 && after.length === 2 && before.every((item, index) => item === after[index]);
  result.focusKept = document.activeElement === button("Drop");

  await refresh("?");
  result.userToProposed = describe();
  result.userToProposedDrop = await click("Drop", false);
  await open("?");
  await refresh("h");
  result.proposedToUser = describe();
  result.proposedToUserDrop = await click("Drop", false);
  await refresh("x");
  result.userToDone = describe();

  result.editStory = await withForm(".edit-story-button");
  result.addNote = await withForm(".add-note-button");
  process.stdout.write(JSON.stringify(result) + "\n");
})().catch((error) => {
  process.stderr.write(String(error && error.stack ? error.stack : error) + "\n");
  process.exit(1);
});
