# 021 Weekly plan resolver in RoomKit

As the room maintainer, I want the C# weekly plan resolver in RoomKit, so that ControlRoom and PlayRoom both show the week from one copy of the code.

Category: feature

## What

Move the C# week code that ControlRoom #192 added (WeekPlans.cs, WeekResolver.cs and the shared WeekCases test data, which checks it against job.py week) into RoomKit as a public API: list the weeks that have a plan, and resolve one week (YYYYWW) to the same JSON shape as job.py week --json. Keep the safe file reads (SafeFileReader, size caps, no links or FIFOs) and the fixed error answers. Then release RoomKit, so that PlayRoom #7 can use it and ControlRoom can switch to it.

## Why

PlayRoom #7 needs the same week data, and PlayRoom may not copy ControlRoom code; two copies would drift from job.py.
