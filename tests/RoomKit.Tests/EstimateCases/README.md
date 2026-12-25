# Backlog estimate parity cases (#899)

RoomKit works the backlog estimates out in C# (`BacklogEstimate.cs`, behind `BacklogEntry.Estimate`) with the
rules of the factory's `job.py estimate`. These cases keep the two in step: `EstimateParityTests` runs the C#
estimate over each case and expects, item by item and in order, the `project`, `item`, `category` and `estimate`
that `job.py` printed for it (titles are not compared: a GitHub backlog's titles are the watcher's cleaned text).
RoomKit never runs Python for this; the expected files were made once with the recipe below.
`EstimateLiveTests` runs the same check against the factory's current tools when a factory root is on this machine.

## One folder per case

- `root/`: a factory root: project folders with `CLAUDE.md`, `backlog.md` and `backlog/*.md`, the factory's own
  `factory/backlog.md` and `factory/backlog/`, the job folders `factory/jobs/<id>/state.json` and, where a case
  has a records clone, `factory/records.json` (`{"remote": ..., "folder": "estimates"}`).
- `records/`: the records clone (`FACTORY_RECORDS_DIR`): `estimates/jobs/<id>/state.json` (may be missing).
- `expected.json`: exactly what `job.py estimate` printed.

The cases: `history` (the `project+category`, `category` and `all` groups, an item without a category, a raw
` Feature ` category, a `Category:` line after the first `## ` line, `waited` missing, a float, a bool or above
the runtime, tokens missing, empty or junk only, a group without tokens, a spike, an `ESCALATE` job, a job not
done, an end before its start, bad, one-digit and lowercase stamps, a ` 5` day, a BOM state file, a dot folder, a
file in the jobs folder, a job only in the records clone and an id in both places, the root's counting),
`few` (three jobs: `all` with three) and `empty` (no job: group `none`). `.gitattributes` keeps every byte as
written.

## Recipe

For each case folder `<case>`, with `<tools>` the factory's `factory/tools/`:

1. Copy `<case>/root/` to a new temp folder `<temp>/root/`.
2. Copy every `*.py` of `<tools>` into `<temp>/root/factory/tools/` and every `*.py` of `<tools>/job_parts/` into
   `<temp>/root/factory/tools/job_parts/`.
3. Run `python3 -B <temp>/root/factory/tools/job.py estimate` with `FACTORY_RECORDS_DIR=<case>/records` (its
   real path) and `FACTORY_DEVELOP_DIR=<temp>/no-develop` (a missing folder: the root's `factory/` is read), and
   save its output as `expected.json`.
