# RoomKit — conventions

Every factory agent reads this file before working on RoomKit. Keep it short and accurate.

- **What it is:** the shared core of a factory control app, as a .NET class library and NuGet package
  (`RoomKit`): sign-in, Host check, loopback listening, the web app shell, push, updates, backlogs, search,
  history and health, plus the opt-in factory module. ControlRoom and PlayRoom are built on it; it holds no value
  of either app (`RoomKitLibraryTests` checks that). `docs/roomkit.md` describes the public API and is the
  package's readme.
- **Stack:** .NET 10 (`net10.0`). `src/RoomKit` is a `Microsoft.NET.Sdk.Razor` class library with
  `FrameworkReference Microsoft.AspNetCore.App` and no `PackageReference`; its web files are static web assets at
  base path `/`. Tests use xUnit with `Microsoft.AspNetCore.Mvc.Testing` to host sample apps in memory. No new
  package without a reason in the spec.
- **Test command:** `dotnet test` (from `RoomKit/`; `dotnet build RoomKit.slnx` must stay at 0 warnings). Tests
  never open a real port or read the real factory root: they build temporary roots (`TempFactoryRoot`,
  `TempTokenFolder`) or a repo copy (`RepoCopy`), each in its own temp folder deleted on dispose. Work in another
  process (`dotnet pack`, `/bin/sh`, PowerShell) is awaited for its exit with a named, bounded timeout, never with
  a delay. The login check tests are skipped on Windows or without `jq`; `CiChangesScriptTests` is skipped on
  Windows or without `python3` on PATH. `ModuleSetup` sets `DOTNET_USE_POLLING_FILE_WATCHER=1` for the test
  process, so that no test host waits on fseventsd.
- **Layout:**
  - `RoomKit.slnx`, `Directory.Build.props` (nullable, implicit usings, code style in build), `.editorconfig`,
    `.gitattributes` (LF everywhere), `.gitignore` (`bin/`, `obj/`).
  - `src/RoomKit/`: the library (`RoomKitApp`, `RoomKitOptions`, `FactoryModule`, `IJobFormat` and the endpoints
    and services; `WeekPlanReader.cs` (public) with the internal `WeekPlans.cs` and `WeekResolver.cs`, job.py's
    weekly plan rules; `BacklogEstimate.cs` and `EstimateCache.cs`, job.py's estimate rules), `wwwroot/` (the
    shared web files) and `scripts/` (`launch-agent.sh`/`.ps1`,
    `updater.sh`/`.ps1`, packed into the package).
  - `tests/RoomKit.Tests/`: the tests, the sample apps (`SampleRoom`, `CoreRoom`) and `Shared/` (fixtures:
    `TempFactoryRoot`, `TempTokenFolder`, `PushFakes`, `PushTestData`, `RepoCopy`, `WindowsReleaseFixture` and
    its `.ps1`, `ScriptRun`, the skip attributes `ShellScriptFact`/`PythonFact`/`UnixFact`/`UnixTheory`/
    `FactoryToolsFact`). `WeekCases/` and `EstimateCases/` hold job.py's own output for the parity tests.
    `WorkflowTests` reads the two workflows as text, `ReleaseVersionScriptTests`, `DevelopVersionScriptTests` and
    `OldPrereleasesScriptTests` run the release scripts, `ReleaseStepScriptTests` runs `release.yml`'s own `run:`
    blocks (event check, version, release, both prunes) with a fake `git` and `gh`, `PushLoginCheckScriptTests` runs
    the release job's GitHub Packages login check (with a fake `dotnet` and `jq`), `RepoDocsTests` checks this file
    and `docs/roomkit.md`, `SourceScanTests` scans `AccessToken.cs` and `ProjectGit.cs` as text (fixed-time compare,
    fixed read-only git calls, no network).
    `HostHooksScriptTests` runs `Shared/HostHooksHarness.js` with `node` (needs `node` on PATH): it loads the real
    `counts.js` and `live.js` into a `node:vm` context with stub globals to check the host hook registry.
    `BadgeScriptTests` runs `Shared/BadgeHarness.js` the same way: it loads the real `sw.js` and `push.js` with a
    fake Badging API to check the push `badge` field and `setRoomKitBadge`. `EditRowScriptTests` runs
    `Shared/EditRowHarness.js` the same way: it loads the real `edit.js` to check `editRow`'s buttons, confirm
    texts, requests and edit notice. `StoryDropScriptTests` runs `Shared/StoryDropHarness.js` the same way: it loads
    the real `edit.js` with a stub story bar to check Approve, Done and Drop of an opened story. `TokenScriptTests`
    runs `Shared/TokenHarness.js` the same way: it loads the real `token.js` with a localStorage stub and a faked
    `fetch` to check the in-memory token fallback.
    `HostRefusedScriptTests` runs `Shared/HostRefusedHarness.js` the same way: it loads the real `token.js` with a
    stub document, localStorage and a scripted fetch to check `authFetch` on a `421 bad_host`. `SearchScriptTests`
    runs `Shared/SearchHarness.js` the same way: it loads the real `search.js` with a stub document and a scripted
    `authFetch` to check the stale note of a failed live search re-run. `SearchProjectScriptTests` runs
    `Shared/SearchProjectHarness.js` the same way, with an `authFetch` that records URLs, to check the search form and
    `setRoomKitSearchProject`. `HostCheckTests` checks the once-per-app warning of a refused request without a tailnet name.
    `CiChangesScriptTests` copies the three `.github/scripts` Python files into a temp folder and runs
    `test_ci_changes.py` with `python3 -m unittest`.
  - `docs/roomkit.md`: the library's docs (the package readme).
  - `.github/workflows/ci.yml` (for PRs into and pushes to `develop`: a `changes` job on Ubuntu runs
    `.github/scripts/ci_changes.py`, and the `test` job on macOS and Windows runs only when something other than
    `backlog.md`, `backlog/` or a `CLAUDE.md`'s `## Lessons` section changed, or on any doubt; a skipped run is
    still green). `ci_changes.py` is a copy of the factory's `factory/tools/ci_changes.py` with root-level
    backlog paths; `test_ci_changes.py` and `git_identity.py` are its tests (standard library only).
    `.github/workflows/release.yml` and `.github/scripts/release-version.sh`, `develop-version.sh` and
    `old-prereleases.sh` (releases and prereleases, see Git; the last two are ControlRoom's copies).
- **Style:** C# with file-scoped namespaces (`RoomKit`, tests `RoomKit.Tests`), `sealed` classes, explicit types
  where the repo uses them, `StringComparison.Ordinal` for every string compare, XML doc summaries on public types.
  Every public type is named in `docs/roomkit.md`. Workflows: `permissions: {}` at the top, the least per job,
  every action pinned to a full commit SHA with its tag in a comment, `persist-credentials: false` on every
  checkout, and PR fields, outputs and tokens reach a `run:` script only through `env:`.
- **Git:** `develop` is the working branch: factory work branches off it as `factory/<job-id>` and is merged back with
  `--no-ff`. `main` holds releases only and is pushed to only for a new release. A release is a pull request from
  `develop` into `main` titled `release vX.Y.Z` (SemVer, no `-develop`). When it is merged, `release.yml` tests, packs
  `RoomKit.X.Y.Z.nupkg`, attests it, checks the GitHub Packages login (an authenticated `dotnet package search`),
  creates the GitHub release `vX.Y.Z` on the merge commit and pushes the package to GitHub Packages
  (`https://nuget.pkg.github.com/nothisisnotdaniel/index.json`). Every push to `develop` whose tests pass makes a
  prerelease `vX.Y.Z-develop.N` the same way, also pushed to GitHub Packages, except a push that changes only
  `backlog.md` or `backlog/`. After a release `vX.Y.Z`, two jobs prune the `-develop` GitHub prereleases and the
  package versions at or below it. The stable channel ignores prereleases.

## Lessons
- Spec and build: before naming or relying on a file, doc section or symbol, confirm it exists on develop. In a spec, say "add" when it doesn't; in a build, create it or note the gap in build.md.
- Re-wrap any doc, comment or Markdown paragraph you edit to the file's existing wrap width before committing.
- Don't check a path, tag or file and then use it by name later: open it once and check the open handle, or re-check right before use.
- Notices a user reads in the web view name no tools, commands or file syntax (job.py, (after:)); say what happened and what to do next.
- Bound every wait on a process or host-supplied code with a timeout, including reading its output after it exits.
- A test that scans source text for names or forms must fail closed: anything it cannot parse fails the check rather than being skipped.

## Docs
- `docs/decisions/README.md`: the index of the decision records (`docs/decisions/NNN-<slug>.md`) that `/factory grill` writes; read the records whose item or topic your job touches.
- `docs/security-checklist.md`: the security points every spec and build of this project is checked against.
