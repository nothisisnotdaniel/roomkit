"use strict";

// Runs the SearchScriptTests checks: loads the real search.js into a node:vm context with stub globals (document with
// #backlogs and #backlog-search, element, the tasks.js and app.js helpers it calls, window.scrollY and scrollTo, and a
// scripted authFetch), builds the view (showSearch), types a query and runs user searches and live re-runs
// (refreshSearch) against good, failing and held answers. After each step it records the status text, the status
// hidden flag, the result nodes and whether they are the same nodes as before the step, and prints all steps as one
// JSON line.
// Usage: node SearchHarness.js <scenario.json>, where the file holds { "wwwroot": "<folder>" }. No timer and no
// network: authFetch answers from a script, and every step awaits the promise runSearch or refreshSearch returned.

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
    replaceChildren(...children) {
      item.children = children;
    },
    setAttribute(name, value) {
      item.attributes[name] = String(value);
    },
    addEventListener(name, listener) {
      (item.listeners[name] = item.listeners[name] || []).push(listener);
    },
    focus() {},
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

// Each answer is { status, body }, { throws: true } or { held: <deferred> }; one is taken per request.
const answers = [];
const requests = [];

function respond(answer) {
  if (answer.throws) {
    return Promise.reject(new Error("network"));
  }
  return Promise.resolve({ ok: answer.status === 200, status: answer.status, json: () => Promise.resolve(answer.body) });
}

const sandbox = {
  console: console,
  JSON: JSON,
  document: {
    getElementById: (id) => find(backlogs, id),
  },
  element: fakeElement,
  Categories: ["feature", "bug", "security", "ux", "ui", "tidy-up", "test", "ci", "docs"],
  asText: (value) => (typeof value === "string" ? value : ""),
  asNumber: (value) => (typeof value === "number" && Number.isInteger(value) ? value : null),
  asList: (value) => (Array.isArray(value) ? value : []),
  titleText: (value) => (typeof value === "string" ? value : ""),
  storyHash: (project, number) => "#story/" + project + "/" + number,
  openStory: () => {},
  categoryChip: () => null,
  window: { scrollY: 0, scrollTo: () => {} },
  authFetch: (url) => {
    requests.push(url);
    const answer = answers.shift();
    if (!answer) {
      return Promise.reject(new Error("no scripted answer"));
    }
    if (answer.held) {
      return answer.held.promise.then(respond);
    }
    return respond(answer);
  },
};

const context = vm.createContext(sandbox);
vm.runInContext(fs.readFileSync(path.join(scenario.wwwroot, "search.js"), "utf8"), context, { filename: "search.js" });

function held() {
  const deferred = {};
  deferred.promise = new Promise((resolve) => {
    deferred.resolve = resolve;
  });
  return deferred;
}

function items(count, total) {
  const list = [];
  for (let number = 1; number <= count; number += 1) {
    list.push({ project: "Alpha", number: number, mark: "open", title: "Item " + number, rest: "", story: true,
      match: "title" });
  }
  return { status: 200, body: { items: list, total: total, projects: ["Alpha"], unreadable: [] } };
}

const failures = {
  status400: { status: 400, body: { error: "invalid", detail: "server text" } },
  thrown: { throws: true },
  badShape: { status: 200, body: {} },
};

function nodeJson(node) {
  return { tag: node.tag, className: node.className, text: node.textContent, children: node.children.map(nodeJson) };
}

const status = () => find(backlogs, "search-status");
const results = () => find(backlogs, "search-results");

// Runs one step (a function that starts a search and returns its promise) and records the state after it.
async function step(start) {
  const before = results().children.slice();
  const returned = await start();
  const after = results().children;
  return {
    returned: returned,
    status: status().textContent,
    statusHidden: status().hidden,
    sameNodes: before.length === after.length && before.every((node, index) => node === after[index]),
    results: after.map(nodeJson),
  };
}

const userRun = (answer) => step(() => {
  answers.push(answer);
  return context.runSearch(true);
});
const liveRun = (answer) => step(() => {
  answers.push(answer);
  return context.refreshSearch();
});

(async () => {
  const result = { texts: vm.runInContext("({ stale: SearchTexts.stale, failed: SearchTexts.failed })", context) };
  context.showSearch();
  find(backlogs, "search-field").value = "item";

  // AC-1, AC-3, AC-5: a good user run, then live re-runs that fail in each way.
  result.good = await userRun(items(2, 2));
  for (const [name, answer] of Object.entries(failures)) {
    result["live_" + name] = await liveRun(answer);
  }

  // AC-6: a live re-run whose answer is held, a newer user run that succeeds, then the held one fails.
  const wait = held();
  answers.push({ held: wait });
  const older = context.refreshSearch();
  answers.push(items(1, 1));
  await context.runSearch(true);
  result.overtaken = await step(() => {
    wait.resolve(failures.status400);
    return older;
  });

  // AC-7: a note, then a good live re-run; a note again, then a good user run with more items than it lists.
  result.noteBeforeLive = await liveRun(failures.status400);
  result.goodLive = await liveRun(items(2, 2));
  result.noteBeforeUser = await liveRun(failures.thrown);
  result.goodUser = await userRun(items(2, 5));

  // AC-2, AC-8: a failing user run without a note before, then one with a note before.
  result.userFailNoNote = await userRun(failures.status400);
  await userRun(items(2, 2));
  result.noteBeforeUserFail = await liveRun(failures.badShape);
  result.userFailAfterNote = await userRun(failures.thrown);

  result.leftAnswers = answers.length;
  result.requests = requests.length;
  process.stdout.write(JSON.stringify(result) + "\n");
})().catch((error) => {
  process.stderr.write(String(error && error.stack ? error.stack : error) + "\n");
  process.exit(1);
});
