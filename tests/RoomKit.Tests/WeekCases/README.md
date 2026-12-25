# Weekly plan parity cases (#21)

RoomKit works the weekly plan out in C# (`WeekPlans.cs`, `WeekResolver.cs`, behind the public `WeekPlanReader`)
with the rules of the factory's `job.py week` (factory #102, #129). These cases keep the two in step:
`WeekParityTests` runs `WeekPlanReader.ListWeeks` and `ResolveJson` (with the case's GitHub snapshot, if any) on each
case and expects exactly what `job.py` printed for it. RoomKit never runs Python; the expected files were made once by hand with the recipe below (the
cases came byte for byte from ControlRoom #192, where the code was first written).

## One folder per case

- `root/`: a factory root: `plans/` with the plan files, project folders with `CLAUDE.md` and `backlog.md`, and
  `factory/jobs/<id>/state.json` (plus `factory/backlog.md` where a case needs it).
- `develop/factory/backlog.md` (optional): the factory's develop worktree; `FACTORY_DEVELOP_DIR` (the
  `developDir` of `WeekPlanReader`) points at the case's `develop/` (a missing folder means the root's
  `factory/backlog.md` is read).
- `github/<P>.json` (optional): what `job.py backlog show --project <P>` prints for a project with a
  `"backlog": "github"` row in the root's `factory/projects.json`; `WeekParityTests` hosts the sample app with a fake
  job.py that prints it and resolves the plan over that GitHub backlog's snapshot (ControlRoom #193).
- `case.json`: `{"week": "YYYYWW"}`, plus `"fails": true` when `job.py` refuses the plan.
- `expected.json`: exactly what `job.py week --json --week <week>` printed (not there for a failing case).
- `expected-list.json`: what `job.py week --list --json` printed, each row without `current` (it depends on the
  day the files were made; `WeekPlanReaderTests` covers `current` with a fixed date).

The cases: `tasks` (every task status, the factory backlog from `develop/`, a CRLF backlog, a repeated JSON key),
`jobs` (running, needs-human, ticked items whose job is or is not done, another project's job, a dot folder),
`refs-missing` (unknown project, missing, doubled and leading-zero items, bad `(after: …)` names), `releases-no-repo`
(unknown project, project and factory without git), six `invalid-*` plans and `list` (names that don't match, a
2026-02-30 name, a folder with a plan name, code-point order) and `github` (ControlRoom #193: a GitHub backlog's open,
blocked, running, waiting, done and missing items, a dependency on a file project, a number only in the stale
`backlog.md`). `.gitattributes` keeps every byte as written.

## Recipe

For each case folder `<case>`, with `<tools>` the factory's `factory/tools/`:

1. Copy `<case>/root/` to a new temp folder `<temp>/root/`.
2. Copy `job.py`, `state.py` and `ghbacklog.py` from `<tools>` into `<temp>/root/factory/tools/`.
3. For a case with `github/`: for each `github/<P>.json`, write `<temp>/cache/backlog-<P>.json` as job.py's snapshot
   cache (`{"version": 1, "project": "<P>", "repo": <the row's backlogRepo>, "projectNumber": <its backlogProject>,
   "fetchedAt": <now in Unix seconds>, "items": <the items>, "stop": <the stop>}`), so job.py reads it instead of
   GitHub; it is used only while it is younger than `CACHE_AGE` (30 s), so run step 4 at once.
4. Run, with `FACTORY_DEVELOP_DIR=<case>/develop`, `FACTORY_CACHE_DIR=<temp>/cache` and no `FACTORY_PLANS_DIR`:
   - `python3 -B <temp>/root/factory/tools/job.py week --list --json`, drop `current` from each row and save it as
     `expected-list.json`;
   - `python3 -B <temp>/root/factory/tools/job.py week --json --week <week>` and save its output as
     `expected.json` (for a failing case, check that it exits non-zero instead).

The temp folder must be outside any git repo, so the releases find no repo.

## What the C# code copies

| job.py | C# |
|--------|----|
| `plans_dir`, `plan_names`, `current_plan`, `week_plan`, `list_plans` | `WeekPlans.PlansDir`, `PlanNames`, `CurrentPlan`, `WeekPlan`, `ListPlans` |
| `load_plan`, `small_bytes`, `small_file` | `WeekPlans.LoadPlan`, `SmallBytes`, `SmallFile` |
| `check_plan`, `check_week`, `check_goal`, `check_task`, `check_release` | `WeekPlans.CheckPlan`, `CheckWeek`, `CheckGoal`, `CheckTask`, `CheckRelease` |
| `plan_keys`, `plan_list`, `plan_line`, `plan_ref`, `plan_day` | `WeekPlans.PlanKeys`, `CheckPlan`, `PlanLine`, `PlanRef`, `PlanDay` |
| `PLAN_*`, `GOAL_STATUSES`, `TASK_OWNERS`, `WEEK_START`, `DAILY_DATE`, `DAILY_PROJECT` | `WeekPlans` constants and regexes |
| `resolve_plan`, `resolve_task`, `resolve_release` | `WeekResolver.ResolvePlan`, `ResolveTask`, `ResolveRelease` |
| `plan_item`, `ref_done`, `item_status`, `story_stages`, `story_parts`, `qualified` | `WeekResolver` members of the same names |
| `waits_for` (with `bad`), `met`, `job_stage` | `WeekResolver.WaitsFor`, `Met`, `JobStage` |
| `local_items`, `items`, `read_dir`, `develop_dir`, `github_row` | `WeekResolver.Backlog`, `Items`, `ReadDir`, `DevelopDir`, `IsGithubBacklog` |
| `ghbacklog.lines`, `item_line`, `story_path` (a GitHub backlog's item lines) | `WeekResolver.GithubItems` |
| `find_project`, `is_project`, `ref`, `title` | `WeekResolver.FindProject`, `IsProject`, `Ref`, `Title` |
| `job_states`, `job_folders`, `read_job_state` | `WeekResolver.JobStates`, `ReadJobState` (the root's `WeekJobFiles` folder only; the cases use `factory/jobs` and `state.json`) |
| `ITEM`, `REF`, `AFTER`, `DEP`, `DONE_BY`, `DEVELOP_TAG`, `ACTIVE`, `state.WAIT` | `WeekResolver` regexes and constants |

By choice, unlike job.py (see "Weekly plans" in `docs/roomkit.md`): a GitHub backlog's items come from the one
`GithubBacklogs` snapshot the host passes (`GithubBacklogReader.Snapshot()`), never from running job.py, a GitHub
backlog that is still loading or failed makes the whole answer `week_failed` with its `reason`, and without a snapshot
a GitHub backlog row counts as no backlog; jobs only in the records clone are not read, refs and prerequisites take
ASCII digits only, a last tag outside `^v[0-9A-Za-z._+-]{0,100}$` gives `missing`, and a project folder or its
`CLAUDE.md` that is a link (or Windows reparse point) is no project.
