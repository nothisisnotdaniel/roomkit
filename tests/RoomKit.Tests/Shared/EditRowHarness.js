"use strict";

// Runs the EditRowScriptTests checks: loads the real edit.js into a node:vm context with stub globals (document,
// element, confirm, authFetch and the app.js helpers it calls), builds the edit row of a [?], [ ], [h] and [x] line,
// clicks Drop with confirm answering false and then true (and on 409 waited_on answers with and without waiting item
// numbers, and on GitHub backlog refusals with and without a message), and prints the buttons, the confirm texts,
// the requests and the edit notice text as one JSON line. It also builds the Add form, prints its Category options
// and submits it without and with a chosen category.
// Usage: node EditRowHarness.js <scenario.json>, where the file holds { "wwwroot": "<folder>" }. No timer and no
// network: authFetch answers from a script, and every wait is on the promise changeAndReload returned.

const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");

const scenario = JSON.parse(fs.readFileSync(process.argv[2], "utf8"));

function fakeElement(tag, className, text) {
  const item = {
    tag: tag,
    id: null,
    hidden: false,
    type: "",
    className: className || "",
    textContent: text || "",
    children: [],
    attributes: {},
    listeners: {},
    appendChild(child) {
      item.children.push(child);
      return child;
    },
    append(...children) {
      item.children.push(...children);
    },
    setAttribute(name, value) {
      item.attributes[name] = String(value);
    },
    addEventListener(name, listener) {
      (item.listeners[name] = item.listeners[name] || []).push(listener);
    },
    click() {
      for (const listener of item.listeners.click || []) {
        listener({ stopPropagation() {} });
      }
    },
  };
  if (tag === "select") {
    // As in a browser: the value is the selected option's (else the first option's); setting it selects that option.
    Object.defineProperty(item, "value", {
      get() {
        const chosen = item.children.find((option) => option.selected) || item.children[0];
        return chosen ? chosen.value : "";
      },
      set(value) {
        for (const option of item.children) {
          option.selected = option.value === value;
        }
      },
    });
  }
  item.classList = {
    toggle(name, on) {
      const names = item.className.split(" ").filter((part) => part !== "" && part !== name);
      if (on !== false) {
        names.push(name);
      }
      item.className = names.join(" ");
    },
    add(name) {
      item.classList.toggle(name, true);
    },
    remove(name) {
      item.classList.toggle(name, false);
    },
    contains(name) {
      return item.className.split(" ").includes(name);
    },
  };
  return item;
}

const elements = new Map();
const confirms = [];
const requests = [];
const answers = [];
let confirmAnswer = false;

const sandbox = {
  console: console,
  JSON: JSON,
  document: {
    body: fakeElement("body"),
    getElementById(id) {
      if (!elements.has(id)) {
        const item = fakeElement("div");
        item.id = id;
        elements.set(id, item);
      }
      return elements.get(id);
    },
  },
  element: fakeElement,
  Categories: ["feature", "bug", "security", "ux", "ui", "tidy-up", "test", "ci", "docs"],
  asText: (value) => (typeof value === "string" ? value : ""),
  asNumber: (value) => (typeof value === "number" && Number.isInteger(value) ? value : null),
  titleText: (value) => (typeof value === "string" ? value : ""),
  confirm: (text) => {
    confirms.push(text);
    return confirmAnswer;
  },
  authFetch: (url, options) => {
    requests.push({ url: url, method: options.method, body: JSON.parse(options.body) });
    const answer = answers.shift();
    if (!answer) {
      throw new Error("no scripted answer");
    }
    return Promise.resolve({ ok: answer.status === 200, status: answer.status, json: () => Promise.resolve(answer.body) });
  },
  tokenViewShown: () => false,
  loadBacklogCounts: () => {},
  load: () => {},
};

const context = vm.createContext(sandbox);
vm.runInContext(fs.readFileSync(path.join(scenario.wwwroot, "edit.js"), "utf8"), context, { filename: "edit.js" });

// editRow calls changeAndReload by its global name, so the wrapper records the promise each click starts.
const pending = [];
const original = vm.runInContext("changeAndReload", context);
context.changeAndReload = (body) => {
  const promise = original(body);
  pending.push(promise);
  return promise;
};
const run = (code) => vm.runInContext(code, context);
const texts = run("({ confirmDrop: EditTexts.confirmDrop, confirmDropApproved: EditTexts.confirmDropApproved, "
  + "waitedOn: ChangeErrors.waited_on, refused: ChangeErrors.refused, githubFailed: ChangeErrors.github_failed, "
  + "failed: ChangeErrors.failed })");

function entry(mark) {
  return { mark: mark, line: 4, number: 7, title: "Seven" };
}

function row(mark) {
  return context.editRow("Alpha", "v1", entry(mark));
}

function buttons(item) {
  return item === null ? null : item.children.map((button) => ({
    text: button.textContent,
    label: button.attributes["aria-label"] || "",
    className: button.className,
  }));
}

// Clicks Drop on a fresh row of the mark with the confirm answer and waits for the change it started, if any.
async function clickDrop(mark, answer, reply) {
  confirmAnswer = answer;
  const start = { confirms: confirms.length, requests: requests.length, pending: pending.length };
  if (reply) {
    answers.push(reply);
  }
  const drop = row(mark).children.find((button) => button.textContent === "Drop");
  drop.click();
  await Promise.all(pending.slice(start.pending));
  return {
    confirms: confirms.slice(start.confirms),
    requests: requests.slice(start.requests),
    notice: elements.has("edit-notice-text") ? elements.get("edit-notice-text").textContent : "",
  };
}

(async () => {
  const result = {
    texts: texts,
    rows: { proposed: buttons(row("?")), approved: buttons(row(" ")), user: buttons(row("h")), done: buttons(row("x")) },
    approvedNo: await clickDrop(" ", false, null),
    proposedNo: await clickDrop("?", false, null),
    userNo: await clickDrop("h", false, null),
    userYes: await clickDrop("h", true, { status: 200, body: { committed: true, pushed: false, version: "v2" } }),
    proposedYes: await clickDrop("?", true, { status: 200, body: { committed: true, pushed: false, version: "v2" } }),
    approvedYes: await clickDrop(" ", true, { status: 409, body: { error: "waited_on", detail: "server text" } }),
  };
  result.noticeError = elements.get("edit-notice").classList.contains("edit-notice-error");
  // 409 waited_on answers with waiting item numbers: one, several (with a repeat), empty and only invalid entries.
  const waited = (waiting) => clickDrop(" ", true,
    { status: 409, body: { error: "waited_on", waiting: waiting, detail: "server text" } });
  result.waitedOne = await waited([5]);
  result.waitedOneError = elements.get("edit-notice").classList.contains("edit-notice-error");
  result.waitedTwo = await waited([5, 7, 5]);
  result.waitedEmpty = await waited([]);
  result.waitedInvalid = await waited(["5", -1, 0, 2.5, null, { n: 5 }]);
  result.waitedNotArray = await waited("#5");
  // GitHub backlog refusals: the fixed text, then the answer's message when it is a non-empty string (capped at 300).
  const refusal = (status, body) => clickDrop(" ", true, { status: status, body: body });
  result.refusedMessage = await refusal(409, { error: "refused", message: "error: item #7 is claimed" });
  result.refusedMessageError = elements.get("edit-notice").classList.contains("edit-notice-error");
  result.githubFailedMessage = await refusal(502, { error: "github_failed", message: "x".repeat(400) });
  result.refusedNoMessage = await refusal(409, { error: "refused" });
  result.unknownMessage = await refusal(500, { error: "other", message: "  boom  " });
  result.messageNotString = await refusal(409, { error: "refused", message: { text: "no" } });
  // The Add form: its Category select, then one submit with "No category" and one with "bug" chosen.
  const details = context.addForm("Alpha", "v1");
  const form = details.children[1];
  const controls = form.children.filter((child) => child.tag === "label").map((label) => ({
    label: label.children[0].textContent,
    control: label.children[1],
  }));
  const control = (text) => controls.find((item) => item.label === text).control;
  const category = control("Category");
  result.addLabels = controls.map((item) => item.label);
  result.addCategories = category.children.map((option) => ({
    text: option.textContent,
    value: option.value,
    selected: option.selected === true,
  }));
  control("Title").value = "New";
  control("What").value = "The what.";
  control("Why").value = "The why.";
  const submit = async () => {
    const start = { requests: requests.length, pending: pending.length };
    answers.push({ status: 200, body: { committed: true, pushed: false, version: "v2" } });
    form.listeners.submit[0]({ preventDefault() {} });
    await Promise.all(pending.slice(start.pending));
    return requests.slice(start.requests).map((request) => request.body);
  };
  result.addWithout = await submit();
  category.value = "bug";
  result.addWith = await submit();
  process.stdout.write(JSON.stringify(result) + "\n");
})().catch((error) => {
  process.stderr.write(String(error && error.stack ? error.stack : error) + "\n");
  process.exit(1);
});
