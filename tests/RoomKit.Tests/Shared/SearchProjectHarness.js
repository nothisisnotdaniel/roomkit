"use strict";

// Runs the SearchProjectScriptTests checks: loads the real search.js into a node:vm context with a stub document, a
// scripted authFetch that records each URL (and the status text shown when it was sent), and stub globals for the
// app.js and tasks.js helpers it calls (element, Categories, asText, asNumber, titleText, storyHash, openStory,
// categoryChip). It passes a project before the view is built, builds the view, focuses the field, then enters
// queries and passes projects, and prints the form, the focus, the requests and the "searching" class after each step
// as one JSON line.
// Usage: node SearchProjectHarness.js <scenario.json>, where the file holds { "wwwroot": "<folder>" }. No timer and
// no network: every wait is on the promise runSearch or setRoomKitSearchProject returned.

const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");

const scenario = JSON.parse(fs.readFileSync(process.argv[2], "utf8"));

let focused = null;

function fakeElement(tag, className, text) {
  const item = {
    tag: tag,
    id: "",
    hidden: false,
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
    replaceChildren(...children) {
      item.children = children;
    },
    setAttribute(name, value) {
      item.attributes[name] = String(value);
    },
    addEventListener(name, listener) {
      (item.listeners[name] = item.listeners[name] || []).push(listener);
    },
    focus() {
      focused = item;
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
  } else {
    item.value = "";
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

const backlogs = fakeElement("section");
backlogs.id = "backlogs";
const searchBox = fakeElement("div");
searchBox.id = "backlog-search";
backlogs.appendChild(searchBox);

function find(node, id) {
  if (node.id === id) {
    return node;
  }
  for (const child of node.children) {
    const found = find(child, id);
    if (found !== null) {
      return found;
    }
  }
  return null;
}

function all(node, list) {
  list.push(node);
  for (const child of node.children) {
    all(child, list);
  }
  return list;
}

const requests = [];
const sandbox = {
  console: console,
  Promise: Promise,
  document: {
    getElementById(id) {
      return find(backlogs, id);
    },
  },
  window: {
    scrollY: 0,
    scrollTo() {},
  },
  Categories: ["bug", "ui"],
  element: fakeElement,
  asText: (value) => (typeof value === "string" ? value : ""),
  asNumber: (value) => (Number.isInteger(value) ? value : null),
  titleText: (value) => value,
  storyHash: (project, number) => "#story/" + project + "/" + number,
  openStory() {},
  categoryChip: () => null,
  async authFetch(url) {
    const status = find(backlogs, "search-status");
    requests.push({ url: url, status: status === null ? null : status.textContent });
    return {
      ok: true,
      async json() {
        return { items: [], total: 0, projects: ["Alpha", "factory"], unreadable: [] };
      },
    };
  },
};
const context = vm.createContext(sandbox);
vm.runInContext(fs.readFileSync(path.join(scenario.wwwroot, "search.js"), "utf8"), context, { filename: "search.js" });

const field = () => find(backlogs, "search-field");
const mark = () => find(backlogs, "search-mark");
const category = () => find(backlogs, "search-category");

// The requests sent since the last call and whether the results stand in place of the backlog.
let seen = 0;
function step(returned) {
  const sent = requests.slice(seen);
  seen = requests.length;
  return { requests: sent, searching: backlogs.classList.contains("searching"), returned: returned };
}

async function main() {
  const result = {};
  // Passed before the view is built: kept for the first query.
  result.beforeBuild = await context.setRoomKitSearchProject("Alpha");
  context.showSearch();
  result.built = step(null);

  const nodes = all(searchBox, []);
  result.ids = nodes.filter((node) => node.id !== "").map((node) => node.id);
  result.selects = nodes.filter((node) => node.tag === "select").map((node) => node.id);
  result.labels = nodes.filter((node) => node.tag === "label").map((node) => node.textContent);

  context.focusSearch();
  result.focused = focused === null ? null : focused.id;

  // A passed project alone is no query.
  result.projectAlone = step(await context.runSearch(true));

  field().value = "zebra";
  result.typed = step(await context.runSearch(true));

  result.allProjects = step(await context.setRoomKitSearchProject(""));
  result.factory = step(await context.setRoomKitSearchProject("factory"));
  result.nullProject = step(await context.setRoomKitSearchProject(null));
  await context.setRoomKitSearchProject("factory");
  step(null);
  result.undefinedProject = step(await context.setRoomKitSearchProject(undefined));
  result.encoded = step(await context.setRoomKitSearchProject("A b&c"));

  // Any other value changes nothing: no request, and the next search keeps the last project.
  await context.setRoomKitSearchProject("Gamma");
  step(null);
  result.ignored = [];
  for (const value of [5, true, {}, ["x"], 0, false]) {
    result.ignored.push(step(await context.setRoomKitSearchProject(value)));
  }
  result.afterIgnored = step(await context.runSearch(true));

  // Mark or category alone is a query; the passed project goes with it.
  field().value = "";
  mark().value = "open";
  result.markOnly = step(await context.runSearch(true));
  mark().value = "";
  category().value = "bug";
  result.categoryOnly = step(await context.setRoomKitSearchProject("Delta"));

  // Nothing entered again: the backlog shows, whatever project is passed.
  category().value = "";
  result.cleared = step(await context.runSearch(true));
  result.clearedProject = step(await context.setRoomKitSearchProject("Epsilon"));
  return result;
}

main().then((result) => {
  process.stdout.write(JSON.stringify(result) + "\n");
}).catch((error) => {
  process.stderr.write(String(error && error.stack ? error.stack : error) + "\n");
  process.exit(1);
});
