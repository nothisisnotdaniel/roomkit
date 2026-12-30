# RoomKit

RoomKit is the shared core of a factory control app. ControlRoom is built on it, and another factory's app
(PlayRoom) can reference the packed library so that fixes to sign-in, push, updates and backlog editing reach both.
An app supplies its names (`RoomKitOptions`), its own tabs and endpoints, and one small `room.js`. RoomKit's
core does the rest. An app that shows a factory's backlogs and jobs also passes a `FactoryModule` with how its
factory keeps jobs (`IJobFormat`); an app without a factory (for example PRWatch) leaves it out.

## What is in it

- **Server:** `RoomKitApp` builds and runs the app. It does the `Host` check (only `127.0.0.1:<port>` and the
  tailnet host, plus `<tailnet host>:<TailnetPort>` when `--TailnetPort` is set), listens on loopback only, allows a method only on its route (`POST` only on the fixed routes),
  puts the access token gate on every `/api/` path, sets the security headers and handles the `version` and
  `token` commands.
- **Core APIs:** push (subscribe, test, the push watcher and its sources), the update check and its settings,
  `/health` and `/api/version` (see Core).
- **Factory module APIs:** backlogs and backlog editing (`/api/backlogs`, `/api/backlog/change`, worktree
  edits while a job runs), stories, search, history and token totals, the Health view (`/api/doctor`), inbox,
  tasks and the job push source (see Factory module).
- **Web app shell:** `app.css`, the service worker `sw.js`, `token.js` and `push.js`; with the factory module also
  `edit.js`, `counts.js`, `search.js`, `capture.js`, `history.js`, `doctor.js` and `live.js`.
- **Scripts:** `scripts/launch-agent.sh` and `scripts/updater.sh` install and update macOS launch agents.
  `scripts/launch-agent.ps1` and `scripts/updater.ps1` install and update per-user Windows tasks.

The public types are few. Most of the code is `internal`. The public ones are:

- The plug-in API: `RoomKitApp`, `RoomKitOptions`, `RoomRoutes`, `RoomServices` (the hook that adds services and
  push sources before the host is built), `IPushSource` and `PushEvent` (an app's own push notifications) and
  `IPushBadgeSource` (the app badge count on every push, see App badge).
- The factory module: `FactoryModule`, `IJobFormat`, `RoomJob`, `RoomJobFolder` and `FactoryRoot` (the factory root
  an endpoint gets from the services).
- Backlog reading and editing that an app's own endpoints use: `Backlog`, `BacklogEntry`, `BacklogDependency`,
  `BacklogFile`, `BacklogReader`, `BacklogSource`, `BacklogEditor`, `BacklogEdit`, `AddPosition`,
  `MoveDirection`, `EditableText`, `BacklogWorktree`, `WorktreeState`, `ProjectBacklog`, `BacklogsEndpoint`,
  `BacklogsResponse`, `PlanItem`, `PlanDependency` and `BlockedItem`.
- The factory's own backlog in its develop worktree: `FactoryBacklog` (the folder from `FACTORY_DEVELOP_DIR`, else
  `<root>-factory-develop`, checked against `git worktree list`) and `FactorySource` (where it is read, or why
  not). When the `factory` row of `factory/projects.json` says `"backlog": "github"`, the factory's backlog is a
  GitHub backlog instead (see GitHub backlogs below) and the develop worktree is neither read nor written.
- Stories: `StoryMarkdown`, `StoryBlock` and `StoryInline`.
- Projects and git: `ProjectFinder`, `ProjectFolder`, `ProjectGit` and `GitResult`.
- Changes: `ChangeFingerprint`, `ChangesResponse` and `ProjectChanges`.
- Other machines' item claims (#409): `ClaimWatcher` (a hosted service of the factory module that reads
  `refs/factory/claims/*` from each repo's `origin` every 60 s, read-only), `ClaimState` and `ItemClaim`.
- Safe file access: `SafeFileReader`, `SafeFileWriter`, `NoFollowStat`, `PathStat` and `PathKind`.
- Weekly plans (#21): `WeekPlanReader`, `WeekJobFiles` and `WeekAnswer`, and the answer's records `WeekResponse`,
  `WeekEntry`, `WeekPlan`, `WeekDates`, `WeekGoal`, `WeekTask`, `WeekItem` and `WeekRelease` (see Weekly plans).
- Backlog estimates (#899): `BacklogEstimate`, `EstimateSpread` and `TokenSpread`, the value of
  `BacklogEntry.Estimate` (see Estimates).
- GitHub backlogs, read-only (#28): `GithubBacklogReader` (from the services), `GithubBacklogs`, `GithubBacklog`
  and `GithubReadState`; and the job.py runner seam `IJobPyRunner` with its `JobPyResult`, which an app or its
  tests may register (see GitHub backlogs under Factory module).

## Core

Every RoomKit app gets the core, with no factory root, job format or git:

- Kestrel on loopback only, the security headers (CSP, `nosniff`), the `Host` check (`421 {"error":"bad_host"}`),
  the method rule (`POST` only on `/api/update/settings`, the four `/api/push/*` routes and the app's own
  `RoomRoutes.MapPost` routes) and the `/api/` token gate (`401`), in that order on every request.
- While no `--TailnetHost` is set, the first refused request logs one fixed warning (category `RoomKit.HostCheck`,
  level Warning, `HostCheck.NotConfiguredWarning`) that says to run the server with `--TailnetHost
  <mac>.<tailnet>.ts.net` or to install it with `launch-agent.sh install --tailnet-host <mac>.<tailnet>.ts.net`.
  It is logged at most once per built app (concurrent refusals too), never when a tailnet name is set, and never
  holds the refused `Host` value. The refusal itself does not change.
- The static files `app.css`, `sw.js`, `token.js` and `push.js`, and the app's own `wwwroot`.
- The app reads its configuration (`appsettings*.json`, arguments, environment) once at startup and does not watch
  config files for changes; no argument turns config reload on.
- The `version` and `token` commands, `/health`, `/api/version`, the update check with `/api/update` and
  `/api/update/settings`, and push (`/api/push`, subscribe, unsubscribe, settings, test).
- `GET /api/update` always has a `lastCheck` key: the time of the updater's last check from its `last-check` stamp
  in the data folder next to the token file, as UTC `yyyy-MM-ddTHH:mm:ssZ` (for example `"2026-03-01T09:30:00Z"`),
  so an app can show whether the updater still runs. It is `null` when the stamp is missing, or is refused by the
  updater's private-file rules (a symlink, a directory, not a `0600` regular file of the current user in a `0700`
  folder, larger than 32 bytes), or does not hold only digits with at most one trailing line break, or lies beyond
  the date range or later than now. A bad stamp never fails the response, and the server never writes it.
- The push watcher: every 30 s it asks each registered `IPushSource` for new `PushEvent`s and sends each one once
  per subscription through RoomKit's push sender, and it always sends the updater's result (`updated`,
  `update_failed`, with `notifyUpdate` on). A source that throws loses that scan's events; only a fixed text is
  logged, never its message, and the other sources still send.

An app registers a source in the `addServices` hook of `RoomKitApp.Run` or `RoomKitApp.Create`:

```csharp
return RoomKitApp.Run(args, MyRoomApp.Options, MyRoomApp.Map,
    addServices: services => services.AddPushSource(provider => new ReviewSource()));
```

A `PushEvent` has a kind (lower-case, 1 to 40 characters, not one of RoomKit's own kinds), a title and a tag (one
line, at most 120 characters each); the device gets exactly `{"kind","title","tag"}`. The shipped `sw.js` shows the
title from `PushAppTitles` by kind, else `PushFallbackTitle`.

Without a `FactoryModule` there are no backlog, story, search, inbox, tasks, history or doctor endpoints (`404`,
and `POST /api/backlog/change` is `405`), `edit.js`, `counts.js`, `search.js`, `capture.js`, `history.js`,
`doctor.js` and `live.js` are not served (`404`), no `worktrees` folder is made and `CaptureNote` is not needed.

## Factory module

`new FactoryModule(jobs)` checks the job format (a jobs folder that is not a plain relative path throws
`ArgumentException`) and turns on the factory features when it is passed to `RoomKitApp.Run` or
`RoomKitApp.Create`:

- The factory root: `--FactoryRoot <path>`, else the parent of the folder holding `SolutionFileName`; without one
  the app stops with a fixed text.
- The services `FactoryRoot`, `FactoryBacklog`, `BacklogWorktree` (the `worktrees` folder next to the token file)
  and the backlog write lock.
- The endpoints `/api/backlogs`, `/api/backlog/change` (`POST`), `/api/story`, `/api/search`, `/api/inbox`,
  `/api/tasks`, `/api/history` and `/api/doctor`.
- `/api/doctor` runs one check at a time (`DoctorRunner`): requests that come while a check runs await that same
  check and get its report (or its failure), and the first request after it ended starts a fresh one. No finished
  result or failure is cached, and a request that leaves does not stop the check for the others. The check's git
  calls go through the internal `IDoctorGit` (`ProcessDoctorGit`, the fixed `ProjectGit.Run` calls); a test may
  register its own in the service hook.
- The `drop` action of `/api/backlog/change` (`BacklogEditor.Drop`) removes a `[?]`, `[ ]` or `[h]` line and its
  story file in one commit (`backlog: drop #N`). It is refused as `409 waited_on` before anything is written when
  `BacklogEditor.WaitedOn` finds another open line of the same backlog with `(after: #N)` (or
  `(after: <Project>#N)` naming this project, ignoring case); a `[x]` line's wait does not count. The refusal's
  `waiting` field lists the numbers of the waiting items (`BacklogEditor.WaitingItems`, in file order; empty when
  only unnumbered lines wait), and the `edit.js` notice names them (`Item #5 waits for this one`). In `edit.js`,
  Drop shows on `[?]`, `[ ]` and `[h]` rows, each with its own confirm text. It also shows next to Approve in the
  story of a `[?]` item and next to Done in the story of a `[h]` item, with the same texts as the rows; Drop on a
  `[h]` item removes the task without marking it as done.
- `BacklogEntry.Severity` is a security item's level, `low`, `medium`, `high` or `critical` (`StorySeverity`, the
  levels and rule of job.py's `SEVERITIES`), else `null`. `/api/backlogs` rows and `/api/story` give it as
  `severity`. For a file backlog it comes from the story, read once per row for both category and severity: only
  the lines before the first `## ` line count, and the first of them that starts with `Severity:` (case-sensitive,
  at column 0) gives the rest of the line with whitespace trimmed; that value counts only when it is exactly one
  of the four levels and the story's category is `security`. For a GitHub backlog it is the item's JSON `severity`
  under the same check (a string, one of the levels, category `security`); any other value is `null` and never
  fails the read. RoomKit only reads the level; nothing sets it.
- The `add` action takes an optional `category`, one of `StoryCategory.Names` except `security`
  (`BacklogChangeEndpoint.IsAddCategory`; `security` or another name is `400 invalid`). On a file backlog the new
  story then gets its `Category: <name>` line where `StoryCategory.Set` places it (`BacklogEditor.RenderStory` with
  a category); without one the story is as before. The `edit.js` Add form has a Category select (`No category`,
  chosen first, then every name but `security`) and sends `category` only when a name is chosen.
- The web files `edit.js`, `counts.js`, `search.js`, `capture.js`, `history.js`, `doctor.js` and `live.js`. A
  failed live re-run of the `search.js` search keeps the shown results and shows the fixed note `Results may be out
  of date.` in the search status line until the next good run.
- Search: `/api/search?q=&mark=&project=&category=` reads every project's backlog, then the factory's own, named
  `factory` as `/api/backlogs` names it (`FactoryBacklog`). With a github `factory` row the factory's items come
  only from the watcher's memory (no git, no job.py, the develop worktree is never read); otherwise from the develop
  worktree's `factory/` (or, while a factory job runs and `backlog` holds edits develop lacks, from that branch's
  worktree, as `/api/backlogs` reads it), with one bounded `git worktree list` per request. `factory#N` finds item
  N, a story word finds an item through its story (`match: "story"`), and an item that links a story is
  `story: true`. The response's `projects` lists the project names, then `factory`; `unreadable` lists `factory`
  (last) when its backlog can't be read (no develop worktree, not on develop, GitHub `loading` or `github_failed`),
  and the projects' results stay as they are. `project=factory` returns only factory items, a project name only
  that project's; a name that is neither is `400 {"error":"invalid"}`.
- The job and backlog push source: a job moving into a blocked stage, into the done stage (with `notifyDone`) and
  a new `[?]` backlog line.
- The default push badge: when the app sets no `IPushBadgeSource` of its own, every push carries the number of
  jobs blocked on the user (a stage in `IJobFormat.BlockedStages`, the in-app badge's rule), at most 999 and 0 when
  none is blocked. It reads the jobs fresh through `IJobFormat.ReadAll` at each push (no cache), within the 2 s
  badge timeout (see App badge).
- GitHub backlogs (`GithubBacklogWatcher`, `JobPy`): a project whose row in `factory/projects.json` has `"backlog":
  "github"` (exactly) reads its backlog through `<FactoryRoot>/factory/tools/job.py backlog show --project=P
  --stories`, run with an argument list (no shell) in the factory root by the interpreter in config key
  `FACTORY_PYTHON` (default `python3`, `python` on Windows). The `factory` row counts the same way: then the
  factory's own backlog is read through `backlog show --project=factory --stories` in each round (it is no
  `ProjectFinder` folder), its `/api/backlogs` entry (still the last one), `/api/story?project=factory` and
  `/api/backlog/change` with `project: "factory"` use that memory and job.py like a GitHub project's, and the
  develop worktree, the root checkout and the `backlog` branch are left alone, also while a factory job runs.
  `/api/search` searches that memory too (see Search above). `/api/tasks`, `/api/inbox`, `/api/doctor`,
  `/api/changes` and the push source still list only the projects. A missing, unreadable or invalid `projects.json`
  counts every project as a file backlog, and file backlogs (and the factory's own without a github row) keep the
  file paths; job.py is never run for them. job.py runs with RoomKit's whole environment (it needs `gh`'s login and
  `PATH`), so `FACTORY_PYTHON` and that environment are trusted operator input, like the factory root itself. Every
  job.py call passes the project as one `--project=P` argument. A project folder whose name starts with `-` is never
  a GitHub project, even with a github row: it is read as a file backlog, its name never reaches job.py (where it
  could read as an option), and the watcher logs one warning per process that names no folder.
  - The watcher reads each GitHub project once at start and then every 30 s (`Interval`, a `TimeProvider`
    timer), one at a time, with `ShowTimeout` 60 s, and keeps the last result in memory. Requests read only that
    memory: `/api/backlogs`, `/api/tasks`, `/api/inbox`, `/api/search`, `/api/doctor`, the push source and
    `/api/changes` (`ChangeFingerprint.Build` through the `ClaimWatcher`'s `Github`) and `/api/story` never read
    the project's `backlog.md` or `backlog/`.
  - Row mapping: an item's `line` is its row index in Project order, and the stop line is a row at index `stop`
    (items at or after it move one down); `stopLine` = `stop`. `category` and `severity` come from the JSON
    (`severity` checked as above), titles and jobs are cleaned of control characters and capped. Each item's `story`
    (issue text, untrusted) loses its Unicode category C characters except `\n` and tab and is cut to
    `MaxStoryLength` (65537) characters; it is kept in memory only, and an item's `Story` stays `null` (that is a
    file path). A `story` that is there and neither a string nor `null` makes the read fail, as other bad fields do.
    `version` is the SHA-256 of the compact `{"items":…,"stop":…}` without each item's `story` key (never
    `fetched`), so a story change alone keeps the version and the `backlog` fingerprint; the project's `stories`
    fingerprint in `/api/changes` is over its story texts and changes exactly then.
  - Search: `/api/search` matches a GitHub item's story text from that memory as it matches a file story
    (`match: "story"` when the words are not all in the title or rest), and the `category` filter and result use
    the JSON `category`, or the story text's `Category:` line when the JSON has none. An item has `story: true`
    exactly when `/api/story` serves it (a number that is on one row only, with a story text), so `search.js`
    links it; an item without a story text stays `story: false` and is found only by its number, title or rest.
  - A read that exits non-zero, times out or prints JSON that does not parse makes the entry `readable: false`,
    `reason: "github_failed"`, with empty groups and `error` = job.py's last stderr line (control characters
    dropped, GitHub tokens and URL credentials masked as `***`, at most 300 characters) or a fixed text. Before the first read it is `reason: "loading"`. Tasks,
    inbox, search and the counts list such a project as unreadable. `/api/changes` changes for the project
    exactly when its version, failure state or error does.
  - Writes: `top` runs `backlog move --project=P N --top`; `place` before item M `--before M`; after item M
    `--before <next item row>` or `--bottom`; after the stop line `--before <first item after it>` or
    `--bottom`; before the stop line that move, then `backlog stop --project=P --after N`. `stop_add` on N runs
    `backlog stop --after N`, `stop_move` `--before N` or `--after N`, `stop_remove` `unstop --project=P`. The
    numbers come from the watcher's backlog, and the request's `version` must match it (else `409 changed`,
    nothing run). The write lock covers the check and the calls; the re-read after a successful call runs at
    once outside the 30 s schedule, and re-reads asked for while a read runs wait for it and share one read.
    Because the lock ends before the re-read, a second write waiting on it can pass the version check against
    the version before the first write; job.py's own check (exit 6 or 11, `409 changed`) guards that case.
  - Item writes (`GithubChange.Plan`; N is the number at the request's `line`, every argument from the watcher's
    backlog or the checked request, request text only after `--` or as `--opt=value`): `approve` on a `[?]` row runs
    `backlog approve --project=P N`, `done` on a `[h]` row `backlog done --project=P N`, `drop` on a `[ ]`, `[?]`
    or `[h]` row `backlog drop --project=P N` (any other mark, the stop line or no row `400 invalid`); a `drop` that
    another item not `[x]` waits for (`#N` or `P#N` in its `After`, project ignoring case) is `409 waited_on` with
    `waiting` in Project order. `title` runs `backlog title --project=P N -- <title>`. `story`, `note` and
    `category` need an item not `[x]` with a story text in memory (else `400 invalid`) and the request's
    `storyVersion` equal to that text's (else `409 changed`): `story` runs `backlog story --project=P
    --expect-story=<storyVersion> N` with the markdown on stdin, `note` `backlog note --project=P N -- <note>`,
    `category` `category --project=P N <name>` (the item's current category is `400 invalid`). `capture` runs
    `backlog capture --project=P --title=<title> --text=<text> --note=<CaptureNote>`. `add` with a category runs
    `add --project=P [--top] -- <json>` (`GithubChange.AddJson`: one object with `title`, `category`, `what`, `why`
    and `story` when given); without one it is `409 refused` with a message to choose a category. None of them reads
    or writes the project's `backlog.md` or `backlog/`.
  - Write answers: exit 0 is `200` with `committed` and `pushed` true and the re-read's `version` (`""` with
    `warning: "github_failed"` when the re-read failed); exit 1 `409 refused`; exit 6 or 11 `409 changed`; any
    other exit or the `WriteTimeout` of 120 s `502 github_failed`. Each has a `message` (the cleaned last stderr
    line or a fixed text), which `edit.js` shows after its fixed text. When the `stop` of a two-call `place`
    fails, its exit sets the answer and the re-read still runs.
  - `/api/story?project=P&number=N` answers from memory and never runs job.py: `200` with `project`, `number`,
    `title`, `markdown` (the cleaned story), `blocks`, `storyVersion` (SHA-256 of its UTF-8 bytes) and `category`
    and `severity` when exactly one item #N has a story; `404` with `reason: "github_backlog"` when it has none; the
    plain `404` for no such item, a duplicate number or a bad number; `503` `{"error":"unavailable","reason":
    "loading"}` before the first read and `503` with `reason: "github_failed"` and `message` (the entry's error)
    after a failed one. Hosts render the text, never as HTML.
  - Reading from an app: get `GithubBacklogReader` from the app's services (the module registers it).
    `State(project)` gives a `GithubBacklog` and `Snapshot()` a `GithubBacklogs` (`IsGithub(project)`, also true for
    `factory` when its row says github, `State(project)` and `Read(folder)`, a `BacklogFile` with no bytes for a
    ready GitHub project, else the project's `backlog.md`). Neither runs job.py: both read the watcher's memory and
    `projects.json` only, so they never change the 30 s schedule. A `GithubBacklog` has `State` (`GithubReadState`):
    `Loading` before the first read finished (also for a project that is no GitHub row; `Reason` `"loading"`),
    `Ready` (`Backlog` and `Version`, the same version `/api/backlogs` shows) or `Failed` (`Reason`
    `"github_failed"`, `Error` the same cleaned, masked line `/api/backlogs` shows); `Backlog`, `Version` and
    `Error` are `null` where they do not apply. A ready `Backlog` holds the items in its groups by mark, each with
    `Number`, `Mark`, the cleaned `Title`, `Category`, `Severity`, its `After` dependencies and `Line` (its row
    index); `Story` is always `null` (it is a file path; the text is served by `/api/story`), and `Backlog.StopLine`
    is the JSON's `stop`.
  - Faking job.py: the module registers the real `IJobPyRunner` before the app's `RoomServices` hook runs, and
    the watcher gets the last registration. An app (or its tests) that registers its own `IJobPyRunner` in that
    hook (`services.Services.AddSingleton<IJobPyRunner>(fake)`) has every `backlog show` and write go to it, and
    no process starts. Register it there and nowhere later: a later registration would win instead. Its `Run`
    gets the argument list and a token that is cancelled at the timeout or when the host stops, and returns a
    `JobPyResult` (`ExitCode`, `Stdout`, `Stderr`, `TimedOut`; `JobPyResult.Timeout` for a run that timed out).
    A write with standard input (`backlog story`) calls `Run(arguments, input, cancellation)`; its default answers
    exit `-1` with `Stderr` "this runner takes no input" (`502 github_failed`) without running anything, so a
    runner that should take stories overrides it. `ProcessJobPyRunner` writes the input to job.py's stdin as UTF-8
    without BOM and closes it; without input stdin is closed at once.
    The arguments and the input can hold backlog text (item numbers, project names, titles, stories), so a runner
    is trusted app code like any other service the app registers; it should not log or send them elsewhere.

The module needs `CaptureNote` (one line; missing or multi-line throws `ArgumentException`).

## Options

`RoomKitOptions` holds the values that make the server one app. `RoomKitApp` checks them before anything
starts.

| Property | Example (ControlRoom) | Used for |
|----------|-----------------------|----------|
| `AppName` | `Control Room` | the name people read |
| `ShortName` | `ControlRoom` | the `version` line, the update check's `User-Agent`, the push subject |
| `DataFolderName` | `ControlRoom` | the folder under `~/Library/Application Support` with the token, push, update and worktree files |
| `SolutionFileName` | `ControlRoom.slnx` | the root locator: the factory root is the parent of the folder holding this file |
| `DefaultPort` | `8100` | the port, bound to `127.0.0.1` only |
| `ReleaseRepository` | `nothisisnotdaniel/controlroom` | the GitHub repository the update check asks |
| `CaptureNote` | `Draft from ControlRoom` | only with the factory module: the dated note on a captured draft story |
| `InformationalVersion` | the app assembly's | `/health`, `/api/version` and the `version` command (`dev` when empty); RoomKit's own version is never used |

## Job format

`IJobFormat` (factory module only) says how the factory keeps its jobs. The Health view, history, the push watcher and the change
fingerprint read jobs only through it:

- `JobsFolderPath`: the jobs folder relative to the factory root, for example `factory/jobs`.
- `JobFolders(root)`: every job folder as a `RoomJobFolder` (id and path), with no symlinks and every name
  matching `IdPattern`.
- `ReadAll(root)`: every readable job as a `RoomJob` (stage, project, mode, tokens, updated time, CI status
  and more; a value it can't read is `null`).
- `RecordFileNames`: the files in a job folder whose changes the change fingerprint watches.
- `Stages`, `ActiveStages` (checked for being stuck), `BlockedStages` (a push when a job moves into one),
  `DoneStage` (a push when a job finishes), `ReviewKeys` and `IdPattern`.

ControlRoom's format is `StateJsonJobFormat` (`factory/jobs/<id>/state.json` and `human.json`). The sample app in
`tests/RoomKit.Tests` uses a different one (`work/jobs/<id>/job.txt`).

## Weekly plans

`WeekPlanReader` reads a factory's weekly plans (`plans/YYYYWW_<from>-<to>.json`) and resolves one week with the
rules of the factory's `job.py week`, in process: it starts no Python and runs only two read-only git calls. The
test data in `tests/RoomKit.Tests/WeekCases/` is job.py's own output, and `WeekParityTests` keeps the C# code equal
to it. RoomKit maps no route for it; a host maps its own (for example `GET /api/week`):

```csharp
WeekPlanReader reader = new(root.Path, config[WeekPlanReader.PlansConfigKey],
    config[FactoryBacklog.ConfigKey], new WeekJobFiles("factory/jobs", "<state file>"));
if (!WeekPlanReader.TryReadQuery(context.Request.Query, out string? week))
{
    return Results.Content(WeekPlanReader.InvalidBody, "application/json", statusCode: 400);
}

// One snapshot of the GitHub backlogs per answer (githubReader is the app's GithubBacklogReader); it runs nothing.
WeekAnswer answer = await reader.Answer(week, DateOnly.FromDateTime(time.GetLocalNow().DateTime),
    githubReader.Snapshot());
return answer.Response is null
    ? Results.Content(answer.ErrorBody, "application/json", statusCode: answer.StatusCode)
    : Results.Json(answer.Response);
```

- `new WeekPlanReader(factoryRoot, plansDir, developDir, jobs)`: `plansDir` is the `FACTORY_PLANS_DIR` config value
  (`PlansConfigKey`; empty or `null`: `<root>/plans`), `developDir` the `FACTORY_DEVELOP_DIR` value (empty or
  `null`: `<parent>/<root name>-factory-develop`, where the factory's `backlog.md` is read when its `factory/`
  folder exists).
- `WeekJobFiles(JobsFolder, StateFile)`: the job states are `<root>/<JobsFolder>/<id>/<StateFile>`. `JobsFolder` is a
  plain relative path with `/` separators, `StateFile` one file name; anything else (absolute, `.` or `..`, empty, a
  backslash, `:`, NUL or a separator in the file name) throws `ArgumentException`. A job in `spike`, `spec`, `build`,
  `review` or `approve` whose `stories` list a task's story marks that task `running`.
- `ListWeeks(today)`: one `WeekEntry` per plan in name order, `Current` on the last plan whose dates hold `today`
  and on no other; `null` when the plans folder can't be listed.
- `ResolveJson(week)`: the plan as `job.py week --json --week <week>` prints it, or `null` on any failure.
- `Answer(week, today, cancellationToken)` (the token is optional, default none) throws only
  `OperationCanceledException`, and only when its token is cancelled; otherwise it never throws. The token is checked
  right before each file read, folder listing and git run, so once it is cancelled the read already running finishes
  and the next one throws; a cancellation is never a `502`. `null` week: `200` with the current week's plan, or
  `Week` and `Plan` `null` when none is current. A listed week: `200` with its plan. A malformed week: `400`
  `InvalidBody` (`{"error":"invalid"}`) before anything is read, whatever the token. A well-formed week that is not
  listed: `404` `NoPlanBody` (`{"error":"no_plan"}`). A missing plans folder, a doubled week, a plan that breaks the
  rules, an unreadable backlog or any other failure: `502` `FailedBody` (`{"error":"week_failed"}`). No error body
  holds a path, exception text or git output.
- `Answer(week, today, github, cancellationToken)`: the same answer over one `GithubBacklogs` snapshot (a host's
  `GithubBacklogReader.Snapshot()`; `null` is the answer without one). A ref into a project whose
  `factory/projects.json` row says `"backlog": "github"` (the factory's own `factory` row too) resolves from the
  snapshot's items, rendered as job.py's `ghbacklog.lines` renders them (`[#N](backlog/NNN-slug.md) Title`, then
  ` (after: …)` and ` → job` for a done item, in row order; a row without a number is skipped), and that project's
  `backlog.md` is never read. Without that row the factory's `backlog.md` is read as before. The answer reads GitHub
  only from the snapshot: it never calls `GithubBacklogReader` and starts no process. When the plan resolved but a
  GitHub backlog it reads is still loading (a GitHub row the snapshot does not list counts as loading) or failed, the
  answer is `502` `LoadingBody` (`{"error":"week_failed","reason":"loading"}`) or `GithubFailedBody`
  (`{"error":"week_failed","reason":"github_failed"}`), failed winning when both apply; a plan with no GitHub ref
  still answers `200`. Any other failure (a plan that breaks the rules, another project's unreadable `backlog.md`)
  stays the plain `FailedBody`. The bodies are these fixed strings: no token, URL, repo name or the snapshot's
  `Error` text is ever in them. `ResolveJson(week)` takes no snapshot.
- `IsWeek(value)`: `YYYYWW` with a week `01`–`53`. `TryReadQuery(query, out week)`: no query (week `null`) or
  exactly one `week` parameter with one well-formed value; anything else is `false` (answer `400`).
- `WeekResponse` serialized with `JsonSerializerDefaults.Web` (what `Results.Json` uses) is
  `{weeks:[{week,from,to,current}], week, plan}`; the plan holds `week{from,to}`, `file`,
  `goals[{title,status,note}]`, `tasks[{text,owner,ref?,after?,status,waitsFor[],item?{title,mark}}]` and
  `releases[{project,version?,after?,lastTag,mergesSince,status}]` (`?`: left out when null).

Safe reads: every file is checked with `lstat` and read through `SafeFileReader`, never through a link or from a
FIFO: the plan (at most 1 MiB), each referenced `backlog.md` (at most 4 MiB; anything else there fails the week),
`<root>/factory/projects.json` (at most 64 KiB) and each job state (at most 1 MiB; a linked one is skipped, and none
is read through a linked factory folder (`<root>/factory`) or a linked jobs folder (`<root>/factory/jobs`), or any
linked folder of a configured jobs path below the root: such a task counts as having no job, and such a prerequisite
as merged). Per release line git runs, with fixed arguments and no shell, `tag --list v* --sort=-version:refname`,
then `rev-list --count --merges --first-parent refs/tags/<tag>..refs/heads/develop` (or `refs/heads/develop` without
a tag), the tag used only after it matches `^v[0-9A-Za-z._+-]{0,100}$` (else the line is `missing`). By choice,
unlike job.py: without a snapshot a `projects.json` row with `"backlog": "github"` counts as no backlog, jobs only
in a records clone are not read, refs and prerequisites take ASCII digits only, a linked, non-regular or over-cap
file is never followed, and a project folder or its `CLAUDE.md` that is a link (or Windows reparse point) is no
project: its plan refs and release lines are `missing`.

## Estimates

With `FactoryModule.EstimateStateFile` set (the file name of a job's state in each job folder of
`IJobFormat.JobsFolderPath`, one plain name, else `ArgumentException`; `null`, the default, leaves estimates off),
`GET /api/backlogs` gives every numbered open (`[ ]`) and approval (`[?]`) entry an `estimate`, worked out in
process with the rules of the factory's `job.py estimate`: it starts no process and writes no file. User, done and
unnumbered entries, every entry while the setting is off, and an item without any past job (job.py's group
`none`) have `estimate` `null`. `BacklogEstimate` serialized with `JsonSerializerDefaults.Web` has job.py's keys:
`{group, matched, jobs, waitsIncluded, runtime{p25, median, p75}, tokens{p25, median, p75, jobs}}`.

- Past jobs: every job folder (no dot name, a plain folder) of `<root>/<JobsFolderPath>`, then of the records
  clone's `<folder>/jobs` (the clone is `FACTORY_RECORDS_DIR`, else `<root>-factory-records`; `<folder>` comes from
  `<root>/factory/records.json`, at most 4 KiB, with a good `remote` and a `folder` name), an id once with the
  root's first. A job counts when its state (strict UTF-8 JSON without BOM, at most 1 MiB) is an object with
  `stage` `done`, `decision` `APPROVE`, `path` not `spike` and `started` and `ended` stamps (strptime's
  `%Y-%m-%dT%H:%M:%SZ`) in order. Its runtime is the seconds between them less an integer `waited` of 0 or more
  (else it counts in `waitsIncluded`), at least 0; its tokens the sum of the positive integer `input`, `cacheRead`
  and `output` over the agents of a non-empty `tokens` object.
- Category: the `Category:` line before the first `## ` line of the job's first story and of the item's story, the
  value as written (stripped, not checked against the nine names): `<root>/<project>/backlog/<name>`, the
  factory's from its develop worktree when there, or for a GitHub backlog the watcher's story of the item whose
  `backlog/<nnn>-<slug>.md` it is.
- Groups: `project+category` and `category` (when the item has a category), then `all`; the first with 5 jobs
  wins, else `all` when it has a job. `runtime` and `tokens` are the 25th, 50th and 75th percentiles, linear
  between closest ranks and rounded half up; `tokens` is `null` when no job of the group has tokens.
- The estimates are kept between requests and built again only when the stat (no link followed) of a job folder,
  a state file, `records.json`, a project folder's `CLAUDE.md`, `backlog.md` or `backlog/*.md`, or a GitHub
  backlog's state or stories changes.
- By choice, unlike job.py: a state file with a bare `NaN` or `Infinity` is unreadable, job records are never read
  through a linked factory folder (`<root>/factory`), jobs folder or other folder of a configured jobs path below
  the root, a linked job folder, state file, story, story folder, project folder or `CLAUDE.md` is never followed,
  stamps take digits of the basic plane only, a GitHub item's category comes from the watcher's cleaned story, names
  sort by UTF-16 code unit, and a token sum must fit in 64 bits.

The test data in `tests/RoomKit.Tests/EstimateCases/` is job.py's own output (`EstimateParityTests`);
`EstimateLiveTests` runs the factory's current `job.py estimate` on the same cases when a factory root is on the
machine (`ROOMKIT_FACTORY_ROOT`, else a parent folder of the repo with `factory/tools/job.py`).

## Web assets and tabs

RoomKit's `wwwroot` files are static web assets with base path `/`, so an app serves them at `/app.css`,
`/sw.js` and so on, next to its own `wwwroot`. A path in both folders fails the build. They load without the
`Development` environment, through the static web assets manifest.

The app's `wwwroot` holds `index.html` (its tabs), `manifest.webmanifest`, its icons, its own scripts and
`room.js`. `room.js` is a classic script whose top-level `const`s the RoomKit scripts read as globals. It must
declare:

- `TokenKey`: the localStorage key of the token. Changing it signs out every device.
  When localStorage is not usable (private mode), the token is kept in memory for the open page only.
- `CaptureProjectKey` and `HistoryProjectKey`: needed only with the factory module, the localStorage keys of the
  Capture and History views.
- `PushAppTexts` with `homeScreen` and `denied`: merged into the push texts.
- `CacheVersion`, `CacheName` and `Shell`: the service worker's cache and the files it installs (list
  `/room.js` and every app file).
- `PushAppTitles` with `updated`, `PushFallbackTitle`, `PushDefaultTag` and `PushUpdatePrefix`: the service
  worker's notification texts.

`index.html` loads `<script src="/room.js" defer></script>` as its first script, and `sw.js` starts with
`importScripts("/room.js");`. The service worker loads shell files network-first (`fetch` with `cache: "no-cache"`;
the cached copy only when the network fails), so a changed file reaches the app on its next load. When the network
answers a shell file with `421` (a refused address), the worker returns the cached copy when there is one, else the
`421`, and never caches a `421`, so a phone that had the app still loads it and can show the refusal text below.
Install pre-caches the shell past the HTTP cache and calls `skipWaiting()`; activate deletes every other cache and
calls `clients.claim()`. Raise `CacheVersion` whenever a shell file changes, so old caches are dropped; ControlRoom's
`ShellCacheLedger` test fails the build when the shell changed without it (a host raises it on the RoomKit bump
that brings this `sw.js` and `token.js`).

When an `authFetch` call is answered `421 {"error":"bad_host"}`, `token.js` shows the fixed text `This server
doesn't accept this address yet. Set its tailnet name on the server, restart it, then reload.` in a
`p#host-refused` (class `error`, `role="alert"`) that it creates once as the first child of `body` (no host markup
change), set with `textContent` only, and the call rejects with `Error("bad_host")`. The token view and the stored
token stay as they are; any other `421` body is returned to the caller.

### Search

`search.js` (factory module) builds the search box at the top of the Backlogs view: the field and the Mark and
Category selects, and no project select of its own (no `#search-project`). It searches the project the host passes,
or all projects and the factory when none is passed. The host passes its choice with
`setRoomKitSearchProject(name)`: a non-empty string (a project name or `factory`) makes the next requests send
`&project=<encoded name>`; `""`, `null` or `undefined` means all projects (no `project` parameter); any other value
changes nothing. It may be called before the view is built (the value is kept). When a query is entered (field text,
a mark or a category), it searches again at once and shows `Searching…`; a passed project alone is no query: with an
empty field and no mark or category nothing is sent and the backlog shows. It returns a promise of `true`, or of
`false` when that search failed. A name the server doesn't know answers `400` and shows `Can't search right now.`,
so pass only listed names. `focusSearch()` still focuses `#search-field`, so the host's old `#search` link keeps
working.

### App badge

A push payload may carry `badge`, a whole number from 0 to 999, separate from `count` (the number of items an
`approval` notification names). When a push arrives, `sw.js` sets the app icon's badge to it with
`navigator.setAppBadge`, and `0` clears it with `navigator.clearAppBadge`; a missing `badge`, or any other value (a
negative number, more than 999, a fraction, a string, `true`, `null`, an object), leaves the badge as it is. The
notification is shown the same way with or without `badge`, also when the browser has no Badging API or the call
fails. iOS (16.4 and later) shows the badge only for a web app added to the Home Screen with notification permission.

While the app is open, a host script can call `setRoomKitBadge(count)` from `push.js`: 1 to 999 sets the badge, `0`
clears it, and any other value does nothing. It returns a promise that resolves to `true` when the Badging call was
made and settled, and to `false` otherwise (an invalid value, no Badging API, or a failed call); it never throws or
rejects. Loading `push.js` does not touch the badge.

To keep the badge current while the app is closed, a host sets one `IPushBadgeSource` in the `addServices` hook with
`services.SetPushBadge(source)` or `services.SetPushBadge(provider => …)` (built from the app's services). Every push
RoomKit's server sends then ends with `badge`: the factory module's pushes, an app's `PushEvent`s, the test push and
the update pushes. The push sender calls `Current` once per send, only when there is at least one subscription, and
sends the same body to every subscription. `0` is sent as `"badge":0`, a count above 999 as `999`, and `null` or a
negative count leaves `badge` out. When the source throws, the push is still sent, without `badge`, and only the
fixed text `Push badge failed; sent without a badge` is logged, never the exception's message. The server waits at
most 2 s for the count: when that runs out, the token passed to `Current` is cancelled, the push is sent without
`badge` and only the fixed text `Push badge timed out; sent without a badge` is logged (the source's task is left to
finish on its own and its result is ignored). Without a badge source the payloads are unchanged. A second
`SetPushBadge` call throws `InvalidOperationException`; `null` throws `ArgumentNullException`.

With the factory module and no app source, the module sets its default badge after the app's hook: every push
carries the blocked-job count (jobs whose stage is in `IJobFormat.BlockedStages`, read fresh at each push, at most
999, 0 when none is blocked), so the icon matches the in-app blocked count while the app is closed. An app's own
`SetPushBadge` wins: the module then adds none, and nothing throws. A core-only app gets no default source.

```csharp
return RoomKitApp.Run(args, MyRoomApp.Options, MyRoomApp.Map,
    addServices: services => services.SetPushBadge(provider => new OpenItemsBadge(provider)));
```

## Host hooks

With the factory module, `counts.js` declares the frozen `const roomKitHooks`, so a host app runs its own code at
three points without patching RoomKit's scripts or replacing its globals. `roomKitHooks.on(name, fn)` registers `fn`
for one of three names; any other name, or an `fn` that is not a function, throws a `TypeError` and registers
nothing. There is no way to remove a hook.

- `jobCounts`: after `loadJobCounts` has set new Jobs tab counts, `fn(jobs)` gets the board answer's `data.jobs`
  array, the one the counts were taken from. Not called when the fetch fails, the answer has no jobs array, or the
  answer is dropped for a newer request (and not for the counts `pollBoard` sets).
- `liveChecked`: after each successful live check while the board views are shown (`boardViewsVisible()`), after
  the changes are noted (`liveLast` holds the new answer) and before the shown views refresh,
  `fn({ jobsChanged, recovered, firstCheck })`: `jobsChanged` is true when the jobs fingerprint differs from the
  previous answer's, `recovered` when the check follows a lost connection, and `firstCheck` when there was no
  previous answer. Not called when the check fails or is skipped (hidden page, token view, a check still pending).
- `backlogChecked`: after each successful live check on every view, after the `liveChecked` hooks and before the
  shown views refresh, `fn({ backlogChanged, changedProjects, firstCheck })`: `changedProjects` is a new array of
  the names of the projects whose backlog fingerprint differs from the previous answer's, or that are in only one of
  the two answers, each once and sorted; `backlogChanged` is true when it is not empty, and `firstCheck` when there
  was no previous answer (then `changedProjects` is `[]`). A change in only the story files, claims or jobs leaves it
  empty. After a lost connection the answer is compared with the last good one, so a backlog change made meanwhile is
  reported. Not called when the check fails or is skipped, as for `liveChecked`.

A name's hooks run in registration order, and each is awaited, so an async hook holds back the next hook and the
view refresh until it settles. A hook that throws or rejects is caught and written once with `console.error`; the
next hooks, the counts, `loadJobCounts`'s result and the live checks go on as before. Load the host script that
registers hooks after `counts.js` (for example as a `defer` script after RoomKit's), and register at load time, so
the hooks are in place before the first check. An app that registers none behaves as before.

## Scripts

`scripts/launch-agent.sh` and `scripts/updater.sh` ship in the package under `scripts/`. Copy both into the app's
`scripts/` folder and change only the block between `# roomkit:app-begin` and `# roomkit:app-end`. It holds only
variable assignments: `APP_NAME`, `LABEL`, `UPDATER_LABEL`, `SUPPORT_FOLDER`, `LOG_FOLDER`, `REPO_SLUG`,
`RELEASES`, `APP_PORT`, `TARBALL_PREFIX`, `SERVER_NAME` and `SOLUTION_FILE`. Everything outside the block stays
byte-identical to RoomKit's copy, so a newer RoomKit's scripts can be taken over by keeping the block.

Windows apps copy `scripts/launch-agent.ps1` and `scripts/updater.ps1` from the same package. Keep them together. The installer uses the updater's verification, task and swap functions. Set the assignments between `# roomkit:app-begin` and `# roomkit:app-end` in the updater to the app's data folder, task prefix, executable, ZIP prefix, port, GitHub repository and relative job paths. Job files carry a JSON `stage` field. Each account gets its own tasks and data under `%LOCALAPPDATA%`. `launch-agent.ps1 -Action status` prints `Installed and running.`, `Installed but not running. Check the <TaskPrefix> tasks in Task Scheduler.` or `Not installed.`; a release, download or verification failure ends with a next step to take.

Publish the single-file executable, `wwwroot` and both scripts at the root of `<prefix>-<version>-win-x64.zip`. Add one SHA-256 entry for that filename to the release's `SHA256SUMS`. The installer accepts `install -FactoryRoot <path> [-Release <tag>] [-TailnetHost <host>]`, `status` and `uninstall`. A running update checks the scheduled server's PID, listener and health version before advancing the release marker.

The Windows updater reads up to ten pages of 100 releases, with a 1 MiB limit per page. An incomplete release scan or an unreadable job state defers installation. Before stopping the server, the updater saves the previous and target versions in its private staging folder. Its scheduled task can use a recovery copy while the server directory is being replaced. If a swap is interrupted or the result file is held open, recovery resumes on the next enabled, due invocation with the update lock and no active job. Uninstall removes the installed code, recovery copy and staging folders and preserves the token and settings.

## Feed and versioning

RoomKit has its own SemVer version, independent of the apps that use it. It lives in its own repository,
`nothisisnotdaniel/roomkit`. A release is a pull request from `develop` into `main` titled `release vX.Y.Z`: once it
is merged, the release workflow (`.github/workflows/release.yml`) runs the tests on macOS and Windows, packs
`RoomKit.X.Y.Z.nupkg` with `dotnet pack src/RoomKit -c Release -p:Version=X.Y.Z`, writes `SHA256SUMS`, attests the
package's build provenance, creates the GitHub release `vX.Y.Z` with the package and `SHA256SUMS`, and pushes the
package to GitHub Packages. A title with `-develop` is refused. A SemVer prerelease title such as
`release v1.3.0-rc.1` is a GitHub prerelease and is pushed to GitHub Packages like a release. Before the GitHub
release, the workflow creates its tag on the tested commit itself and makes the release only on that tag; when the
tag is already on another commit (pushed while the tests ran), it stops and publishes nothing.

Every push to `develop` that passes the same tests makes a prerelease `vX.Y.Z-develop.N` on the pushed commit: X.Y.Z
is one patch above the highest release tag and N is the workflow's run number. A push that changes only `backlog.md`
or files in `backlog/` makes none. A prerelease gets what a release gets: the package, `SHA256SUMS`, the attestation,
a GitHub release (marked as a prerelease), and its package is also pushed to GitHub Packages. After a release
`vX.Y.Z`, the workflow prunes every `-develop` prerelease at or below it: the GitHub prereleases with their tags, and
the same package versions on GitHub Packages. Pruning the package versions needs the repository's Admin role on the
package ("Manage Actions access"); without it the deletes only warn.

A consumer gets a prerelease package only by naming its version (`X.Y.Z-develop.N`) or by allowing prereleases (a
version range with a prerelease part, or `--prerelease`). A pin to one stops restoring once that version is pruned, so
pin one only to try it out. The stable update channel ignores prereleases: a copy on it never updates to one.

The package feed is GitHub Packages:

```
https://nuget.pkg.github.com/nothisisnotdaniel/index.json
```

Its NuGet feed needs a token for every restore, even for public packages. The one-time setup for a consumer:

1. Create a classic personal access token with only the `read:packages` scope.
2. Store it outside every repository, in one of two ways:
   - as a user-level package source, in the user's own NuGet config (not the app's `nuget.config`):

     ```sh
     read -rs ROOMKIT_TOKEN   # paste the token; it is not echoed and stays out of the shell history
     dotnet nuget add source https://nuget.pkg.github.com/nothisisnotdaniel/index.json --name github \
       --username <github-user> --password "$ROOMKIT_TOKEN" --store-password-in-clear-text
     unset ROOMKIT_TOKEN
     ```

     On macOS and Linux NuGet cannot encrypt the password, so it refuses to store it without
     `--store-password-in-clear-text`, and the token then sits in plain text in `~/.nuget/NuGet/NuGet.Config`.
     The environment variable below keeps it out of every file.

   - or as the environment variable `NuGetPackageSourceCredentials_github`, with the value
     `Username=<github-user>;Password=<token>`, for a source named `github` in the app's `nuget.config`
     (which then holds only the URL, never a credential).
3. Never commit the token or a `nuget.config` that holds it.

A consumer's CI needs no stored secret: once the owner has granted that repository access to the package (the
package's settings, "Manage Actions access"), its workflow uses `permissions: packages: read` and passes the run's
`GITHUB_TOKEN` as the password, for example through `NuGetPackageSourceCredentials_github`.

A local build works too: `dotnet pack src/RoomKit -c Release -p:Version=X.Y.Z -o <folder>` makes the package in a
folder that an app can name as a package source while it tries out an unreleased change.

## Plugging in an app

1. Create a `Microsoft.NET.Sdk.Web` project and reference the `RoomKit` package.
2. Write the options (and, for a factory app, the job format):

   ```csharp
   internal static class MyRoomApp
   {
       public static readonly RoomKitOptions Options = new()
       {
           AppName = "My Room",
           ShortName = "MyRoom",
           DataFolderName = "MyRoom",
           SolutionFileName = "MyRoom.slnx",
           DefaultPort = 8200,
           ReleaseRepository = "example/myroom",
           CaptureNote = "Draft from MyRoom",
           InformationalVersion = typeof(MyRoomApp).Assembly
               .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
       };

       public static readonly IJobFormat Jobs = new MyJobFormat();

       public static void Map(RoomRoutes routes)
       {
           routes.App.MapGet("/api/board", () => Results.Ok());
           routes.MapPost("/api/board/act", () => Results.Ok());
       }
   }
   ```

3. `Program.cs`: `return RoomKitApp.Run(args, MyRoomApp.Options, MyRoomApp.Map, new FactoryModule(MyRoomApp.Jobs));`
   for a factory app, or `return RoomKitApp.Run(args, MyRoomApp.Options, MyRoomApp.Map);` for the core only
   (then leave out `CaptureNote` and `Jobs`).
4. Add `wwwroot/index.html`, `manifest.webmanifest`, the icons, the app's scripts and `room.js` (see Web assets
   and tabs).
5. Copy the scripts for each supported platform and set the app assignments described under Scripts.

`RoomRoutes.MapPost` takes only a fixed path under `/api/`, so the token gate always covers an app's `POST` route.
A `GET` route goes through `RoomRoutes.App`. Every request has already passed the `Host` check, the method rule
and the token gate. `RoomKitApp.ConfigureKestrel` is the listening setup (loopback only) for an app that builds
its own host.
